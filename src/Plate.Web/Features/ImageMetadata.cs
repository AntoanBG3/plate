using static System.Buffers.Binary.BinaryPrimitives;

namespace Plate.Web.Features;

/// <summary>Validate container boundaries before copying retained segments. Pixel data is never re-encoded.</summary>
public static class ImageMetadata
{
    public static byte[]? Strip(byte[] bytes, string type)
    {
        using var output = new MemoryStream(bytes.Length);
        bool valid = type switch
        {
            "image/jpeg" => Jpeg(bytes, output),
            "image/png" => Png(bytes, output),
            "image/webp" => WebP(bytes, output),
            _ => false,
        };
        return valid ? output.ToArray() : null;
    }

    private static bool Jpeg(ReadOnlySpan<byte> b, MemoryStream output)
    {
        if (b.Length < 2 || b[0] != 0xff || b[1] != 0xd8) return false;
        output.Write(b[..2]);
        int i = 2;
        bool frame = false, scan = false;
        while (i < b.Length)
        {
            int start = i;
            if (b[i] != 0xff) return false;
            while (i < b.Length && b[i] == 0xff) i++;
            if (i == b.Length) return false;
            var marker = b[i++];
            if (marker == 0xd9)
            {
                output.Write(b[start..i]);
                return scan && i == b.Length;
            }
            if (marker is < 0xc0 or >= 0xd0 and <= 0xd8 || b.Length - i < 2) return false;
            var length = ReadUInt16BigEndian(b[i..]);
            if (length < 2 || length > b.Length - i) return false;
            if (marker is >= 0xc0 and <= 0xcf and not (0xc4 or 0xc8 or 0xcc))
            {
                if (length < 11) return false;
                frame = true;
            }
            i += length;
            // Canvas applies orientation before upload. A plain screenshot can lose its EXIF rotation.
            if (marker is not (0xe1 or 0xed or 0xfe)) output.Write(b[start..i]);
            if (marker != 0xda) continue;
            if (!frame || length < 8) return false;
            scan = true;
            // Progressive images can have metadata between scans. Stuffed FFs and restarts are data.
            start = i;
            while (i + 1 < b.Length)
            {
                if (b[i] != 0xff) i++;
                else if (b[i + 1] is 0 or >= 0xd0 and <= 0xd7) i += 2;
                else break;
            }
            if (start == i) return false;
            output.Write(b[start..i]);
        }
        return false;
    }

    private static bool Png(ReadOnlySpan<byte> b, MemoryStream output)
    {
        if (b.Length < 8) return false;
        output.Write(b[..8]);
        bool pixels = false;
        for (int i = 8; b.Length - i >= 12;)
        {
            var size = ReadUInt32BigEndian(b[i..]);
            if (size > b.Length - i - 12) return false;
            var chunk = b.Slice(i, 12 + (int)size);
            var kind = chunk[4..8];
            if (i == 8 ? !kind.SequenceEqual("IHDR"u8) || size != 13 : kind.SequenceEqual("IHDR"u8)) return false;
            if (kind.SequenceEqual("IDAT"u8) && size > 0) pixels = true;
            if (!kind.SequenceEqual("eXIf"u8) && !kind.SequenceEqual("tEXt"u8) &&
                !kind.SequenceEqual("iTXt"u8) && !kind.SequenceEqual("zTXt"u8)) output.Write(chunk);
            i += chunk.Length;
            if (kind.SequenceEqual("IEND"u8)) return pixels && size == 0 && i == b.Length;
        }
        return false;
    }

    private static bool WebP(ReadOnlySpan<byte> b, MemoryStream output)
    {
        if (b.Length < 12 || ReadUInt32LittleEndian(b[4..]) != b.Length - 8) return false;
        output.Write(b[..12]);
        int i = 12;
        bool pixels = false;
        while (b.Length - i >= 8)
        {
            var kind = b.Slice(i, 4);
            var size = ReadUInt32LittleEndian(b[(i + 4)..]);
            if (size > b.Length - i - 8 || size + (size & 1) > b.Length - i - 8) return false;
            var chunk = b.Slice(i, 8 + (int)(size + (size & 1)));
            if (!kind.SequenceEqual("EXIF"u8) && !kind.SequenceEqual("XMP "u8)) output.Write(chunk);
            if (kind.SequenceEqual("VP8X"u8))
            {
                if (i != 12 || size != 10) return false;
                output.GetBuffer()[20] &= 0xf3;
            }
            if (kind.SequenceEqual("VP8 "u8) && size >= 10 || kind.SequenceEqual("VP8L"u8) && size >= 5 ||
                kind.SequenceEqual("ANMF"u8) && size >= 24) pixels = true;
            i += chunk.Length;
        }
        WriteUInt32LittleEndian(output.GetBuffer().AsSpan(4), (uint)output.Length - 8);
        return pixels && i == b.Length;
    }
}
