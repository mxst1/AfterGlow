using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;

namespace Afterglow;

internal readonly record struct MediaTrackIdentity(string App, string Title, string Artist, string Album, int AlbumTrack)
{
    // Length prefixes prevent punctuation in song metadata from aliasing different sessions.
    public string Key => $"{App.Length}:{App}{Title.Length}:{Title}{Artist.Length}:{Artist}{Album.Length}:{Album}{AlbumTrack}";
}

internal sealed record LiveArtwork(BitmapSource Image, ArtworkPalette? Palette);

/// <summary>Keep a single cover in memory, with a slower refresh than the playback poll.</summary>
internal sealed class LiveArtworkCache
{
    private MediaTrackIdentity? owner;
    private long refreshAt;
    private byte[]? encoded;
    private LiveArtwork? cover;

    public void Reset() { owner = null; refreshAt = 0; encoded = null; cover = null; }

    public LiveArtwork? Read(MediaTrackIdentity track, bool hasThumbnail, long now, Func<byte[]?> fetch)
    {
        bool changedTrack = owner != track;
        if (!hasThumbnail)
        {
            Reset();
            return null;
        }
        if (!changedTrack && now < refreshAt) return cover;
        owner = track;

        // Providers sometimes publish the text first and supply the image on a later poll.
        byte[]? next = fetch();
        refreshAt = now + (next is null ? 600 : 2000);
        if (ReferenceEquals(next, encoded) || next is not null && next.AsSpan().SequenceEqual(encoded))
            return cover;
        encoded = next;
        var image = Artwork.FromBytes(next);
        cover = image is null ? null : new LiveArtwork(image, Artwork.Extract(image));
        return cover;
    }
}

public sealed partial class NowPlaying
{
    private readonly LiveArtworkCache liveArt = new();
    private const int ThumbnailSlot = 15;
    private const ulong MaxThumbnailBytes = 6 * 1024 * 1024;
    private const string DataReaderName = "Windows.Storage.Streams.DataReader";
    private static readonly Guid RandomAccessStreamIid = new("905a0fe1-bc53-11df-8c49-001e4fc686da");
    private static readonly Guid DataReaderFactoryIid = new("d7527847-57da-4e15-914c-06806699a098");

    private LiveArtwork? ReadTrackArtwork(IntPtr media, MediaTrackIdentity track)
    {
        IntPtr reference = IntPtr.Zero;
        try
        {
            reference = GetPointer(media, ThumbnailSlot);
            return liveArt.Read(track, reference != IntPtr.Zero, Environment.TickCount64, () => TryReadThumbnail(reference));
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or ArgumentException)
        {
            TraceFailure(error);
            liveArt.Reset();
            return null;
        }
        finally { Release(reference); }
    }

    internal byte[]? TryReadThumbnail(IntPtr reference)
    {
        if (reference == IntPtr.Zero) return null;
        IntPtr open = IntPtr.Zero, withContentType = IntPtr.Zero, access = IntPtr.Zero, input = IntPtr.Zero,
            name = IntPtr.Zero, factory = IntPtr.Zero, reader = IntPtr.Zero, load = IntPtr.Zero;
        try
        {
            open = GetPointer(reference, 6); // IRandomAccessStreamReference.OpenReadAsync
            if (!WaitForOperation(open, 540)) return null;
            withContentType = GetPointer(open, AsyncResultSlot);
            if (withContentType == IntPtr.Zero) return null;
            var iid = RandomAccessStreamIid;
            Check(Marshal.QueryInterface(withContentType, in iid, out access));
            Check(Call<OutUInt64>(access, 6)(access, out ulong size)); // IRandomAccessStream.Size
            if (size is < 24 or > MaxThumbnailBytes) return null;
            Check(Call<UInt64OutPointer>(access, 8)(access, 0, out input)); // GetInputStreamAt(0)
            if (input == IntPtr.Zero) return null;

            iid = DataReaderFactoryIid;
            Check(WindowsCreateString(DataReaderName, (uint)DataReaderName.Length, out name));
            Check(RoGetActivationFactory(name, ref iid, out factory));
            Check(Call<PointerOutPointer>(factory, 6)(factory, input, out reader));
            if (reader == IntPtr.Zero) return null;
            uint count = (uint)size;
            Check(Call<UInt32OutPointer>(reader, 29)(reader, count, out load)); // IDataReader.LoadAsync
            if (!WaitForOperation(load, 640)) return null;
            Check(Call<OutUInt32>(load, AsyncResultSlot)(load, out uint loaded));
            if (loaded != count) return null;
            byte[] bytes = new byte[count];
            // The LPArray is pinned for this call; ReadBytes copies exactly count bytes.
            Check(Call<ReadBytes>(reader, 14)(reader, count, bytes));
            return bytes;
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or ArgumentException)
        {
            TraceFailure(error);
            return null;
        }
        finally
        {
            Release(load); Release(reader); Release(factory);
            if (name != IntPtr.Zero) WindowsDeleteString(name);
            Release(input); Release(access); Release(withContentType); Release(open);
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int OutUInt32(IntPtr self, out uint value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int OutUInt64(IntPtr self, out ulong value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int UInt32OutPointer(IntPtr self, uint argument, out IntPtr value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int UInt64OutPointer(IntPtr self, ulong argument, out IntPtr value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int PointerOutPointer(IntPtr self, IntPtr argument, out IntPtr value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ReadBytes(IntPtr self, uint count,
        [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] byte[] value);
}