using System.Buffers.Binary;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;

namespace KeylessHarness.Desktop;

/// <summary>P-3: Clipboard image & file extraction for Desktop Ctrl+V paste (PNG, JPEG, WebP, GIF, BMP, Windows CF_DIB/CF_DIBV5, and file drops).</summary>
public static class ClipboardImages
{
    public sealed record PastedFile(string Name, byte[] Bytes);

    static readonly string[] DirectImageFormats =
    {
        "image/png", "PNG", "public.png",
        "image/jpeg", "image/jpg", "JPEG",
        "image/webp", "image/gif",
        "image/bmp", "image/x-ms-bmp",
    };

    static readonly string[] DibFormats =
    {
        "DeviceIndependentBitmap", "CF_DIBV5", "CF_DIB", "Format17", "Format8",
    };

    /// <summary>Detect an image file extension from magic header bytes, or null if unrecognized.</summary>
    public static string DetectImageExtension(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 8 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47
            && data[4] == 0x0D && data[5] == 0x0A && data[6] == 0x1A && data[7] == 0x0A)
            return ".png";
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
            return ".jpg";
        if (data.Length >= 6 && data[0] == (byte)'G' && data[1] == (byte)'I' && data[2] == (byte)'F'
            && data[3] == (byte)'8' && (data[4] == (byte)'7' || data[4] == (byte)'9') && data[5] == (byte)'a')
            return ".gif";
        if (data.Length >= 12 && data[0] == (byte)'R' && data[1] == (byte)'I' && data[2] == (byte)'F' && data[3] == (byte)'F'
            && data[8] == (byte)'W' && data[9] == (byte)'E' && data[10] == (byte)'B' && data[11] == (byte)'P')
            return ".webp";
        if (data.Length >= 2 && data[0] == (byte)'B' && data[1] == (byte)'M')
            return ".bmp";
        return null;
    }

    /// <summary>Wrap a raw Windows CF_DIB / CF_DIBV5 payload in a standard 14-byte BITMAPFILEHEADER so it is a valid .bmp file.</summary>
    public static byte[] DibToBmp(ReadOnlySpan<byte> dib)
    {
        if (dib.Length < 40) return null;
        var headerSize = BinaryPrimitives.ReadInt32LittleEndian(dib);
        if (headerSize < 40 || headerSize > dib.Length) return null;
        var width = BinaryPrimitives.ReadInt32LittleEndian(dib.Slice(4, 4));
        var height = BinaryPrimitives.ReadInt32LittleEndian(dib.Slice(8, 4));
        var bpp = BinaryPrimitives.ReadUInt16LittleEndian(dib.Slice(14, 2));
        var compression = BinaryPrimitives.ReadUInt32LittleEndian(dib.Slice(16, 4));
        var colorsUsed = BinaryPrimitives.ReadUInt32LittleEndian(dib.Slice(32, 4));
        if (width <= 0 || height == 0 || bpp == 0) return null;

        long paletteBytes = 0;
        if (bpp <= 8)
        {
            var entries = colorsUsed > 0 ? colorsUsed : (1u << bpp);
            paletteBytes = entries * 4L;
        }
        else if (compression == 3 && headerSize == 40)
        {
            // BI_BITFIELDS on a 40-byte BITMAPINFOHEADER stores three 4-byte channel masks immediately after the header.
            paletteBytes = 12;
        }

        long pixelOffset = 14L + headerSize + paletteBytes;
        long totalSize = 14L + dib.Length;
        if (pixelOffset > totalSize || totalSize > int.MaxValue) return null;

        var bmp = new byte[totalSize];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(2, 4), (uint)totalSize);
        BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(10, 4), (uint)pixelOffset);
        dib.CopyTo(bmp.AsSpan(14));
        return bmp;
    }

    static byte[] ExtractBytes(object raw) => raw switch
    {
        byte[] arr => arr,
        MemoryStream ms => ms.ToArray(),
        Stream s => ReadStream(s),
        _ => null,
    };

    static byte[] ReadStream(Stream s)
    {
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    static string TimestampName(string ext) => $"pasted-{DateTime.Now:yyyyMMdd-HHmmss}{ext}";

    /// <summary>Inspect the system clipboard for pasted files or images. Returns empty if clipboard contains only plain text.</summary>
    public static async Task<List<PastedFile>> ReadClipboardAsync(IClipboard clipboard, long maxBytes = 25 * 1024 * 1024)
    {
        var result = new List<PastedFile>();
        if (clipboard == null) return result;

        string[] formats;
        try { formats = await clipboard.GetFormatsAsync() ?? Array.Empty<string>(); }
        catch { return result; }
        if (formats.Length == 0) return result;

        var fmtSet = new HashSet<string>(formats, StringComparer.OrdinalIgnoreCase);

        // 1. Copied files from Explorer / Finder (IStorageItem list or FileNames)
        if (fmtSet.Contains(DataFormats.Files))
        {
            try
            {
                if (await clipboard.GetDataAsync(DataFormats.Files) is IEnumerable<IStorageItem> items)
                {
                    foreach (var item in items)
                    {
                        var path = item.TryGetLocalPath();
                        if (string.IsNullOrEmpty(path) || !File.Exists(path)) continue;
                        var fi = new FileInfo(path);
                        if (fi.Length <= 0 || fi.Length > maxBytes) continue;
                        result.Add(new PastedFile(fi.Name, await File.ReadAllBytesAsync(path)));
                    }
                    if (result.Count > 0) return result;
                }
            }
            catch { }
        }

        // 2. Direct encoded image bytes (PNG, JPEG, WebP, GIF, BMP)
        foreach (var candidate in DirectImageFormats)
        {
            var actual = formats.FirstOrDefault(f => string.Equals(f, candidate, StringComparison.OrdinalIgnoreCase));
            if (actual == null) continue;
            try
            {
                var bytes = ExtractBytes(await clipboard.GetDataAsync(actual));
                if (bytes == null || bytes.Length == 0 || bytes.Length > maxBytes) continue;
                var ext = DetectImageExtension(bytes);
                if (ext == null) continue;
                result.Add(new PastedFile(TimestampName(ext), bytes));
                return result;
            }
            catch { }
        }

        // 3. Windows CF_DIB / CF_DIBV5 screenshot bitmap (Win+Shift+S, PrintScreen, Snipping Tool)
        foreach (var candidate in DibFormats)
        {
            var actual = formats.FirstOrDefault(f => string.Equals(f, candidate, StringComparison.OrdinalIgnoreCase));
            if (actual == null) continue;
            try
            {
                var raw = ExtractBytes(await clipboard.GetDataAsync(actual));
                if (raw == null || raw.Length < 40 || raw.Length > maxBytes) continue;
                var bmp = DetectImageExtension(raw) == ".bmp" ? raw : DibToBmp(raw);
                if (bmp == null || bmp.Length > maxBytes) continue;
                result.Add(new PastedFile(TimestampName(".bmp"), bmp));
                return result;
            }
            catch { }
        }

        return result;
    }
}
