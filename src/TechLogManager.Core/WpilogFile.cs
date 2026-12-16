using System.Buffers.Binary;
using System.Text;

namespace TechLogManager;

/// <summary>
/// Reads the records of a .wpilog file, see
/// https://github.com/wpilibsuite/allwpilib/blob/main/wpiutil/doc/datalog.adoc.
/// A truncated file (robot turned off while recording) is read up to the last complete record.
/// </summary>
internal sealed class WpilogFile
{
    private const int HeaderLength = 12;
    private static readonly byte[] Magic = "WPILOG"u8.ToArray();

    private readonly byte[] _data;
    private readonly int _recordsStart;

    private WpilogFile(byte[] data, int recordsStart)
    {
        _data = data;
        _recordsStart = recordsStart;
    }

    /// <summary>The header of the file, to copy it as is.</summary>
    public ReadOnlySpan<byte> Header => _data.AsSpan(0, _recordsStart);

    /// <exception cref="InvalidDataException">The file is not a WPILib log.</exception>
    public static async Task<WpilogFile> ReadAsync(string path, CancellationToken ct = default)
    {
        return new WpilogFile(await File.ReadAllBytesAsync(path, ct), path);
    }

    internal WpilogFile(byte[] data, string name = "log") : this(data, ReadHeader(data, name))
    {
    }

    private static int ReadHeader(byte[] data, string name)
    {
        if (data.Length >= HeaderLength && data.AsSpan().StartsWith(Magic) &&
            BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(6)) >= 0x0100)
        {
            var end = HeaderLength + (long)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8));
            if (end <= data.Length) return (int)end;
        }

        throw new InvalidDataException($"{Path.GetFileName(name)} is not a valid .wpilog file");
    }

    public IEnumerable<WpilogRecord> Records()
    {
        var pos = _recordsStart;
        while (pos < _data.Length)
        {
            var bits = _data[pos];
            var entryLength = (bits & 0x3) + 1;
            var sizeLength = ((bits >> 2) & 0x3) + 1;
            var timestampLength = ((bits >> 4) & 0x7) + 1;
            var start = pos + 1 + entryLength + sizeLength + timestampLength;
            if (start > _data.Length) yield break;

            var entry = (uint)ReadInteger(pos + 1, entryLength);
            var size = (long)ReadInteger(pos + 1 + entryLength, sizeLength);
            var timestamp = (long)ReadInteger(pos + 1 + entryLength + sizeLength, timestampLength);
            if (start + size > _data.Length) yield break;

            yield return new WpilogRecord(entry, timestamp, _data.AsMemory(start, (int)size));
            pos = start + (int)size;
        }
    }

    private ulong ReadInteger(int pos, int length)
    {
        ulong value = 0;
        for (var i = 0; i < length; i++) value |= (ulong)_data[pos + i] << (8 * i);
        return value;
    }
}

/// <param name="Entry">Id of the entry, 0 for a control record.</param>
/// <param name="Timestamp">Microseconds.</param>
internal readonly record struct WpilogRecord(uint Entry, long Timestamp, ReadOnlyMemory<byte> Data)
{
    private const byte StartType = 0;
    private const byte FinishType = 1;
    private const byte SetMetadataType = 2;

    private bool IsControl(byte type, int minLength)
    {
        return Entry == 0 && Data.Length >= minLength && Data.Span[0] == type;
    }

    public bool IsStart => IsControl(StartType, 17);
    public bool IsFinish => IsControl(FinishType, 5);
    public bool IsSetMetadata => IsControl(SetMetadataType, 9);

    /// <summary>The entry a control record is about.</summary>
    public uint Target => BinaryPrimitives.ReadUInt32LittleEndian(Data.Span[1..]);

    /// <summary>Name and type of the entry declared by a start record, or null if it is corrupted.</summary>
    public (string Name, string Type)? ReadStart()
    {
        var pos = 5;
        return ReadString(Data.Span, ref pos) is { } name && ReadString(Data.Span, ref pos) is { } type
            ? (name, type)
            : null;
    }

    private static string? ReadString(ReadOnlySpan<byte> data, ref int pos)
    {
        if (pos + 4 > data.Length) return null;
        var length = BinaryPrimitives.ReadUInt32LittleEndian(data[pos..]);
        pos += 4;
        if (length > data.Length - pos) return null;
        var value = Encoding.UTF8.GetString(data.Slice(pos, (int)length));
        pos += (int)length;
        return value;
    }

    /// <summary>The data of a start record.</summary>
    public static byte[] StartData(uint entry, string name, string type)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(StartType);
        writer.Write(entry);
        foreach (var text in (string[])[name, type, ""]) // metadata is empty
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            writer.Write((uint)bytes.Length);
            writer.Write(bytes);
        }

        return stream.ToArray();
    }

    public static byte[] FinishData(uint entry)
    {
        var data = new byte[5];
        data[0] = FinishType;
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(1), entry);
        return data;
    }

    /// <summary>The data of a control record, about another entry.</summary>
    public byte[] WithTarget(uint entry)
    {
        var data = Data.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(1), entry);
        return data;
    }

    public void WriteTo(Stream stream)
    {
        var entryLength = IntegerLength(Entry);
        var sizeLength = IntegerLength((ulong)Data.Length);
        var timestampLength = IntegerLength((ulong)Timestamp);

        stream.WriteByte((byte)((entryLength - 1) | ((sizeLength - 1) << 2) | ((timestampLength - 1) << 4)));
        WriteInteger(stream, Entry, entryLength);
        WriteInteger(stream, (ulong)Data.Length, sizeLength);
        WriteInteger(stream, (ulong)Timestamp, timestampLength);
        stream.Write(Data.Span);
    }

    private static int IntegerLength(ulong value)
    {
        var length = 1;
        while ((value >>= 8) != 0) length++;
        return length;
    }

    private static void WriteInteger(Stream stream, ulong value, int length)
    {
        for (var i = 0; i < length; i++) stream.WriteByte((byte)(value >> (8 * i)));
    }
}
