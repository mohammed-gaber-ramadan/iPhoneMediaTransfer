using System.Globalization;
using System.Text;

namespace MediaTransfer.Core;

/// <summary>
/// A local selection list exported by an Apple Shortcut. It does not claim that
/// the Windows Portable Devices interface exposed an iPhone Photos album.
/// </summary>
public sealed class AlbumManifest
{
    private const string Header = "IMT-ALBUM-MANIFEST-V1";
    private static readonly TimeSpan ImportedNameTimestampTolerance = TimeSpan.FromSeconds(30);
    private readonly Dictionary<string, ManifestRecord> entries;
    private readonly int recordCount;

    private AlbumManifest(string albumName, Dictionary<string, ManifestRecord> entries, int recordCount)
    {
        AlbumName = albumName;
        ExportFolderName = DestinationPaths.Segment(albumName);
        this.entries = entries;
        this.recordCount = recordCount;
    }

    public string AlbumName { get; }
    public string ExportFolderName { get; }
    public int RecordCount => recordCount;
    public int UniqueRecordCount => entries.Count;
    public int DuplicateRecordCount => recordCount - entries.Count;

    public string EnsureExportFolder(string destination)
    {
        if (!Path.IsPathFullyQualified(destination)) throw new IOException("AbsoluteDestinationRequired");
        var root = Path.GetFullPath(destination);
        var folder = Path.GetFullPath(Path.Combine(root, ExportFolderName));
        DestinationPaths.EnsureUnderRoot(root, folder);
        DestinationPaths.RejectReparseAncestors(folder);
        Directory.CreateDirectory(folder);
        return folder;
    }

    public static AlbumManifest Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new IOException("ManifestPathMissing");
        return Parse(File.ReadAllText(path, Encoding.UTF8));
    }

    public static AlbumManifest Parse(string text)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        if (lines.Length < 3 || !string.Equals(lines[0].TrimStart('\uFEFF'), Header, StringComparison.Ordinal))
            throw new IOException("ManifestHeaderInvalid");
        if (!lines[1].StartsWith("Album|", StringComparison.Ordinal)) throw new IOException("ManifestAlbumMissing");
        var albumName = lines[1]["Album|".Length..].Trim();
        if (string.IsNullOrWhiteSpace(albumName)) throw new IOException("ManifestAlbumMissing");

        var records = new Dictionary<string, ManifestRecord>(StringComparer.OrdinalIgnoreCase);
        var recordCount = 0;
        for (var lineNumber = 2; lineNumber < lines.Length; lineNumber++)
        {
            var line = lines[lineNumber].Trim();
            if (line.Length == 0) continue;
            var separator = line.LastIndexOf('|');
            if (separator <= 0 || separator == line.Length - 1) throw new IOException($"ManifestRecordInvalid:{lineNumber + 1}");
            var baseName = line[..separator].Trim();
            var dateText = line[(separator + 1)..].Trim();
            if (baseName.Length == 0 || !DateTime.TryParse(dateText, CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var taken))
                throw new IOException($"ManifestRecordInvalid:{lineNumber + 1}");
            var key = Key(baseName, taken);
            recordCount++;
            records.TryAdd(key, new ManifestRecord(baseName, taken));
        }
        if (records.Count == 0) throw new IOException("ManifestHasNoRecords");
        return new AlbumManifest(albumName, records, recordCount);
    }

    public bool Matches(MediaAsset asset) => asset.Kind is "Photo" or "Video" && asset.SourceDate is { } taken &&
        entries.ContainsKey(Key(Path.GetFileNameWithoutExtension(asset.FileName), taken));

    /// <summary>
    /// Prefer the exact Shortcut name/date pair. Imported items can have a Photos
    /// date that differs from the WPD-created date, so a single scanned photo or
    /// video with the same base name is included as a safe fallback. Duplicate
    /// base names never use the fallback.
    /// </summary>
    public AlbumManifestMatch ResolveMatches(IEnumerable<MediaAsset> scannedAssets, bool includeDuplicateMediaCopies = true)
    {
        var candidates = DuplicateSelection.Apply(
            scannedAssets.Where(a => a.Kind is "Photo" or "Video"), includeDuplicateMediaCopies).ToList();
        var exactByKey = candidates.Where(a => a.SourceDate.HasValue).ToLookup(
            a => Key(Path.GetFileNameWithoutExtension(a.FileName), a.SourceDate!.Value), StringComparer.OrdinalIgnoreCase);
        var byBaseName = candidates.ToLookup(a => Path.GetFileNameWithoutExtension(a.FileName).Trim(), StringComparer.OrdinalIgnoreCase);
        var matched = new HashSet<MediaAsset>();
        var diagnostics = new Dictionary<ManifestRecord, AlbumRecordDiagnostic>();
        var exactCount = 0;
        var fallbackCount = 0;
        var timestampFallbackCount = 0;

        void Explain(ManifestRecord record, AlbumRecordStatus status, string reason, int candidateCount)
        {
            diagnostics[record] = new(record.BaseName, record.Taken, status, reason, candidateCount);
        }

        foreach (var (key, record) in entries)
        {
            var exact = exactByKey[key];
            var count = exact.Count();
            if (count == 0) continue;
            matched.UnionWith(exact);
            exactCount += count;
            Explain(record, AlbumRecordStatus.Matched, "The base name and capture time match.", count);
        }

        foreach (var group in entries.Values.Where(record => !diagnostics.ContainsKey(record))
            .GroupBy(record => record.BaseName, StringComparer.OrdinalIgnoreCase))
        {
            var sameName = byBaseName[group.Key].ToList();
            foreach (var record in group)
            {
                if (sameName.Count == 0)
                    Explain(record, AlbumRecordStatus.Missing, "The USB scan contains no photo or video with this base name.", 0);
                else if (sameName.Count > 1)
                    Explain(record, AlbumRecordStatus.Ambiguous, "Several scanned files share this name and none matches the capture time.", sameName.Count);
                else if (matched.Contains(sameName[0]))
                    Explain(record, AlbumRecordStatus.Missing, "The only file with this name already matches another record's capture time.", 0);
                else if (group.Count() > 1)
                    Explain(record, AlbumRecordStatus.Ambiguous, "Several manifest records could refer to the same scanned file.", 1);
                else
                {
                    matched.Add(sameName[0]);
                    fallbackCount++;
                    Explain(record, AlbumRecordStatus.Matched, "One scanned file has this base name. The capture time differs or is unavailable.", 1);
                }
            }
        }

        // Snapshot both sides before assigning UUID records. A single candidate
        // shared by two records is ambiguous regardless of their manifest order.
        var imported = entries.Values.Where(record => Guid.TryParse(record.BaseName, out _) &&
            diagnostics[record].Status != AlbumRecordStatus.Matched).ToList();
        if (imported.Count > 0)
        {
            var remaining = candidates.Where(a => !matched.Contains(a)).Select(a => (Asset: a, Date: a.SourceDate))
                .Where(item => item.Date.HasValue).OrderBy(item => item.Date).ToList();
            var candidateTicks = remaining.Select(item => item.Date!.Value.Ticks).ToArray();
            var recordTicks = imported.Select(record => record.Taken.Ticks).Order().ToArray();
            foreach (var record in imported)
            {
                var (start, count) = Nearby(candidateTicks, record.Taken.Ticks);
                if (count == 0)
                {
                    if (diagnostics[record].Status == AlbumRecordStatus.Missing)
                        Explain(record, AlbumRecordStatus.Missing, "No available file matches this imported name or falls within 30 seconds of its capture time.", 0);
                }
                else if (count > 1)
                    Explain(record, AlbumRecordStatus.Ambiguous, "Several available files fall within 30 seconds of this imported item's capture time.", count);
                else if (Nearby(recordTicks, candidateTicks[start]).Count > 1)
                    Explain(record, AlbumRecordStatus.Ambiguous, "The nearby file also falls within 30 seconds of another imported record.", 1);
                else
                {
                    matched.Add(remaining[start].Asset);
                    timestampFallbackCount++;
                    Explain(record, AlbumRecordStatus.Matched, "One available file falls within 30 seconds of this imported item's capture time.", 1);
                }
            }
        }

        var records = entries.Values.Select(record => diagnostics[record]).ToArray();
        return new AlbumManifestMatch(matched, records.Count(r => r.Status == AlbumRecordStatus.Matched),
            exactCount, fallbackCount, timestampFallbackCount, includeDuplicateMediaCopies ? 0 : DuplicateRecordCount)
            { Records = records };
    }

    private static (int Start, int Count) Nearby(long[] sortedTicks, long center)
    {
        var tolerance = ImportedNameTimestampTolerance.Ticks;
        var start = LowerBound(sortedTicks, center - tolerance);
        return (start, LowerBound(sortedTicks, center + tolerance + 1) - start);
    }

    private static int LowerBound(long[] values, long value)
    {
        int low = 0, high = values.Length;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (values[middle] < value) low = middle + 1;
            else high = middle;
        }
        return low;
    }

    private static string Key(string baseName, DateTime taken) =>
        baseName.Trim() + "\u001f" + taken.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);

    private sealed record ManifestRecord(string BaseName, DateTime Taken);
}

public sealed record AlbumManifestMatch(IReadOnlySet<MediaAsset> Assets, int MatchedUniqueRecords,
    int ExactDateMatches, int UniqueNameFallbackMatches, int ImportedNameTimestampFallbackMatches,
    int SkippedRepeatedRecords)
{
    public IReadOnlyList<AlbumRecordDiagnostic> Records { get; init; } = [];
}

public enum AlbumRecordStatus { Matched, Missing, Ambiguous }

public sealed record AlbumRecordDiagnostic(string BaseName, DateTime DateTaken, AlbumRecordStatus Status,
    string Reason, int CandidateCount);
