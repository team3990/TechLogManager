using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;

namespace TechLogManager;

/// <summary>When the robot was enabled for the match, in a .wpilog file.</summary>
/// <param name="Start">When it was enabled for the first time (microseconds).</param>
/// <param name="End">When it was disabled for at least <see cref="MaxPause"/>, or null if the log ends before.</param>
internal sealed partial record EnabledPeriod(long Start, long? End)
{
    /// <summary>The robot is also disabled between auto and teleop: a shorter pause is not the end of the match.</summary>
    private const long MaxPause = 20_000_000;

    private const string ControlWordType = "struct:ControlWord";
    private const string ControlDataType = "proto:mrc.proto.ProtobufControlData";

    // (enum {...}) type name(:bits)
    [GeneratedRegex(@"^(?:(?:enum\s*)?\{[^}]*\}\s*)?(?<type>\w+)\s+(?<name>\w+)\s*(?::\s*(?<bits>\d+))?$")]
    private static partial Regex StructFieldRegex();

    /// <summary>
    /// Finds when the robot was enabled, or returns null if it never was (or if the log does not say it). Depending on
    /// the year and the logging library, this is recorded in different entries.
    /// </summary>
    public static EnabledPeriod? Find(WpilogFile log)
    {
        var signals = FindSignals(log);
        long lastTimestamp = 0;
        foreach (var record in log.Records())
        {
            lastTimestamp = Math.Max(lastTimestamp, record.Timestamp);
            if (signals.TryGetValue(record.Entry, out var signal) && signal.Read(record.Data.Span) is { } enabled)
                signal.Update(record.Timestamp, enabled);
        }

        return signals.Values
            .OrderBy(s => s.Priority)
            .Select(s => s.GetPeriod(lastTimestamp))
            .FirstOrDefault(p => p != null);
    }

    private static Dictionary<uint, Signal> FindSignals(WpilogFile log)
    {
        var signals = new Dictionary<uint, Signal>();
        var controlWords = new List<uint>();
        var schemas = new HashSet<uint>();
        int? enabledBit = null;

        foreach (var record in log.Records())
        {
            if (schemas.Contains(record.Entry)) enabledBit ??= FindBit(Encoding.UTF8.GetString(record.Data.Span), "enabled");
            if (!record.IsStart || record.ReadStart() is not var (name, type)) continue;

            if (type == ControlWordType)
                controlWords.Add(record.Target); // WPILib 2027
            else if (name.EndsWith($".schema/{ControlWordType}", StringComparison.Ordinal))
                schemas.Add(record.Target);
            else if (type == "boolean" && (name.EndsWith("DS:enabled", StringComparison.Ordinal) ||
                                           name.EndsWith("/DriverStation/Enabled", StringComparison.Ordinal)))
                signals[record.Target] = new Signal(1, ReadBoolean); // WPILib before 2027, AdvantageKit
            else if (type == "int64" && name.EndsWith("/FMSInfo/FMSControlData", StringComparison.Ordinal))
                signals[record.Target] = new Signal(2, data => ReadBit(data, 0)); // NetworkTables before 2027
            else if (type == "boolean" && name.EndsWith("/SystemStats/RSLState", StringComparison.Ordinal))
                signals[record.Target] = new Signal(3, CreateRslReader()); // DogLog before 2027
            else if (type == ControlDataType)
                signals[record.Target] = new Signal(4, ReadControlData); // log of the 2027 Driver Station
        }

        if (enabledBit is { } bit)
            foreach (var entry in controlWords)
                signals[entry] = new Signal(0, data => ReadBit(data, bit));
        return signals;
    }

    /// <summary>
    /// The light is on when the robot is disabled, and blinks when it is enabled. Until it is on for the first time, it
    /// says nothing: it is always off in simulation, and maybe when the robot code starts.
    /// </summary>
    private static Reader CreateRslReader()
    {
        var wasOn = false;
        return data =>
        {
            if (ReadBoolean(data) is not { } on) return null;
            wasOn |= on;
            return wasOn ? !on : null;
        };
    }

    private static bool? ReadBoolean(ReadOnlySpan<byte> data)
    {
        return data.Length == 1 ? data[0] != 0 : null;
    }

    /// <summary>
    /// Reads bit 0 of the "ControlWord" field of a protobuf message, what the Driver Station sends to the robot:
    /// https://github.com/wpilibsuite/FirstDriverStation-Public/blob/main/docs/LoggingKeys.md
    /// </summary>
    internal static bool? ReadControlData(ReadOnlySpan<byte> data)
    {
        const ulong controlWordKey = 5 << 3; // field 5, varint
        var enabled = false; // a field that is 0 is not written
        while (data.Length > 0)
        {
            if (ReadVarint(ref data) is not { } key) return null;
            ulong? length = 0;
            switch (key & 7)
            {
                case 0: // varint
                    if (ReadVarint(ref data) is not { } value) return null;
                    if (key == controlWordKey) enabled = (value & 1) != 0;
                    break;
                case 1:
                    length = 8;
                    break;
                case 2: // string, bytes or message
                    length = ReadVarint(ref data);
                    break;
                case 5:
                    length = 4;
                    break;
                default:
                    return null;
            }

            if (length is not { } skipped || skipped > (ulong)data.Length) return null;
            data = data[(int)skipped..];
        }

        return enabled;
    }

    private static ulong? ReadVarint(ref ReadOnlySpan<byte> data)
    {
        ulong value = 0;
        for (var i = 0; i < data.Length && i < 10; i++)
        {
            value |= (ulong)(data[i] & 0x7F) << (7 * i);
            if ((data[i] & 0x80) != 0) continue;
            data = data[(i + 1)..];
            return value;
        }

        return null;
    }

    private static bool? ReadBit(ReadOnlySpan<byte> data, int bit)
    {
        return bit / 8 < data.Length ? (data[bit / 8] & (1 << (bit % 8))) != 0 : null;
    }

    /// <summary>
    /// Finds the position of a field in a WPILib struct (little endian, no padding), from its schema:
    /// https://github.com/wpilibsuite/allwpilib/blob/main/wpiutil/doc/struct.adoc. The layout of the control word is read
    /// from the log because it could change between WPILib versions.
    /// </summary>
    internal static int? FindBit(string schema, string field)
    {
        var position = 0; // start of the current bit-field storage unit, or of the next field
        var unitSize = 0; // 0 when the previous field is not a bit-field
        var unitUsed = 0;

        foreach (var declaration in schema.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var m = StructFieldRegex().Match(declaration);
            if (!m.Success || TypeSize(m.Groups["type"].Value) is not { } size) return null;

            if (m.Groups["bits"].Success && int.TryParse(m.Groups["bits"].Value, out var bits))
            {
                // A boolean goes in the current unit, whatever its type is
                if (m.Groups["type"].Value == "bool" && unitSize > 0) size = unitSize;
                if (size != unitSize || unitUsed + bits > unitSize)
                {
                    position += unitSize;
                    (unitSize, unitUsed) = (size, 0);
                }

                if (m.Groups["name"].Value == field) return position + unitUsed;
                unitUsed += bits;
            }
            else
            {
                position += unitSize;
                (unitSize, unitUsed) = (0, 0);
                if (m.Groups["name"].Value == field) return position;
                position += size;
            }
        }

        return null;
    }

    private static int? TypeSize(string type)
    {
        return type switch
        {
            "bool" or "char" or "int8" or "uint8" => 8,
            "int16" or "uint16" => 16,
            "int32" or "uint32" or "float" or "float32" => 32,
            "int64" or "uint64" or "double" or "float64" => 64,
            _ => null
        };
    }

    private delegate bool? Reader(ReadOnlySpan<byte> data);

    /// <param name="Priority">The lowest one is used when a log has several signals.</param>
    /// <param name="Read">Returns whether the robot is enabled, or null if the data is invalid.</param>
    private sealed record Signal(int Priority, Reader Read)
    {
        private long? _disabled;
        private long? _enabled;
        private bool _ended;

        public void Update(long timestamp, bool enabled)
        {
            if (_ended) return;
            if (!enabled)
            {
                if (_enabled != null) _disabled ??= timestamp;
            }
            else if (_disabled is { } disabled && timestamp - disabled >= MaxPause)
            {
                _ended = true;
            }
            else
            {
                _enabled ??= timestamp;
                _disabled = null;
            }
        }

        public EnabledPeriod? GetPeriod(long lastTimestamp)
        {
            if (_enabled is not { } start) return null;
            var ended = _ended || (_disabled is { } disabled && lastTimestamp - disabled >= MaxPause);
            return new EnabledPeriod(start, ended ? _disabled : null);
        }
    }
}
