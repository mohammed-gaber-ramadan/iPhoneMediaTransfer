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
        var exact = candidates.Where(Matches).ToList();
        var matched = new HashSet<MediaAsset>(exact);
        var matchedRecordKeys = exact.Where(a => a.SourceDate != null)
            .Select(a => Key(Path.GetFileNameWithoutExtension(a.FileName), a.SourceDate!.Value))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var byBaseName = candidates.GroupBy(a => Path.GetFileNameWithoutExtension(a.FileName).Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var fallbackCount = 0;
        var timestampFallbackCount = 0;

        foreach (var record in entries.Values)
        {
            if (!byBaseName.TryGetValue(record.BaseName, out var sameName) || sameName.Count != 1) continue;
            var candidate = sameName[0];
            if (Matches(candidate)) continue;
            if (matched.Add(candidate)) { fallbackCount++; matchedRecordKeys.Add(Key(record.BaseName, record.Taken)); }
        }

        // Photos gives some imported assets a UUID-style name while WPD exposes
        // a different generated filename. A unique, near-identical timestamp is
        // sufficient only for those UUID records; ordinary filenames never use
        // this fallback and ambiguous timestamps remain excluded.
        foreach (var record in entries.Values)
        {
            if (!Guid.TryParse(record.BaseName, out _)) continue;
            var nearby = candidates.Where(a => !matched.Contains(a) && a.SourceDate is { } date &&
                Math.Abs((date - record.Taken).TotalSeconds) <= ImportedNameTimestampTolerance.TotalSeconds).ToList();
            if (nearby.Count == 1 && matched.Add(nearby[0]))
            {
                timestampFallbackCount++;
                matchedRecordKeys.Add(Key(record.BaseName, record.Taken));
            }
        }

        return new AlbumManifestMatch(matched, matchedRecordKeys.Count, exact.Count, fallbackCount, timestampFallbackCount,
            includeDuplicateMediaCopies ? 0 : DuplicateRecordCount);
    }

    private static string Key(string baseName, DateTime taken) =>
        baseName.Trim() + "\u001f" + taken.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);

    private sealed record ManifestRecord(string BaseName, DateTime Taken);
}

public sealed record AlbumManifestMatch(IReadOnlySet<MediaAsset> Assets, int MatchedUniqueRecords,
    int ExactDateMatches, int UniqueNameFallbackMatches, int ImportedNameTimestampFallbackMatches,
    int SkippedRepeatedRecords);
