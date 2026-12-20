using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Afterglow;

/// <summary>A read-only snapshot of the Windows system media session.</summary>
public sealed record TrackSnapshot(
    string Title, string Artist, TimeSpan Position, TimeSpan Duration, bool IsPlaying)
{
    public string Source { get; init; } = "Windows Media";
    public bool HasTimeline { get; init; }
    public double PlaybackRate { get; init; } = 1;
    public bool CanSeek { get; init; }
    public bool CanSkipNext { get; init; }
    public bool CanSkipPrevious { get; init; }
    internal long StartTicks { get; init; }
    internal string SourceId { get; init; } = "";
    internal string Album { get; init; } = "";
    internal int AlbumTrack { get; init; }
    internal MediaTrackIdentity Identity => new(SourceId.Length > 0 ? SourceId : Source, Title, Artist, Album, AlbumTrack);
    internal LiveArtwork? Artwork { get; init; }
}

/// <summary>
/// Reads the Windows Global System Media Transport Controls session.
/// This uses the public WinRT ABI, with no SDK package, network, scripts, or
/// additional process at runtime. Only explicit user actions call a media control.
/// </summary>
public sealed partial class NowPlaying : IDisposable
{
    private readonly object gate = new();
    private readonly AutoResetEvent wake = new(false);
    private readonly TaskCompletionSource ready =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private SynchronizationContext? callbacks;
    private bool started;
    private volatile bool disposed;
    private volatile bool available;
    private volatile TrackSnapshot? current;
    private ControlRequest? control;

    public event Action<TrackSnapshot?>? Changed;
    public bool IsAvailable => available;
    public TrackSnapshot? Current => current;

    public Task StartAsync()
    {
        lock (gate)
        {
            if (disposed || started) return ready.Task;
            started = true;
            callbacks = SynchronizationContext.Current;
            var worker = new Thread(ReadLoop)
            {
                IsBackground = true,
                Name = "Afterglow media session"
            };
            worker.Start();
            return ready.Task;
        }
    }

    public Task<bool> TryTogglePlayPauseAsync() => RequestAsync(TogglePlayPauseSlot);
    public Task<bool> TrySkipNextAsync() => RequestAsync(SkipNextSlot);
    public Task<bool> TrySkipPreviousAsync() => RequestAsync(SkipPreviousSlot);
    public Task<bool> TrySeekAsync(TimeSpan position) => RequestAsync(ChangePositionSlot, position);

    private Task<bool> RequestAsync(int slot, TimeSpan position = default)
    {
        lock (gate)
        {
            if (disposed || !available || current is null
                || current.SourceId.Length == 0 || control is not null)
                return Task.FromResult(false);

            control = new ControlRequest(current.SourceId, slot, current.StartTicks + position.Ticks);
            wake.Set();
            return control.Result.Task;
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            available = false;
            current = null;
            control?.Result.TrySetResult(false);
            control = null;
            ready.TrySetResult();
            if (started) wake.Set();
            else wake.Dispose();
        }
    }

    private void ReadLoop()
    {
        bool initialized = false;
        IntPtr manager = IntPtr.Zero;
        int readErrors = 0;
        try
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return;
            // RO_INIT_MULTITHREADED. All owned WinRT objects live on this worker.
            Check(RoInitialize(1));
            initialized = true;

            while (!disposed)
            {
                try
                {
                    if (manager == IntPtr.Zero)
                    {
                        manager = StartManager();
                        if (manager == IntPtr.Zero)
                            throw new InvalidOperationException("Media session manager is unavailable.");
                        lock (gate) available = !disposed;
                    }

                    if (disposed) break;
                    ControlRequest? command;
                    lock (gate) command = control;
                    if (command is not null)
                    {
                        bool accepted = false;
                        try
                        {
                            accepted = !disposed && SendControl(manager, command);
                        }
                        catch (Exception error) { TraceFailure(error); }
                        finally
                        {
                            lock (gate)
                            {
                                if (ReferenceEquals(control, command)) control = null;
                                command.Result.TrySetResult(accepted && !disposed);
                            }
                        }
                        // Give the player a moment to report its new position or track.
                        if (accepted && !disposed) Thread.Sleep(120);
                    }

                    var snapshot = ReadSnapshot(manager);
                    if (snapshot is null) liveArt.Reset();
                    readErrors = 0;
                    Publish(snapshot);
                    ready.TrySetResult();
                    wake.WaitOne(snapshot is null ? 800 : 500);
                }
                catch (Exception error)
                {
                    TraceFailure(error);
                    ready.TrySetResult();
                    if (++readErrors >= 2 || manager == IntPtr.Zero)
                    {
                        available = false;
                        liveArt.Reset();
                        Publish(null);
                        Release(manager);
                        manager = IntPtr.Zero;
                        lock (gate)
                        {
                            control?.Result.TrySetResult(false);
                            control = null;
                        }
                    }
                    if (!disposed) wake.WaitOne(manager == IntPtr.Zero ? 4000 : 500);
                }
            }
        }
        catch (Exception error) { TraceFailure(error); }
        finally
        {
            Release(manager);
            if (initialized) RoUninitialize();
            lock (gate)
            {
                available = false;
                control?.Result.TrySetResult(false);
                control = null;
                ready.TrySetResult();
                // Dispose can still be called after initialization fails.
                if (disposed) wake.Dispose();
                else started = false;
            }
        }
    }

    private void Publish(TrackSnapshot? snapshot)
    {
        lock (gate)
        {
            if (disposed || snapshot is null && current is null) return;
            current = snapshot;
        }

        void Notify(object? unused)
        {
            if (disposed) return;
            try { Changed?.Invoke(snapshot); }
            catch (Exception error) { TraceFailure(error); }
        }

        if (callbacks is not null) callbacks.Post(Notify, null);
        else Notify(null);
    }

    private sealed record ControlRequest(string SourceId, int Slot, long PositionTicks)
    {
        internal readonly TaskCompletionSource<bool> Result =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    // ABI declarations and vtable slots from Windows SDK windows.media.control.h
    // and asyncinfo.h. IInspectable occupies slots 0..5.
    private const string ManagerName = "Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager";
    private static readonly Guid ManagerStaticsIid = new("2050c4ee-11a0-57de-aed7-c97c70338245");
    private static readonly Guid AsyncInfoIid = new("00000036-0000-0000-C000-000000000046");
    private const int FirstWinRtSlot = 6;
    private const int AsyncResultSlot = 8;
    private const int StatusSlot = 7;
    private const int ErrorCodeSlot = 8;
    private const int CancelSlot = 9;
    // IGlobalSystemMediaTransportControlsSession
    private const int SkipNextSlot = 16;
    private const int SkipPreviousSlot = 17;
    private const int TogglePlayPauseSlot = 20;
    private const int ChangePositionSlot = 24;

    private IntPtr StartManager()
    {
        Check(WindowsCreateString(ManagerName, (uint)ManagerName.Length, out var name));
        IntPtr factory = IntPtr.Zero;
        IntPtr operation = IntPtr.Zero;
        try
        {
            var iid = ManagerStaticsIid;
            Check(RoGetActivationFactory(name, ref iid, out factory));
            operation = GetPointer(factory, FirstWinRtSlot);
            return AwaitObject(operation);
        }
        finally
        {
            Release(operation);
            Release(factory);
            WindowsDeleteString(name);
        }
    }

    private TrackSnapshot? ReadSnapshot(IntPtr manager)
    {
        var session = GetPointer(manager, FirstWinRtSlot); // GetCurrentSession
        if (session == IntPtr.Zero) return null;

        IntPtr operation = IntPtr.Zero, media = IntPtr.Zero, timeline = IntPtr.Zero,
            playback = IntPtr.Zero, rate = IntPtr.Zero, controls = IntPtr.Zero;
        try
        {
            string source = GetString(session, 6);
            operation = GetPointer(session, 7); // TryGetMediaPropertiesAsync
            media = AwaitObject(operation);
            if (media == IntPtr.Zero) return null;
            string title = GetString(media, 6);
            string artist = GetString(media, 9);
            if (string.IsNullOrWhiteSpace(artist)) artist = GetString(media, 8);
            if (string.IsNullOrWhiteSpace(title)) return null;
            string album = "";
            int trackNumber = 0;
            try
            {
                album = GetString(media, 10);
                Check(Call<OutInt>(media, 11)(media, out trackNumber));
            }
            catch (COMException) { /* Album metadata is optional. */ }

            // A provider can take a moment to open its image. Measure position afterwards.
            var art = ReadTrackArtwork(media, new MediaTrackIdentity(source, title, artist, album, trackNumber));
            bool playing = false, canSeek = false, canNext = false, canPrevious = false;
            double speed = 1;
            playback = GetPointer(session, 9); // GetPlaybackInfo
            if (playback != IntPtr.Zero)
            {
                Check(Call<OutInt>(playback, 7)(playback, out int playbackState));
                playing = playbackState == 4; // GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing
                rate = GetPointer(playback, 10); // PlaybackRate (optional IReference<double>)
                if (rate != IntPtr.Zero)
                {
                    Check(Call<OutDouble>(rate, 6)(rate, out double reportedSpeed));
                    if (double.IsFinite(reportedSpeed) && reportedSpeed is >= .1 and <= 10)
                        speed = reportedSpeed;
                }
                try
                {
                    controls = GetPointer(playback, 6); // GetControls
                    if (controls != IntPtr.Zero)
                    {
                        canNext = GetFlag(controls, 12);
                        canPrevious = GetFlag(controls, 13);
                        canSeek = GetFlag(controls, 20);
                    }
                }
                catch (COMException) { /* Without capabilities, leave the extra controls disabled. */ }
            }

            var position = TimeSpan.Zero;
            var duration = TimeSpan.Zero;
            bool hasTimeline = false;
            long startTicks = 0;
            timeline = GetPointer(session, 8); // GetTimelineProperties
            if (timeline != IntPtr.Zero)
            {
                long start = GetLong(timeline, 6), end = GetLong(timeline, 7);
                startTicks = start;
                long positionTicks = GetLong(timeline, 10);
                long lastUpdated = GetLong(timeline, 11);
                duration = TimeSpan.FromTicks(NonNegativeTicks((decimal)end - start));
                decimal elapsedTicks = Math.Max(0m, (decimal)positionTicks - start);
                hasTimeline = duration > TimeSpan.Zero || elapsedTicks > 0;
                if (playing && hasTimeline && lastUpdated > 0)
                {
                    // WinRT DateTime and UTC FILETIME use the same 1601 epoch / 100 ns unit.
                    decimal age = (decimal)DateTime.UtcNow.ToFileTimeUtc() - lastUpdated;
                    if (age > 0 && age <= TimeSpan.FromHours(12).Ticks)
                        elapsedTicks += age * (decimal)speed;
                }
                if (duration > TimeSpan.Zero) elapsedTicks = Math.Min(elapsedTicks, duration.Ticks);
                position = TimeSpan.FromTicks(NonNegativeTicks(elapsedTicks));
            }

            return new TrackSnapshot(title, artist, position, duration, playing)
            {
                Source = DisplaySource(source),
                SourceId = source,
                Album = album,
                AlbumTrack = trackNumber,
                Artwork = art,
                HasTimeline = hasTimeline,
                PlaybackRate = speed,
                CanSeek = canSeek && duration > TimeSpan.Zero,
                CanSkipNext = canNext,
                CanSkipPrevious = canPrevious,
                StartTicks = startTicks
            };
        }
        finally
        {
            Release(controls);
            Release(rate);
            Release(playback);
            Release(timeline);
            Release(media);
            Release(operation);
            Release(session);
        }
    }

    private bool SendControl(IntPtr manager, ControlRequest request)
    {
        var session = GetPointer(manager, FirstWinRtSlot);
        if (session == IntPtr.Zero) return false;
        IntPtr operation = IntPtr.Zero;
        try
        {
            // Never send the command to a different app if Windows switched sessions.
            if (!string.Equals(request.SourceId, GetString(session, 6), StringComparison.Ordinal)) return false;
            if (request.Slot == ChangePositionSlot)
                Check(Call<LongOutPointer>(session, request.Slot)(session, request.PositionTicks, out operation));
            else operation = GetPointer(session, request.Slot);
            if (!WaitForOperation(operation)) return false;
            Check(Call<OutByte>(operation, AsyncResultSlot)(operation, out byte accepted));
            return accepted != 0;
        }
        finally
        {
            Release(operation);
            Release(session);
        }
    }

    private IntPtr AwaitObject(IntPtr operation)
        => WaitForOperation(operation) ? GetPointer(operation, AsyncResultSlot) : IntPtr.Zero;

    private bool WaitForOperation(IntPtr operation, int timeoutMs = 1400)
    {
        if (operation == IntPtr.Zero) return false;
        var iid = AsyncInfoIid;
        Check(Marshal.QueryInterface(operation, in iid, out var info));
        try
        {
            var status = Call<OutInt>(info, StatusSlot);
            var timer = Stopwatch.StartNew();
            while (!disposed && timer.ElapsedMilliseconds < timeoutMs)
            {
                Check(status(info, out int state));
                if (state == 1) return true; // Completed
                if (state == 2) return false; // Canceled
                if (state == 3) // Error
                {
                    Check(Call<OutInt>(info, ErrorCodeSlot)(info, out int failure));
                    Check(failure);
                    return false;
                }
                Thread.Sleep(12);
            }
            _ = Call<NoResult>(info, CancelSlot)(info);
            return false;
        }
        finally { Release(info); }
    }

    private static string DisplaySource(string source)
    {
        if (source.Contains("spotify", StringComparison.OrdinalIgnoreCase)) return "Spotify";
        if (source.Contains("AppleMusic", StringComparison.OrdinalIgnoreCase)
            || source.Contains("AppleInc", StringComparison.OrdinalIgnoreCase)) return "Apple Music";
        if (source.Contains("iTunes", StringComparison.OrdinalIgnoreCase)) return "iTunes";
        if (source.Contains("Chrome", StringComparison.OrdinalIgnoreCase)) return "Chrome";
        if (source.Contains("msedge", StringComparison.OrdinalIgnoreCase)
            || source.Contains("MicrosoftEdge", StringComparison.OrdinalIgnoreCase)
            || source.Equals("MSEdge", StringComparison.OrdinalIgnoreCase)) return "Microsoft Edge";
        if (source.Contains("Firefox", StringComparison.OrdinalIgnoreCase)) return "Firefox";
        if (source.Contains("Opera", StringComparison.OrdinalIgnoreCase)) return "Opera";
        if (source.Contains("Brave", StringComparison.OrdinalIgnoreCase)) return "Brave";
        if (source.Contains("VLC", StringComparison.OrdinalIgnoreCase)) return "VLC";
        if (source.Contains("ZuneMusic", StringComparison.OrdinalIgnoreCase)
            || source.Contains("Microsoft.Media.Player", StringComparison.OrdinalIgnoreCase)) return "Media Player";
        return "Windows Media";
    }

    private static long NonNegativeTicks(decimal value) => (long)Math.Clamp(value, 0m, long.MaxValue);

    private static void TraceFailure(Exception error)
        => Debug.WriteLine($"Afterglow media session: {error.GetType().Name} (0x{error.HResult:X8})");

    private static T Call<T>(IntPtr self, int slot) where T : Delegate
        => Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(self), slot * IntPtr.Size));

    private static IntPtr GetPointer(IntPtr self, int slot)
    {
        Check(Call<OutPointer>(self, slot)(self, out var value));
        return value;
    }

    private static long GetLong(IntPtr self, int slot)
    {
        Check(Call<OutLong>(self, slot)(self, out var value));
        return value;
    }

    private static bool GetFlag(IntPtr self, int slot)
    {
        Check(Call<OutByte>(self, slot)(self, out var value));
        return value != 0;
    }

    private static string GetString(IntPtr self, int slot)
    {
        var value = GetPointer(self, slot); // HSTRING (not a COM pointer)
        if (value == IntPtr.Zero) return "";
        try
        {
            var buffer = WindowsGetStringRawBuffer(value, out uint length);
            return Marshal.PtrToStringUni(buffer, checked((int)length)) ?? "";
        }
        finally { WindowsDeleteString(value); }
    }

    private static void Check(int result)
    {
        if (result < 0) Marshal.ThrowExceptionForHR(result);
    }

    private static void Release(IntPtr value)
    {
        if (value != IntPtr.Zero) Marshal.Release(value);
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int OutPointer(IntPtr self, out IntPtr value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int OutByte(IntPtr self, out byte value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int LongOutPointer(IntPtr self, long argument, out IntPtr value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int OutInt(IntPtr self, out int value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int OutLong(IntPtr self, out long value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int OutDouble(IntPtr self, out double value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int NoResult(IntPtr self);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoInitialize(uint initType);
    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern void RoUninitialize();
    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoGetActivationFactory(IntPtr className, ref Guid iid, out IntPtr factory);
    [DllImport("combase.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int WindowsCreateString(string value, uint length, out IntPtr hstring);
    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int WindowsDeleteString(IntPtr hstring);
    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern IntPtr WindowsGetStringRawBuffer(IntPtr hstring, out uint length);
}

