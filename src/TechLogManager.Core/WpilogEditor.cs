using System.Text;

namespace TechLogManager;

/// <summary>
/// Crops and merges .wpilog files on this computer. This replaces https://github.com/team3990/logUtils. The input files
/// are never modified.
/// </summary>
public static class WpilogEditor
{
    /// <summary>Added to the name of a cropped log.</summary>
    public const string CroppedSuffix = "-cropped";

    /// <summary>How much is kept before the robot is enabled and after it is disabled.</summary>
    public static readonly TimeSpan DefaultPadding = TimeSpan.FromSeconds(5);

    public static string GetCroppedPath(string path)
    {
        return Path.Combine(Path.GetDirectoryName(path) ?? "",
            $"{Path.GetFileNameWithoutExtension(path)}{CroppedSuffix}{Path.GetExtension(path)}");
    }

    /// <summary>
    /// Keeps only the match (from the first time the robot is enabled until it stays disabled), in
    /// "{name}-cropped.wpilog" next to the log. The cropped log starts at 0. Returns its path.
    /// </summary>
    /// <exception cref="InvalidDataException">Not a valid log, or the robot was not enabled.</exception>
    public static async Task<string> CropAsync(string path, TimeSpan startPadding, TimeSpan endPadding,
        CancellationToken ct = default)
    {
        var log = await WpilogFile.ReadAsync(path, ct);
        var period = EnabledPeriod.Find(log) ?? throw new InvalidDataException(NotEnabledMessage(path));

        var output = GetCroppedPath(path);
        await WriteAsync(output, stream =>
        {
            stream.Write(log.Header);
            foreach (var record in Crop(log, period, startPadding, endPadding))
            {
                ct.ThrowIfCancellationRequested();
                record.WriteTo(stream);
            }
        }, ct);
        return output;
    }

    /// <summary>
    /// Puts logs one after the other in a single log, in the given order. The "logname" entry has the name of the
    /// current log.
    /// </summary>
    /// <param name="crop">
    /// Keep only the matches, with the default padding. A log where the robot was not enabled is kept whole.
    /// </param>
    /// <returns>Warnings about logs that could not be cropped.</returns>
    /// <exception cref="InvalidDataException">An input is not a valid log.</exception>
    public static async Task<List<string>> MergeAsync(IReadOnlyList<string> inputs, string output, bool crop,
        Action<string> log, CancellationToken ct = default)
    {
        if (inputs.Count == 0) throw new ArgumentException("No log to merge");
        if (inputs.Any(i => IsSameFile(i, output)))
            throw new ArgumentException($"The output {output} is also one of the logs to merge");

        var warnings = new List<string>();
        await WriteAsync(output, stream =>
        {
            stream.Write("WPILOG"u8);
            stream.Write([0x00, 0x01, 0, 0, 0, 0]); // version 1.0, no extra header
            var merger = new Merger(stream);
            foreach (var input in inputs)
            {
                ct.ThrowIfCancellationRequested();
                log($"Adding {input}...");
                var file = WpilogFile.ReadAsync(input, ct).GetAwaiter().GetResult();
                var period = crop ? EnabledPeriod.Find(file) : null;
                if (crop && period == null)
                {
                    var warning = $"{NotEnabledMessage(input)}, it was not cropped";
                    log(warning);
                    warnings.Add(warning);
                }

                merger.Add(Path.GetFileName(input),
                    period == null ? file.Records() : Crop(file, period, DefaultPadding, DefaultPadding), ct);
            }
        }, ct);
        return warnings;
    }

    private static string NotEnabledMessage(string path)
    {
        return $"The robot was never enabled in {Path.GetFileName(path)}, or the log does not say it";
    }

    private static bool IsSameFile(string a, string b)
    {
        return Path.GetFullPath(a).Equals(Path.GetFullPath(b),
            OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
    }

    private static Task WriteAsync(string path, Action<Stream> write, CancellationToken ct)
    {
        return LocalFile.WriteAsync(path, file => Task.Run(() =>
        {
            using var stream = new BufferedStream(file, 1 << 16);
            write(stream);
        }, ct));
    }

    /// <summary>
    /// The records of the match, with timestamps that start at 0. The entries started before have their last value at 0.
    /// </summary>
    private static IEnumerable<WpilogRecord> Crop(WpilogFile log, EnabledPeriod period, TimeSpan startPadding,
        TimeSpan endPadding)
    {
        var start = Math.Max(period.Start - ToMicroseconds(startPadding), log.Records().First().Timestamp);
        var end = period.End + ToMicroseconds(endPadding);

        // What was recorded before the start
        var before = new Dictionary<uint, (WpilogRecord Start, WpilogRecord? Metadata, WpilogRecord? Data)>();
        foreach (var record in log.Records())
        {
            if (record.Timestamp >= start) continue;
            if (record.IsStart)
                before[record.Target] = (record, null, null);
            else if (record.IsFinish)
                before.Remove(record.Target);
            else if (record.IsSetMetadata && before.TryGetValue(record.Target, out var entry))
                before[record.Target] = entry with { Metadata = record };
            else if (record.Entry != 0 && before.TryGetValue(record.Entry, out entry))
                before[record.Entry] = entry with { Data = record };
        }

        foreach (var (first, metadata, data) in before.Values)
        {
            yield return first with { Timestamp = 0 };
            if (metadata != null) yield return metadata.Value with { Timestamp = 0 };
            if (data != null) yield return data.Value with { Timestamp = 0 };
        }

        // The records are not exactly in order (values from NetworkTables are a bit late): do not stop at the first one
        // after the end
        var active = before.Keys.ToHashSet();
        foreach (var record in log.Records())
        {
            if (record.Timestamp > end) continue;
            if (record.Timestamp < start)
            {
                // A Driver Station log begins with values that are older than their start records: keep them when the
                // cropped log begins at the same time
                if (record.Entry != 0 && !before.ContainsKey(record.Entry) && active.Contains(record.Entry))
                    yield return record with { Timestamp = 0 };
                continue;
            }

            if (record.IsStart) active.Add(record.Target);
            else if (record.IsFinish ? !active.Remove(record.Target) : record.Entry != 0 && !active.Contains(record.Entry))
                continue; // its start record is not in the cropped log

            yield return record with { Timestamp = record.Timestamp - start };
        }

        if (end == null) yield break;
        foreach (var entry in active.Order())
            yield return new WpilogRecord(0, end.Value - start, WpilogRecord.FinishData(entry));
    }

    private static long ToMicroseconds(TimeSpan time)
    {
        return (long)time.TotalMicroseconds;
    }

    /// <summary>Writes logs one after the other, with different entry ids.</summary>
    private sealed class Merger(Stream stream)
    {
        private const uint NameEntry = 1;
        private bool _isFirst = true;
        private long _last;
        private uint _nextEntry = NameEntry + 1;

        public void Add(string name, IEnumerable<WpilogRecord> records, CancellationToken ct)
        {
            // One microsecond for the name, then the log
            var offset = _isFirst ? 0 : _last + 2;
            var entries = new Dictionary<uint, uint>();
            var hasRecords = false;

            foreach (var record in records)
            {
                ct.ThrowIfCancellationRequested();
                if (!hasRecords)
                {
                    hasRecords = true;
                    WriteName(name, _isFirst ? Math.Max(0, record.Timestamp - 1) : _last + 1);
                }

                var timestamp = record.Timestamp + offset;
                uint entry;
                if (record.IsStart)
                {
                    entry = entries[record.Target] = _nextEntry++;
                    (record with { Timestamp = timestamp, Data = record.WithTarget(entry) }).WriteTo(stream);
                }
                else if (record.IsFinish || record.IsSetMetadata)
                {
                    if (!entries.TryGetValue(record.Target, out entry)) continue;
                    if (record.IsFinish) entries.Remove(record.Target);
                    (record with { Timestamp = timestamp, Data = record.WithTarget(entry) }).WriteTo(stream);
                }
                else
                {
                    if (!entries.TryGetValue(record.Entry, out entry)) continue;
                    (record with { Timestamp = timestamp, Entry = entry }).WriteTo(stream);
                }

                _last = Math.Max(_last, timestamp);
            }

            foreach (var entry in entries.Values)
                new WpilogRecord(0, _last, WpilogRecord.FinishData(entry)).WriteTo(stream);
        }

        private void WriteName(string name, long timestamp)
        {
            if (_isFirst)
                new WpilogRecord(0, timestamp, WpilogRecord.StartData(NameEntry, "logname", "string")).WriteTo(stream);
            _isFirst = false;
            new WpilogRecord(NameEntry, timestamp, Encoding.UTF8.GetBytes(name)).WriteTo(stream);
        }
    }
}
