using System.Buffers.Binary;
using KeylessHarness.Desktop;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>P-3: Clipboard image magic detection and Windows CF_DIB / CF_DIBV5 -> BMP conversion.</summary>
public class ClipboardImageTests
{
    static byte[] MakeDib(int headerSize, int width, int height, ushort bpp, uint compression = 0, int extraBytes = 0)
    {
        var rowStride = ((width * bpp + 31) / 32) * 4;
        var pixelBytes = rowStride * Math.Abs(height);
        var buf = new byte[headerSize + extraBytes + pixelBytes];
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0, 4), headerSize);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(4, 4), width);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(8, 4), height);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(12, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(14, 2), bpp);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(16, 4), compression);
        buf[^1] = 0x7F;
        return buf;
    }

    [Fact]
    public void DetectImageExtension_recognizes_common_image_formats_and_rejects_text()
    {
        Assert.Equal(".png", ClipboardImages.DetectImageExtension(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0 }));
        Assert.Equal(".jpg", ClipboardImages.DetectImageExtension(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }));
        Assert.Equal(".gif", ClipboardImages.DetectImageExtension("GIF89a..."u8));
        Assert.Equal(".webp", ClipboardImages.DetectImageExtension("RIFF\x10\x00\x00\x00WEBP"u8));
        Assert.Equal(".bmp", ClipboardImages.DetectImageExtension("BM\x36\x00\x00\x00"u8));
        Assert.Null(ClipboardImages.DetectImageExtension("plain text"u8));
    }

    [Fact]
    public void DibToBmp_wraps_32bit_dib_and_bitfields_with_valid_bitmap_file_header()
    {
        var dib32 = MakeDib(headerSize: 40, width: 2, height: -2, bpp: 32);
        var bmp32 = ClipboardImages.DibToBmp(dib32);
        Assert.NotNull(bmp32);
        Assert.Equal(".bmp", ClipboardImages.DetectImageExtension(bmp32));
        Assert.Equal((uint)(14 + dib32.Length), BinaryPrimitives.ReadUInt32LittleEndian(bmp32.AsSpan(2, 4)));
        Assert.Equal(54u, BinaryPrimitives.ReadUInt32LittleEndian(bmp32.AsSpan(10, 4)));
        Assert.Equal(0x7F, bmp32[^1]);

        var dibBitfields = MakeDib(headerSize: 40, width: 2, height: 2, bpp: 32, compression: 3, extraBytes: 12);
        var bmpBf = ClipboardImages.DibToBmp(dibBitfields);
        Assert.NotNull(bmpBf);
        Assert.Equal(66u, BinaryPrimitives.ReadUInt32LittleEndian(bmpBf.AsSpan(10, 4)));

        var dibV5 = MakeDib(headerSize: 124, width: 4, height: 4, bpp: 32, compression: 3);
        var bmpV5 = ClipboardImages.DibToBmp(dibV5);
        Assert.NotNull(bmpV5);
        Assert.Equal(138u, BinaryPrimitives.ReadUInt32LittleEndian(bmpV5.AsSpan(10, 4)));
    }

    [Fact]
    public void DibToBmp_rejects_truncated_or_invalid_headers()
    {
        Assert.Null(ClipboardImages.DibToBmp(new byte[10]));
        Assert.Null(ClipboardImages.DibToBmp(new byte[40])); // headerSize = 0
        var badHeader = new byte[40];
        BinaryPrimitives.WriteInt32LittleEndian(badHeader, 200);
        Assert.Null(ClipboardImages.DibToBmp(badHeader));
    }
}
