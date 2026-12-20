using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Afterglow;

/// <summary>A readable accent pair and a low-key base drawn from cover art.</summary>
internal readonly record struct ArtworkPalette(Color Accent, Color Secondary, Color Backdrop);

/// <summary>Local album images only. No URI, network lookup, or linked embedded picture is opened.</summary>
internal static class Artwork
{
    private const int MaxBytes = 10 * 1024 * 1024;
    private const int MaxTag = 16 * 1024 * 1024;
    private const int MaxSide = 8192;
    private const int DecodeSide = 768;
    private const int PaletteSide = 30;
    private static readonly string[] Extensions = [".jpg", ".jpeg", ".png"];

    public static BitmapSource? FindForTrack(string? mediaPath)
    {
        if (!TryLocalPath(mediaPath, out var path)) return null;
        return SpecificSidecar(path) ?? Embedded(path) ?? SharedSidecar(path);
    }

    public static BitmapSource? FindSidecar(string? mediaPath)
    {
        if (!TryLocalPath(mediaPath, out var path)) return null;
        return SpecificSidecar(path) ?? SharedSidecar(path);
    }

    private static BitmapSource? SpecificSidecar(string path)
    {
        foreach (string extension in Extensions)
            if (LoadFile(Path.ChangeExtension(path, extension)) is { } image) return image;
        return null;
    }

    private static BitmapSource? SharedSidecar(string path)
    {
        string? folder = Path.GetDirectoryName(path);
        if (folder is null) return null;
        foreach (string stem in new[] { "cover", "folder", "front" })
        foreach (string extension in Extensions)
            if (LoadFile(Path.Combine(folder, stem + extension)) is { } image) return image;
        return null;
    }

    public static BitmapSource? LoadFile(string? path)
    {
        if (!TryLocalPath(path, out var local)) return null;
        string extension = Path.GetExtension(local);
        if (!Array.Exists(Extensions, allowed => string.Equals(allowed, extension, StringComparison.OrdinalIgnoreCase)))
            return null;
        try
        {
            using var input = new FileStream(local, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            long bytes = input.Length;
            if (bytes < 24 || bytes > MaxBytes) return null;
            byte[] data = new byte[(int)bytes];
            input.ReadExactly(data);
            return FromBytes(data);
        }
        catch (Exception ex) when (Recoverable(ex)) { return null; }
    }

    private static bool TryLocalPath(string? path, out string local)
    {
        local = "";
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return false;
        try
        {
            string full = Path.GetFullPath(path);
            // Plain drive-letter paths only; no UNC, device namespace or external URL.
            if (full.Length < 4 || !char.IsAsciiLetter(full[0]) || full[1] != ':' || full[2] != '\\' ||
                full.AsSpan(2).Contains(':')) return false;
            if (new DriveInfo(full[..3]).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.CDRom
                or DriveType.Ram)) return false;
            // Do not auto-follow a link, junction, or provider placeholder when looking for covers.
            string current = full[..3];
            foreach (string part in full[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, part);
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return false;
            }
            local = full;
            return true;
        }
        catch (Exception ex) when (Recoverable(ex)) { return false; }
    }

    public static BitmapSource? FromBytes(byte[]? bytes)
        => bytes is null ? null : Decode(bytes, 0, bytes.Length);

    private static BitmapSource? Decode(byte[] bytes, int start, int length)
    {
        if (length < 24 || length > MaxBytes || !Dimensions(bytes.AsSpan(start, length), out int width, out int height)
            || width < 1 || height < 1 || width > MaxSide || height > MaxSide || (long)width * height > 40_000_000L)
            return null;
        try
        {
            using var stream = new MemoryStream(bytes, start, length, writable: false);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.PreservePixelFormat;
            if (Math.Max(width, height) > DecodeSide)
            {
                if (width >= height) image.DecodePixelWidth = DecodeSide;
                else image.DecodePixelHeight = DecodeSide;
            }
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (Recoverable(ex)) { return null; }
    }

    private static bool Recoverable(Exception ex) => ex is IOException or UnauthorizedAccessException
        or NotSupportedException or ArgumentException or FormatException or InvalidOperationException
        or COMException or System.Security.SecurityException;

    private static bool Dimensions(ReadOnlySpan<byte> data, out int width, out int height)
    {
        width = height = 0;
        if (data.Length < 24) return false;
        if (U32(data) == 0x89504E47 && U32(data[4..]) == 0x0D0A1A0A
            && U32(data[8..]) == 13 && data.Slice(12, 4).SequenceEqual("IHDR"u8))
        {
            uint w = U32(data[16..]), h = U32(data[20..]);
            if (w > MaxSide || h > MaxSide) return false;
            width = (int)w; height = (int)h;
            return true;
        }
        if (data[0] != 0xFF || data[1] != 0xD8 || data[2] != 0xFF) return false;
        int p = 2;
        // Check JPEG SOF dimensions before any WIC decode.
        while (p < data.Length && data[p] == 0xFF)
        {
            while (p < data.Length && data[p] == 0xFF) p++;
            if (p == data.Length) return false;
            byte marker = data[p++];
            if (marker is 0xD9 or 0xDA or 0) return false;
            if (marker == 1 || marker is >= 0xD0 and <= 0xD7) continue;
            if (data.Length - p < 2) return false;
            int length = BinaryPrimitives.ReadUInt16BigEndian(data[p..]);
            if (length < 2 || length > data.Length - p) return false;
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
            {
                if (length < 8) return false;
                height = BinaryPrimitives.ReadUInt16BigEndian(data[(p + 3)..]);
                width = BinaryPrimitives.ReadUInt16BigEndian(data[(p + 5)..]);
                return true;
            }
            p += length;
        }
        return false;
    }

    private static BitmapSource? Embedded(string path)
    {
        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".mp3" or ".flac" or ".m4a" or ".mp4" or ".m4b")) return null;
        try
        {
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return extension switch
            {
                ".mp3" => Mp3Cover(input),
                ".flac" => FlacCover(input),
                _ => Mp4Cover(input)
            };
        }
        catch (Exception ex) when (Recoverable(ex)) { return null; }
    }

    private static BitmapSource? Mp3Cover(Stream file)
    {
        Span<byte> header = stackalloc byte[10];
        file.ReadExactly(header);
        if (!header[..3].SequenceEqual("ID3"u8) || header[3] is not (3 or 4) ||
            (header[5] & 0x80) != 0) return null; // Reject layouts requiring global unsynchronization.
        int version = header[3];
        int length = SynchSafe(header[6..]);
        if (length < 10 || length > MaxTag || length > file.Length - file.Position) return null;
        byte[] tag = new byte[length];
        file.ReadExactly(tag);
        int p = 0;
        if ((header[5] & 0x40) != 0)
        {
            uint size = version == 3 ? U32(tag) : (uint)SynchSafe(tag);
            if (size < 6 || size > tag.Length - 4) return null;
            p = (int)size + (version == 3 ? 4 : 0);
        }
        BitmapSource? fallback = null;
        int covers = 0;
        while (p <= tag.Length - 10 && tag[p] != 0)
        {
            var frame = tag.AsSpan(p);
            long size = version == 3 ? U32(frame[4..]) : SynchSafe(frame[4..]);
            if (size <= 0 || size > frame.Length - 10) break;
            if (frame[..4].SequenceEqual("APIC"u8) && (version == 3 ? (frame[9] & 0xE0) == 0 : (frame[9] & 0x4F) == 0)
                && size >= 5)
            {
                var payload = frame.Slice(10, (int)size);
                int mime = payload[1..].IndexOf((byte)0);
                if (mime is > 0 and < 50 && mime + 3 < payload.Length && !payload.Slice(1,mime).SequenceEqual("-->"u8))
                {
                    int type = payload[mime + 2];
                    if (type == 3 || type == 0 && fallback is null)
                    {
                        if (++covers > 8) return fallback;
                        int photo = EndDescription(payload, mime + 3);
                        var image = photo < 0 ? null : Decode(tag, p + 10 + photo, (int)size - photo);
                        if (type == 3 && image is not null) return image;
                        fallback ??= image;
                    }
                }
            }
            p += 10 + (int)size;
        }
        return fallback;
    }

    private static int SynchSafe(ReadOnlySpan<byte> bytes)
    {
        if (((bytes[0] | bytes[1] | bytes[2] | bytes[3]) & 0x80) != 0) return -1;
        return bytes[0] << 21 | bytes[1] << 14 | bytes[2] << 7 | bytes[3];
    }

    private static int EndDescription(ReadOnlySpan<byte> payload, int start)
    {
        int encoding = payload[0];
        if (encoding is 0 or 3)
        {
            int end = payload[start..].IndexOf((byte)0);
            return end < 0 ? -1 : start + end + 1;
        }
        if (encoding is not (1 or 2)) return -1;
        for (int i = start; i < payload.Length - 1; i += 2)
            if (payload[i] == 0 && payload[i + 1] == 0) return i + 2;
        return -1;
    }

    private static BitmapSource? FlacCover(Stream file)
    {
        Span<byte> header = stackalloc byte[4];
        file.ReadExactly(header);
        if (!header.SequenceEqual("fLaC"u8)) return null;
        BitmapSource? fallback = null;
        int covers = 0;
        for (int count = 0; count < 128 && file.Position < MaxTag; count++)
        {
            file.ReadExactly(header);
            bool last = (header[0] & 0x80) != 0;
            int kind = header[0] & 0x7F, length = header[1] << 16 | header[2] << 8 | header[3];
            if (length > file.Length - file.Position || file.Position + length > MaxTag) return fallback;
            if (kind == 6 && length >= 32 && length <= MaxBytes + 4096)
            {
                byte[] picture = new byte[length];
                file.ReadExactly(picture);
                uint type = U32(picture);
                int i = 4;
                if ((type == 3 || type == 0 && fallback is null) && SkipTagString(picture, ref i, requireLocal: true)
                    && SkipTagString(picture, ref i, requireLocal: false) && i <= picture.Length - 20)
                {
                    i += 16; // width, height, depth and palette count; image header is independently verified.
                    uint size = U32(picture.AsSpan(i));
                    if (size <= picture.Length - i - 4)
                    {
                        if (++covers > 8) return fallback;
                        var image = Decode(picture, i + 4, (int)size);
                        if (type == 3 && image is not null) return image;
                        fallback ??= image;
                    }
                }
            }
            else file.Seek(length, SeekOrigin.Current);
            if (last) return fallback;
        }
        return fallback;
    }

    private static bool SkipTagString(byte[] bytes, ref int p, bool requireLocal)
    {
        if (p > bytes.Length - 4) return false;
        uint size = U32(bytes.AsSpan(p));
        p += 4;
        if (size > bytes.Length - p) return false;
        if (requireLocal && bytes.AsSpan(p, (int)size).SequenceEqual("-->"u8)) return false;
        p += (int)size;
        return true;
    }

    private static BitmapSource? Mp4Cover(Stream file)
    {
        int budget = 8192;
        return SearchBoxes(file, 0, file.Length, 0, insideCover: false, ref budget);
    }

    private static BitmapSource? SearchBoxes(Stream file, long start, long end, int depth, bool insideCover, ref int budget)
    {
        if (depth > 7) return null;
        Span<byte> h = stackalloc byte[8];
        for (long pos = start; pos <= end - 8 && --budget >= 0;)
        {
            file.Position = pos;
            file.ReadExactly(h);
            uint type = U32(h[4..]);
            long nextHeader = pos + 8;
            ulong size = U32(h);
            if (size == 1)
            {
                if (end - pos < 16) return null;
                file.ReadExactly(h);
                size = BinaryPrimitives.ReadUInt64BigEndian(h);
                nextHeader += 8;
            }
            else if (size == 0) size = (ulong)(end - pos);
            if (size < (ulong)(nextHeader - pos) || size > (ulong)(end - pos)) return null;
            long stop = pos + (long)size;
            long body = stop - nextHeader;

            // Traverse only known metadata containers; never parse the audio/video data track.
            if (type is 0x6D6F6F76 or 0x75647461 or 0x6D657461 or 0x696C7374 or 0x636F7672) // moov udta meta ilst covr
            {
                long childStart = nextHeader + (type == 0x6D657461 ? 4 : 0);
                if (childStart <= stop && SearchBoxes(file, childStart, stop, depth + 1, insideCover: type == 0x636F7672, ref budget) is { } image)
                    return image;
            }
            else if (insideCover && type == 0x64617461 && body is >= 32 and <= MaxBytes + 8) // data
            {
                file.Position = nextHeader;
                file.ReadExactly(h);
                // iTunes atom flags 13 (JPEG) or 14 (PNG); decoder uses the actual image header as well.
                if ((U32(h) & 0xFFFFFF) is 13 or 14)
                {
                    byte[] bytes = new byte[(int)body - 8];
                    file.ReadExactly(bytes);
                    if (FromBytes(bytes) is { } decoded) return decoded;
                }
            }
            pos = stop;
        }
        return null;
    }

    private static uint U32(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32BigEndian(bytes);

    public static ArtworkPalette? Extract(BitmapSource? artwork)
    {
        if (artwork is null || artwork.PixelWidth < 1 || artwork.PixelHeight < 1) return null;
        try
        {
            double scale = Math.Min(1, PaletteSide / (double)Math.Max(artwork.PixelWidth, artwork.PixelHeight));
            BitmapSource sample = scale < 1 ? new TransformedBitmap(artwork, new ScaleTransform(scale, scale)) : artwork;
            sample = new FormatConvertedBitmap(sample, PixelFormats.Bgra32, null, 0);
            int width = sample.PixelWidth, height = sample.PixelHeight;
            if (width < 1 || height < 1 || width > PaletteSide + 1 || height > PaletteSide + 1) return null;
            byte[] pixels = new byte[width * height * 4];
            sample.CopyPixels(pixels, width * 4, 0);

            const int bands = 24; 
            double[] score = new double[bands], hueX = new double[bands], hueY = new double[bands], saturations = new double[bands];
            int count = 0;
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int i = 4 * (y * width + x);
                double b = pixels[i] / 255.0, g = pixels[i + 1] / 255.0, r = pixels[i + 2] / 255.0;
                double value = Math.Max(r, Math.Max(g, b)), delta = value - Math.Min(r, Math.Min(g, b));
                double s = value > 0 ? delta / value : 0;
                if (pixels[i + 3] < 110 || s < .18 || delta < .10 || value < .19) continue;
                double hue = (value == r ? (g - b) / delta : value == g ? 2 + (b - r) / delta : 4 + (r - g) / delta) * 60;
                hue = (hue + 360) % 360;
                double center = 1.12 - .16 * Math.Abs((x + .5) / width - .5) - .16 * Math.Abs((y + .5) / height - .5);
                double weight = s * s * (.25 + Math.Min(.85, value)) * center * pixels[i + 3] / 255;
                if (hue is >= 12 and <= 53 && s < .58) weight *= .62; // Keep skin/beige out of a colored scene.
                if (value > .94 && s < .26) weight *= .55;
                int bin = ((int)Math.Round(hue / 15.0) + bands) % bands;
                double angle = hue * Math.PI / 180;
                score[bin] += weight;
                hueX[bin] += Math.Cos(angle) * weight;
                hueY[bin] += Math.Sin(angle) * weight;
                saturations[bin] += s * weight;
                count++;
            }
            if (count < 4 || count < width * height * .035) return null;

            int primary = 0;
            for (int i = 1; i < bands; i++) if (BandScore(i) > BandScore(primary)) primary = i;
            if (BandScore(primary) < .7) return null;
            int secondary = -1;
            for (int i = 0; i < bands; i++)
            {
                int diff = Math.Abs(i - primary);
                if (Math.Min(diff, bands - diff) < 3) continue;
                if (secondary < 0 || BandScore(i) > BandScore(secondary)) secondary = i;
            }

            var (hue1, sat1) = ColorOfBand(primary);
            bool useSecond = secondary >= 0 && BandScore(secondary) > BandScore(primary) * .21;
            var (hue2, sat2) = useSecond ? ColorOfBand(secondary) : (hue1 + (hue1 is > 150 and < 278 ? 44 : -36), sat1);
            var backdrop = Hsv(hue1 + 4, Math.Clamp(sat1 + .1, .41, .84), .19);
            double punch = Math.Clamp(sat1 * .59 + .08, .32, .68);
            Color accent = Hsv(hue1, punch, .99);
            while ((RelativeLuma(accent) + .05) / (RelativeLuma(backdrop) + .05) < 5.25 && punch > .26)
                accent = Hsv(hue1, punch -= .035, .99);
            return new ArtworkPalette(accent, Hsv(hue2, Math.Clamp(sat2 * .75 + .12, .48, .82), .82), backdrop);

            double BandScore(int i) => score[i] + .55 * (score[(i + bands - 1) % bands] + score[(i + 1) % bands]);
            (double, double) ColorOfBand(int i)
            {
                int l = (i + bands - 1) % bands, r = (i + 1) % bands;
                double rx = hueX[i] + .55 * (hueX[l] + hueX[r]);
                double ry = hueY[i] + .55 * (hueY[l] + hueY[r]);
                double sat = (saturations[i] + .55 * (saturations[l] + saturations[r])) / BandScore(i);
                return ((Math.Atan2(ry, rx) * 180 / Math.PI + 360) % 360, sat);
            }
        }
        catch (Exception ex) when (Recoverable(ex)) { return null; }
    }

    private static Color Hsv(double hue, double sat, double value)
    {
        double h = ((hue % 360) + 360) % 360 / 60;
        double chroma = value * sat, x = chroma * (1 - Math.Abs(h % 2 - 1)), m = value - chroma;
        (double r, double g, double b) = (int)h switch
        {
            0 => (chroma, x, 0d), 1 => (x, chroma, 0d), 2 => (0d, chroma, x),
            3 => (0d, x, chroma), 4 => (x, 0d, chroma), _ => (chroma, 0d, x)
        };
        return Color.FromRgb(Quantize(r + m), Quantize(g + m), Quantize(b + m));
    }

    private static double RelativeLuma(Color value)
    {
        static double Linear(byte c)
        {
            double x = c / 255.0;
            return x <= .04045 ? x / 12.92 : Math.Pow((x + .055) / 1.055, 2.4);
        }
        return .2126 * Linear(value.R) + .7152 * Linear(value.G) + .0722 * Linear(value.B);
    }

    private static byte Quantize(double value) => (byte)Math.Round(Math.Clamp(value, 0, 1) * 255);
}

