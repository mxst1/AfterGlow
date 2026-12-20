using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Afterglow;

/// <summary>
/// Holds the last seconds of sound from one app, in memory only, as 16 kHz mono.
/// Uses Windows process loopback, so it hears that app alone: never the microphone or other apps.
/// </summary>
internal sealed class PlayerSound : IDisposable
{
    public const int Rate = 16000;
    private const int Capacity = Rate * 40;
    private readonly short[] ring = new short[Capacity];
    private readonly object gate = new();
    private volatile bool stopping;
    private long written;
    private double origin = double.NaN; // Clock time of sample zero.

    public bool Failed { get; private set; }
    public string Problem { get; private set; } = "";

    public PlayerSound(int processId)
    {
        var worker = new Thread(() => Run(processId)) { IsBackground = true, Name = "Afterglow player sound" };
        worker.SetApartmentState(ApartmentState.MTA);
        worker.Start();
    }

    /// <summary>Seconds on the system performance counter, the clock Windows stamps audio with.</summary>
    public static double Clock => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    /// <returns>Samples between two clock times, or null when they are not all held.</returns>
    public short[]? Copy(double from, double to)
    {
        lock (gate)
        {
            if (double.IsNaN(origin)) return null;
            long first = (long)((from - origin) * Rate), end = Math.Min(written, (long)((to - origin) * Rate));
            if (first < Math.Max(0, written - Capacity) || end - first < Rate) return null;
            var copy = new short[end - first];
            for (int i = 0; i < copy.Length; i++) copy[i] = ring[(first + i) % Capacity];
            return copy;
        }
    }

    /// <summary>Moves everything recorded since the last call into a queue.</summary>
    /// <param name="cursor">Where the last call ended. Start with a negative number.</param>
    public void Read(ref long cursor, System.Collections.Generic.Queue<short> into)
    {
        lock (gate)
        {
            if (cursor < 0 || written - cursor > Rate / 2) cursor = Math.Max(0, written - Rate / 10); // Never replay old sound.
            while (cursor < written) into.Enqueue(ring[cursor++ % Capacity]);
        }
    }

    /// <summary>Finds a player's process from the name it gives Windows.</summary>
    /// <param name="turn">Zero for the main process. Odd turns try the others, in case that one is silent.</param>
    public static int FindProcess(string sourceId, int turn)
    {
        string id = sourceId.ToLowerInvariant();
        string name = id.EndsWith(".exe") ? id[(id.LastIndexOfAny(['\\', '/', '!']) + 1)..^4]
            : id.Contains("spotify") ? "spotify" : id.Contains("opera") ? "opera" : id.Contains("msedge") ? "msedge"
            : id.Contains("chrome") ? "chrome" : id.Contains("brave") ? "brave" : id.Contains("vivaldi") ? "vivaldi"
            : id.Contains("firefox") || id == "308046b0af4a39cb" ? "firefox" : id.Contains("zunemusic") ? "microsoft.media.player"
            : id.Contains("applemusic") ? "applemusic" : id.Contains("tidal") ? "tidal" : "";
        if (name.Length == 0) return 0;
        var found = Process.GetProcessesByName(name);
        try
        {
            // Helper processes start after the main one, and capture includes every child.
            var ordered = found.Select(p => { try { return (p.Id, p.StartTime); } catch (Exception) { return (p.Id, StartTime: DateTime.MaxValue); } })
                .OrderBy(p => p.StartTime).Select(p => p.Id).ToArray();
            return ordered.Length == 0 ? 0 : ordered[turn % 2 == 0 ? 0 : (turn + 1) / 2 % ordered.Length];
        }
        finally { foreach (var p in found) p.Dispose(); }
    }

    private void Run(int processId)
    {
        IAudioClient? client = null;
        IAudioCaptureClient? capture = null;
        using var ready = new AutoResetEvent(false);
        try
        {
            client = Activate(processId);
            var format = new WaveFormat { Tag = 1, Channels = 1, SamplesPerSec = Rate, BytesPerSec = Rate * 2, BlockAlign = 2, Bits = 16 };
            const uint loopback = 0x20000, callback = 0x40000, convert = 0x80000000, quality = 0x08000000;
            Check(client.Initialize(0, loopback | callback | convert | quality, 2_000_000, 0, ref format, IntPtr.Zero));
            Check(client.SetEventHandle(ready.SafeWaitHandle.DangerousGetHandle()));
            var id = typeof(IAudioCaptureClient).GUID;
            Check(client.GetService(ref id, out object service));
            capture = (IAudioCaptureClient)service;
            Check(client.Start());
            while (!stopping)
            {
                ready.WaitOne(100);
                while (!stopping && capture.GetNextPacketSize(out uint waiting) >= 0 && waiting > 0)
                {
                    Check(capture.GetBuffer(out IntPtr data, out uint frames, out uint flags, out _, out ulong stamp));
                    Store(data, (int)frames, silent: (flags & 2) != 0, stamp);
                    Check(capture.ReleaseBuffer(frames));
                }
            }
            client.Stop();
        }
        catch (Exception error)
        {
            Problem = error.Message;
            Failed = true;
            Trace.WriteLine("Afterglow player sound: " + error.Message);
        }
        finally
        {
            if (capture is not null) Marshal.ReleaseComObject(capture);
            if (client is not null) Marshal.ReleaseComObject(client);
        }
    }

    private void Store(IntPtr data, int frames, bool silent, ulong stamp)
    {
        double now = Clock, at = stamp / 1e7;
        if (Math.Abs(at - now) > 1) at = now - frames / (double)Rate; // Some drivers leave the stamp empty.
        var block = new short[frames];
        if (!silent) Marshal.Copy(data, block, 0, frames);
        lock (gate)
        {
            if (stopping) return;
            if (double.IsNaN(origin)) origin = at;
            long place = (long)((at - origin) * Rate);
            if (place - written > Rate / 20) // The app was silent for a while; keep the timeline true.
            {
                for (long i = place - Math.Min(place - written, Capacity); i < place; i++) ring[i % Capacity] = 0;
                written = place;
            }
            foreach (short sample in block) ring[written++ % Capacity] = sample;
        }
    }

    public void Dispose()
    {
        stopping = true;
        lock (gate) Array.Clear(ring);
    }

    private static IAudioClient Activate(int processId)
    {
        // AUDIOCLIENT_ACTIVATION_PARAMS { process loopback, process id, include its children } in a blob PROPVARIANT.
        IntPtr settings = Marshal.AllocHGlobal(12), variant = Marshal.AllocHGlobal(24);
        try
        {
            Marshal.WriteInt32(settings, 0, 1);
            Marshal.WriteInt32(settings, 4, processId);
            Marshal.WriteInt32(settings, 8, 0);
            for (int i = 0; i < 24; i += 8) Marshal.WriteInt64(variant, i, 0);
            Marshal.WriteInt16(variant, 0, 65);
            Marshal.WriteInt32(variant, 8, 12);
            Marshal.WriteIntPtr(variant, 16, settings);
            var id = typeof(IAudioClient).GUID;
            var done = new Completion();
            Check(ActivateAudioInterfaceAsync("VAD\\Process_Loopback", ref id, variant, done, out var operation));
            if (!done.Ready.Wait(4000)) throw new TimeoutException("Windows did not open the player's sound.");
            Check(operation.GetActivateResult(out int result, out object opened));
            Check(result);
            return (IAudioClient)opened;
        }
        finally
        {
            Marshal.FreeHGlobal(variant);
            Marshal.FreeHGlobal(settings);
        }
    }

    private static void Check(int result) => Marshal.ThrowExceptionForHR(result);

    [DllImport("Mmdevapi.dll", ExactSpelling = true)]
    private static extern int ActivateAudioInterfaceAsync([MarshalAs(UnmanagedType.LPWStr)] string device, ref Guid id, IntPtr settings,
        ICompletion handler, out IActivateOperation operation);

    private sealed class Completion : ICompletion, IAgileObject
    {
        public readonly ManualResetEventSlim Ready = new();
        public int ActivateCompleted(IActivateOperation operation) { Ready.Set(); return 0; }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat
    {
        public ushort Tag, Channels;
        public uint SamplesPerSec, BytesPerSec;
        public ushort BlockAlign, Bits, Extra;
    }

    [ComImport, Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAgileObject { }

    [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICompletion { [PreserveSig] int ActivateCompleted(IActivateOperation operation); }

    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivateOperation
    {
        [PreserveSig] int GetActivateResult(out int result, [MarshalAs(UnmanagedType.IUnknown)] out object opened);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, uint flags, long duration, long period, ref WaveFormat format, IntPtr session);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint frames);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long usual, out long shortest);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr handle);
        [PreserveSig] int GetService(ref Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong position, out ulong stamp);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }
}
