using SkiaSharp;

namespace MyDrawVector.Core.Export;

internal static class FontTableExtractor
{
    private const uint TrueTypeFlavor = 0x00010000;
    private const uint OpenTypeFlavor = 0x4F54544F;
    private const uint TtcTag = 0x74746366;
    private const uint HeadTag = 0x68656164;

    public static byte[] Extract(SKTypeface typeface)
    {
        using var stream = typeface.OpenStream(out _);
        if (stream is not null && stream.Length > 0)
        {
            var source = ReadAll(stream);
            if (source.Length >= 4 && ReadUInt32(source, 0) != TtcTag)
            {
                return source;
            }
        }

        return BuildStandaloneFont(typeface);
    }

    private static byte[] BuildStandaloneFont(SKTypeface typeface)
    {
        var tables = new List<(uint Tag, byte[] Data)>();
        foreach (var tag in typeface.GetTableTags())
        {
            byte[] data;
            try
            {
                data = typeface.GetTableData(tag);
            }
            catch (Exception)
            {
                continue;
            }

            if (data.Length == 0)
            {
                continue;
            }

            if (tag == HeadTag && data.Length >= 12)
            {
                data[8] = 0;
                data[9] = 0;
                data[10] = 0;
                data[11] = 0;
            }

            tables.Add((tag, data));
        }

        if (tables.Count == 0)
        {
            throw new InvalidOperationException("無法取得字型資料。");
        }

        tables.Sort((a, b) => a.Tag.CompareTo(b.Tag));
        var flavor = tables.Any(table => table.Tag == 0x43464620) ? OpenTypeFlavor : TrueTypeFlavor;
        var count = tables.Count;
        var searchRange = 1;
        var entrySelector = 0;
        while (searchRange * 2 <= count)
        {
            searchRange *= 2;
            entrySelector++;
        }

        searchRange *= 16;
        var rangeShift = (count * 16) - searchRange;

        using var output = new MemoryStream();
        WriteUInt32(output, flavor);
        WriteUInt16(output, (ushort)count);
        WriteUInt16(output, (ushort)searchRange);
        WriteUInt16(output, (ushort)entrySelector);
        WriteUInt16(output, (ushort)rangeShift);

        var offset = 12 + (count * 16);
        var records = new List<(uint Tag, uint Checksum, uint Offset, uint Length, byte[] Data)>();
        foreach (var (tag, data) in tables)
        {
            records.Add((tag, Checksum(data), (uint)offset, (uint)data.Length, data));
            offset += (data.Length + 3) & ~3;
        }

        foreach (var record in records)
        {
            WriteUInt32(output, record.Tag);
            WriteUInt32(output, record.Checksum);
            WriteUInt32(output, record.Offset);
            WriteUInt32(output, record.Length);
        }

        foreach (var record in records)
        {
            output.Write(record.Data);
            var padding = ((record.Data.Length + 3) & ~3) - record.Data.Length;
            for (var i = 0; i < padding; i++)
            {
                output.WriteByte(0);
            }
        }

        var bytes = output.ToArray();
        var head = records.FirstOrDefault(record => record.Tag == HeadTag);
        if (head.Data is not null)
        {
            var adjustment = 0xB1B0AFBAu - Checksum(bytes);
            var position = (int)head.Offset + 8;
            bytes[position] = (byte)(adjustment >> 24);
            bytes[position + 1] = (byte)(adjustment >> 16);
            bytes[position + 2] = (byte)(adjustment >> 8);
            bytes[position + 3] = (byte)adjustment;
        }

        return bytes;
    }

    private static byte[] ReadAll(SKStreamAsset stream)
    {
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = stream.Read(buffer, buffer.Length)) > 0)
        {
            output.Write(buffer, 0, read);
        }

        return output.ToArray();
    }

    private static void WriteUInt16(Stream stream, ushort value)
    {
        stream.WriteByte((byte)(value >> 8));
        stream.WriteByte((byte)value);
    }

    private static void WriteUInt32(Stream stream, uint value)
    {
        stream.WriteByte((byte)(value >> 24));
        stream.WriteByte((byte)(value >> 16));
        stream.WriteByte((byte)(value >> 8));
        stream.WriteByte((byte)value);
    }

    private static uint ReadUInt32(byte[] data, int offset)
    {
        return ((uint)data[offset] << 24)
            | ((uint)data[offset + 1] << 16)
            | ((uint)data[offset + 2] << 8)
            | data[offset + 3];
    }

    private static uint Checksum(ReadOnlySpan<byte> data)
    {
        uint sum = 0;
        var index = 0;
        for (; index + 4 <= data.Length; index += 4)
        {
            sum += ((uint)data[index] << 24)
                | ((uint)data[index + 1] << 16)
                | ((uint)data[index + 2] << 8)
                | data[index + 3];
        }

        if (index < data.Length)
        {
            uint last = 0;
            var shift = 24;
            for (; index < data.Length; index++, shift -= 8)
            {
                last |= (uint)data[index] << shift;
            }

            sum += last;
        }

        return sum;
    }
}
