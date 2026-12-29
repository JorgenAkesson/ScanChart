using System.Buffers.Binary;
using System.Text;

namespace ScanChart;

public static class PngMetadata
{
    public static string ReadScanChart(byte[] png)
    {
        if (png.Length < 33 || !png.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
            !png.AsSpan(12, 4).SequenceEqual("IHDR"u8))
            throw new InvalidDataException("Expected a PNG image.");
        string? json = null;
        var offset = 8;
        while (offset <= png.Length - 12)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(offset, 4));
            if (length > png.Length - offset - 12) throw new InvalidDataException("Truncated PNG chunk.");
            var typeAndData = png.AsSpan(offset + 4, (int)length + 4);
            if (BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(offset + 8 + (int)length, 4)) != Crc32(typeAndData))
                throw new InvalidDataException("Invalid PNG checksum.");
            var data = png.AsSpan(offset + 8, (int)length);
            if (png.AsSpan(offset + 4, 4).SequenceEqual("iTXt"u8) &&
                data.StartsWith("ScanChart\0\0\0\0\0"u8))
            {
                if (json is not null) throw new InvalidDataException("Duplicate ScanChart metadata.");
                json = new UTF8Encoding(false, true).GetString(data[14..]);
            }
            if (png.AsSpan(offset + 4, 4).SequenceEqual("IEND"u8))
            {
                if (length != 0 || offset + 12 != png.Length) throw new InvalidDataException("Invalid PNG end chunk.");
                return json ?? throw new InvalidDataException("ScanChart metadata is missing.");
            }
            offset += (int)length + 12;
        }
        throw new InvalidDataException("PNG end chunk not found.");
    }

    public static byte[] Embed(byte[] png, string json)
    {
        if (png.Length < 33 || !png.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
            !png.AsSpan(12, 4).SequenceEqual("IHDR"u8))
            throw new InvalidDataException("Expected a PNG image.");
        var offset = 8;
        while (offset <= png.Length - 12)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(offset, 4));
            if (length > png.Length - offset - 12) throw new InvalidDataException("Truncated PNG chunk.");
            if (png.AsSpan(offset + 4, 4).SequenceEqual("IEND"u8))
            {
                if (length != 0 || offset + 12 != png.Length)
                    throw new InvalidDataException("Invalid PNG end chunk.");
                var text = Encoding.UTF8.GetBytes("ScanChart\0\0\0\0\0" + json);
                var chunk = new byte[text.Length + 12];
                BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(0, 4), (uint)text.Length);
                "iTXt"u8.CopyTo(chunk.AsSpan(4));
                text.CopyTo(chunk, 8);
                BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(chunk.Length - 4), Crc32(chunk.AsSpan(4, chunk.Length - 8)));
                var result = new byte[png.Length + chunk.Length];
                png.AsSpan(0, offset).CopyTo(result);
                chunk.CopyTo(result, offset);
                png.AsSpan(offset).CopyTo(result.AsSpan(offset + chunk.Length));
                return result;
            }
            offset += (int)length + 12;
        }
        throw new InvalidDataException("PNG end chunk not found.");
    }

    private static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        var crc = uint.MaxValue;
        foreach (var value in bytes)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0xedb88320u);
        }
        return ~crc;
    }
}
