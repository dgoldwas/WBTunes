using System.Buffers.Binary;

namespace WBTunes.Audio;

/// <summary>An image's format and pixel size, read from its header alone, without decoding it.</summary>
public readonly record struct ImageInfo(string Format, int Width, int Height)
{
    public int LongestSide => Math.Max(Width, Height);
}

public static class ImageHeader
{
    /// <summary>The format and size of <paramref name="data"/>, or null when the header isn't one of JPEG, PNG, GIF, BMP or WebP or can't be read.</summary>
    public static ImageInfo? Read(ReadOnlySpan<byte> data)
    {
        try
        {
            if (data.Length >= 24 && data[0] == 0x89 && data[1] == (byte)'P' && data[2] == (byte)'N' && data[3] == (byte)'G')
                return new ImageInfo("PNG", (int)BinaryPrimitives.ReadUInt32BigEndian(data[16..]), (int)BinaryPrimitives.ReadUInt32BigEndian(data[20..]));
            if (data.Length >= 4 && data[0] == 0xFF && data[1] == 0xD8) return Jpeg(data);
            if (data.Length >= 10 && data[0] == (byte)'G' && data[1] == (byte)'I' && data[2] == (byte)'F')
                return new ImageInfo("GIF", BinaryPrimitives.ReadUInt16LittleEndian(data[6..]), BinaryPrimitives.ReadUInt16LittleEndian(data[8..]));
            if (data.Length >= 26 && data[0] == (byte)'B' && data[1] == (byte)'M')
                return new ImageInfo("BMP", Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(data[18..])), Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(data[22..])));
            if (data.Length >= 30 && data[..4].SequenceEqual("RIFF"u8) && data[8..12].SequenceEqual("WEBP"u8)) return WebP(data);
        }
        catch (ArgumentOutOfRangeException) { }
        return null;
    }

    /// <summary>A JPEG without its EXIF, XMP, Photoshop and comment segments, for decoders that give up on broken metadata; null when it isn't a JPEG
    /// whose segments can be followed. Colour profile (APP2) and Adobe (APP14) segments are kept, as they change how the pixels are read.</summary>
    public static byte[]? WithoutJpegMetadata(byte[] data)
    {
        if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8) return null;
        using var output = new MemoryStream(data.Length);
        output.Write(data, 0, 2);
        var i = 2;
        while (i + 4 <= data.Length)
        {
            if (data[i] != 0xFF) return null;
            var marker = data[i + 1];
            if (marker == 0xFF) { i++; continue; }
            var length = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(i + 2));
            if (length < 2 || i + 2 + length > data.Length) return null;
            // From the start of scan on, the rest is image data.
            if (marker == 0xDA) { output.Write(data, i, data.Length - i); return output.ToArray(); }
            if (marker is not (0xE1 or 0xED or 0xFE)) output.Write(data, i, 2 + length);
            i += 2 + length;
        }
        return null;
    }

    static ImageInfo? Jpeg(ReadOnlySpan<byte> data)
    {
        var i = 2;
        while (i + 4 <= data.Length)
        {
            if (data[i] != 0xFF) { i++; continue; }
            var marker = data[i + 1];
            if (marker == 0xFF) { i++; continue; }
            // Markers without a length.
            if (marker is 0x01 or (>= 0xD0 and <= 0xD9)) { i += 2; continue; }
            var length = BinaryPrimitives.ReadUInt16BigEndian(data[(i + 2)..]);
            // Start of frame: every SOFn except DHT (C4), JPG (C8) and DAC (CC).
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
            {
                if (i + 9 > data.Length) return null;
                return new ImageInfo("JPEG", BinaryPrimitives.ReadUInt16BigEndian(data[(i + 7)..]), BinaryPrimitives.ReadUInt16BigEndian(data[(i + 5)..]));
            }
            if (length < 2) return null;
            i += 2 + length;
        }
        return null;
    }

    static ImageInfo? WebP(ReadOnlySpan<byte> data)
    {
        var chunk = data[12..16];
        if (chunk.SequenceEqual("VP8X"u8)) return new ImageInfo("WebP", 1 + (data[24] | data[25] << 8 | data[26] << 16), 1 + (data[27] | data[28] << 8 | data[29] << 16));
        if (chunk.SequenceEqual("VP8 "u8)) return new ImageInfo("WebP", BinaryPrimitives.ReadUInt16LittleEndian(data[26..]) & 0x3FFF, BinaryPrimitives.ReadUInt16LittleEndian(data[28..]) & 0x3FFF);
        if (chunk.SequenceEqual("VP8L"u8)) { var bits = BinaryPrimitives.ReadUInt32LittleEndian(data[21..]); return new ImageInfo("WebP", (int)(bits & 0x3FFF) + 1, (int)(bits >> 14 & 0x3FFF) + 1); }
        return null;
    }
}
