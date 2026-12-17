using System.Buffers.Binary;
using System.Text;

namespace TechLogManager.Core.Tests;

public sealed class WpilogEditorTests : IDisposable
{
    private const string ControlWord2027 =
        "uint64 opModeHash:56;enum{unknown=0,autonomous=1,teleoperated=2,utility=3} uint64 robotMode:2;bool enabled:1;" +
        "bool eStop:1;bool fmsAttached:1;bool dsAttached:1;";

    private readonly string _directory = Directory.CreateTempSubdirectory("tlm-tests").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        Directory.Delete(_directory, true);
    }

    /// <summary>The enabled signals of each year / logging library: entry name, type, and data when (not) enabled.</summary>
    public static TheoryData<string> Signals => ["2027", "2027-DS", "2027-AKit", "2026-DS", "2026-FMS", "2026-RSL", "DriverStation"];

    private static byte[] Enabled(string signal, bool enabled)
    {
        return signal switch
        {
            "2027" or "2027-DS" => [0, 0, 0, 0, 0, 0, 0, (byte)(enabled ? 0x35 : 0x31)],
            "2026-FMS" => [(byte)(enabled ? 0x31 : 0x30), 0, 0, 0, 0, 0, 0, 0],
            "2026-RSL" => [(byte)(enabled ? 0 : 1)],
            // Match time, a joystick, op mode, control word (from a real log), game data
            "DriverStation" => [0x10, 0x87, 0x01, 0x1A, 2, 0x28, 0x01, 0x21, 0, 0, 0, 0, 0, 0, 0, 2, 0x28, (byte)(enabled ? 0xA5 : 0xA4), 0x80, 0x02, 0x32, 1, 0x41],
            _ => [(byte)(enabled ? 1 : 0)]
        };
    }

    /// <summary>
    /// A match: disabled, 15 s of auto from 100 s, 10 s of pause, teleop from 125 s to 260 s, then disabled until 400 s.
    /// </summary>
    private string WriteMatch(string signal, string fileName = "WPILIB_20261031_181312_ONHAM1_Q27.wpilog",
        bool neverEnabled = false, double endsAt = 400)
    {
        var (name, type) = signal switch
        {
            "2027" => ("NT:/DriverStation/ControlWord", "struct:ControlWord"),
            "2027-DS" => ("DS:controlWord", "struct:ControlWord"),
            "2027-AKit" => ("/DriverStation/Enabled", "boolean"),
            "2026-DS" => ("DS:enabled", "boolean"),
            "DriverStation" => ("DS:/Dscomm/Control/Robot/ControlData", "proto:mrc.proto.ProtobufControlData"),
            "2026-FMS" => ("NT:/FMSInfo/FMSControlData", "int64"),
            _ => ("/Robot/SystemStats/RSLState", "boolean")
        };

        var path = Path.Combine(_directory, fileName);
        using var stream = File.Create(path);
        stream.Write("WPILOG"u8);
        stream.Write([0, 1, 2, 0, 0, 0]);
        stream.Write("{}"u8); // extra header

        void Write(uint entry, double time, byte[] data)
        {
            if (time <= endsAt) new WpilogRecord(entry, (long)(time * 1e6), data).WriteTo(stream);
        }

        Write(0, 2, WpilogRecord.StartData(1, "NT:/.schema/struct:ControlWord", "structschema"));
        Write(1, 2, Encoding.UTF8.GetBytes(ControlWord2027));
        Write(0, 2, WpilogRecord.StartData(2, name, type));
        Write(2, 2, Enabled(signal, false));
        Write(0, 2, WpilogRecord.StartData(3, "time", "double"));
        Write(0, 2, WpilogRecord.StartData(4, "constant", "string"));
        Write(4, 2, "hello"u8.ToArray());

        for (var time = 3; time <= 400; time++)
        {
            var enabled = !neverEnabled && time is >= 100 and < 115 or >= 125 and < 260;
            Write(3, time, BitConverter.GetBytes((double)time));
            if (signal == "2026-RSL")
            {
                // The light blinks when the robot is enabled
                Write(2, time, Enabled(signal, enabled));
                if (enabled) Write(2, time + 0.5, Enabled(signal, false));
            }
            else if (time is 100 or 115 or 125 or 260)
            {
                Write(2, time, Enabled(signal, enabled));
            }
        }

        return path;
    }

    private static List<(string Name, double Time, byte[] Data)> Read(string path)
    {
        var names = new Dictionary<uint, string>();
        var values = new List<(string, double, byte[])>();
        foreach (var record in new WpilogFile(File.ReadAllBytes(path)).Records())
            if (record.IsStart)
            {
                Assert.DoesNotContain(record.Target, names.Keys);
                names[record.Target] = record.ReadStart()!.Value.Name;
            }
            else if (record.IsFinish) Assert.True(names.Remove(record.Target));
            else if (record.Entry != 0) values.Add((names[record.Entry], record.Timestamp / 1e6, record.Data.ToArray()));

        return values;
    }

    private static List<(double Time, double Value)> Times(string path)
    {
        return Read(path).Where(v => v.Name == "time")
            .Select(v => (v.Time, BinaryPrimitives.ReadDoubleLittleEndian(v.Data))).ToList();
    }

    [Theory]
    [MemberData(nameof(Signals))]
    public async Task Crop_KeepsTheMatch(string signal)
    {
        var path = WriteMatch(signal);
        var original = File.ReadAllBytes(path);

        var cropped = await WpilogEditor.CropAsync(path, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(3), Ct);

        Assert.Equal(Path.Combine(_directory, "WPILIB_20261031_181312_ONHAM1_Q27-cropped.wpilog"), cropped);
        Assert.Equal(original, File.ReadAllBytes(path));
        var times = Times(cropped);
        Assert.Equal((0, 94), times[0]); // last value before the crop
        Assert.Equal((0, 95), times[1]);
        // The light is already on half a second before the robot is disabled
        Assert.Equal(signal == "2026-RSL" ? (167, 262) : (168, 263), times[^1]);
        Assert.Contains(Read(cropped), v => v is { Name: "constant", Time: 0 }); // only written before the crop
    }

    [Theory]
    [MemberData(nameof(Signals))]
    public async Task Crop_LogThatEndsDuringTheMatch_KeepsTheEnd(string signal)
    {
        var path = WriteMatch(signal, endsAt: 200);
        var cropped = await WpilogEditor.CropAsync(path, TimeSpan.Zero, TimeSpan.Zero, Ct);
        Assert.Equal((100, 200), Times(cropped)[^1]);
    }

    [Theory]
    [MemberData(nameof(Signals))]
    public async Task Crop_NeverEnabled_WritesNothing(string signal)
    {
        var path = WriteMatch(signal, neverEnabled: true);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            WpilogEditor.CropAsync(path, TimeSpan.Zero, TimeSpan.Zero, Ct));
        Assert.Single(Directory.GetFiles(_directory));
    }

    [Fact]
    public async Task Crop_LightThatIsNeverOn_IsNotEnabled()
    {
        // From a real 2026 log: the light is off from the start, and DS:enabled says that the robot was never enabled
        var path = Path.Combine(_directory, "FRC_20260511_120000.wpilog");
        await using (var stream = File.Create(path))
        {
            stream.Write("WPILOG"u8);
            stream.Write([0, 1, 0, 0, 0, 0]);
            new WpilogRecord(0, 500_000, WpilogRecord.StartData(1, "DS:enabled", "boolean")).WriteTo(stream);
            new WpilogRecord(1, 600_000, new byte[] { 0 }).WriteTo(stream);
            new WpilogRecord(0, 600_000, WpilogRecord.StartData(2, "/Robot/SystemStats/RSLState", "boolean")).WriteTo(stream);
            new WpilogRecord(2, 600_000, new byte[] { 0 }).WriteTo(stream);
            new WpilogRecord(1, 80_000_000, new byte[] { 0 }).WriteTo(stream);
        }

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            WpilogEditor.CropAsync(path, TimeSpan.Zero, TimeSpan.Zero, Ct));
    }

    [Fact]
    public async Task Crop_DriverStationLog_KeepsTheValuesOlderThanTheLog()
    {
        // The Driver Station writes the current values at the start of a log, with the time they were set at
        var path = Path.Combine(_directory, "FIRST_DS_20261216_183906.wpilog");
        await using (var stream = File.Create(path))
        {
            stream.Write("WPILOG"u8);
            stream.Write([0, 1, 0, 0, 0, 0]);
            new WpilogRecord(0, 50_000_000, WpilogRecord.StartData(1, "constant", "string")).WriteTo(stream);
            new WpilogRecord(1, 3_000_000, "hello"u8.ToArray()).WriteTo(stream);
            new WpilogRecord(0, 50_000_000, WpilogRecord.StartData(2, "DS:/Dscomm/Control/Robot/ControlData",
                "proto:mrc.proto.ProtobufControlData")).WriteTo(stream);
            new WpilogRecord(2, 51_000_000, Enabled("DriverStation", true)).WriteTo(stream);
        }

        var cropped = Read(await WpilogEditor.CropAsync(path, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5), Ct));

        Assert.Equal([("constant", 0), ("DS:/Dscomm/Control/Robot/ControlData", 1)], cropped.Select(v => (v.Name, v.Time)));
    }

    [Theory]
    [InlineData(new byte[0], false)] // a field that is 0 is not written
    [InlineData(new byte[] { 0x28, 0xA5, 0x80, 0x02 }, true)]
    [InlineData(new byte[] { 0x28, 0xA4, 0x80, 0x02 }, false)]
    [InlineData(new byte[] { 0x2D, 1, 0, 0, 0 }, false)] // another type of field
    [InlineData(new byte[] { 0x28, 0xA5, 0x80 }, null)]
    [InlineData(new byte[] { 0x1A, 0x7F, 0x28, 0x01 }, null)]
    [InlineData(new byte[] { 0x1A, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x01 }, null)]
    public void ReadControlData(byte[] data, bool? expected)
    {
        Assert.Equal(expected, EnabledPeriod.ReadControlData(data));
    }

    [Fact]
    public async Task Crop_TruncatedFile()
    {
        var path = WriteMatch("2027");
        File.WriteAllBytes(path, File.ReadAllBytes(path)[..^3]);
        Assert.Equal((168, 263), Times(await WpilogEditor.CropAsync(path, TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(3), Ct))[^1]);
    }

    [Fact]
    public async Task Crop_NotALog_Throws()
    {
        var path = Path.Combine(_directory, "a.wpilog");
        File.WriteAllText(path, "this is not a log");
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            WpilogEditor.CropAsync(path, TimeSpan.Zero, TimeSpan.Zero, Ct));
    }

    [Fact]
    public async Task Merge_PutsLogsOfBothYearsOneAfterTheOther()
    {
        string[] inputs = [WriteMatch("2026-RSL", "a.wpilog"), WriteMatch("2027", "b.wpilog")];
        var output = Path.Combine(_directory, "merged.wpilog");

        Assert.Empty(await WpilogEditor.MergeAsync(inputs, output, true, _ => { }, Ct));

        var values = Read(output);
        var names = values.Where(v => v.Name == "logname").ToList();
        Assert.Equal(["a.wpilog", "b.wpilog"], names.Select(v => Encoding.UTF8.GetString(v.Data)));
        Assert.Equal([0, 169.500001], names.Select(v => v.Time)); // 5 + 159.5 (RSL) + 5 s
        Assert.Equal(values.Select(v => v.Time).Order(), values.Select(v => v.Time));
        var times = Times(output);
        Assert.Equal(2, times.Count(t => t.Value == 200));
        Assert.Equal((339.500002, 265), times[^1]);
    }

    [Fact]
    public async Task Merge_WithoutCrop_KeepsEverything()
    {
        string[] inputs = [WriteMatch("2027", "a.wpilog"), WriteMatch("2027", "b.wpilog")];
        var output = Path.Combine(_directory, "merged.wpilog");
        await WpilogEditor.MergeAsync(inputs, output, false, _ => { }, Ct);
        Assert.Equal(2 * 398, Times(output).Count);
    }

    [Fact]
    public async Task Merge_LogThatCannotBeCropped_IsKeptWholeWithAWarning()
    {
        string[] inputs = [WriteMatch("2027", "a.wpilog"), WriteMatch("2027", "b.wpilog", true)];
        var output = Path.Combine(_directory, "merged.wpilog");
        Assert.Contains("b.wpilog", Assert.Single(await WpilogEditor.MergeAsync(inputs, output, true, _ => { }, Ct)));
        Assert.Equal(400, Times(output)[^1].Value);
    }

    [Fact]
    public async Task Merge_OutputIsAlsoAnInput_Throws()
    {
        var path = WriteMatch("2027");
        var original = File.ReadAllBytes(path);
        await Assert.ThrowsAsync<ArgumentException>(() => WpilogEditor.MergeAsync([path], path, true, _ => { }, Ct));
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData(ControlWord2027, 58)]
    [InlineData("bool enabled;bool autonomous", 0)]
    [InlineData("int32 a;bool enabled", 32)]
    [InlineData("uint32 a:4;bool enabled:1", 4)]
    [InlineData("uint8 a:4;uint16 b:4;bool enabled:1", 12)] // a different size starts a new unit
    [InlineData("uint8 a:8;bool enabled:1", 8)]
    [InlineData("Pose2d pose;bool enabled", null)]
    [InlineData("bool autonomous", null)]
    public void FindBit(string schema, int? expected)
    {
        Assert.Equal(expected, EnabledPeriod.FindBit(schema, "enabled"));
    }

    [Fact]
    public void Find_PatternsAndMatchTypes()
    {
        foreach (var name in (string[])
                 [
                     "WPILIB_20261031_181312_ONHAM1_Q27.wpilog", "FRC_20260306_193303_BCVI_Q15.wpilog",
                     "FRC_20260306_193303_BCVI_Q15-cropped.wpilog", "FRC_20260305_203712_BCVI_P2.wpilog",
                     "FRC_20260307_220739_BCVI_E3.wpilog", "vancouver-quals.wpilog"
                 ])
            File.WriteAllText(Path.Combine(_directory, name), "");

        string[] Find(params string[] patterns)
        {
            return LocalLogs.Find(patterns, _directory).Select(f => Path.GetFileNameWithoutExtension(f)).ToArray();
        }

        string[] quals = ["FRC_20260306_193303_BCVI_Q15", "WPILIB_20261031_181312_ONHAM1_Q27"];
        Assert.Equal(quals, Find("quals"));
        Assert.Equal(quals, Find("Q", "q")); // no duplicates
        Assert.Equal(["FRC_20260305_203712_BCVI_P2", "FRC_20260307_220739_BCVI_E3"], Find("!quals"));
        Assert.Equal(["WPILIB_20261031_181312_ONHAM1_Q27"], Find("WPILIB_*.wpilog"));
        Assert.Equal(["vancouver-quals"], Find("vancouver-quals.wpilog"));
        Assert.Throws<FileNotFoundException>(() => Find("nope.wpilog"));
    }
}
