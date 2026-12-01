using System.Globalization;
using System.Text.RegularExpressions;

namespace MediaTransfer.Core;

public static partial class DestinationPaths
{
    [GeneratedRegex(@"[<>:""/\\|?*\x00-\x1f]")]
    private static partial Regex Invalid();
    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])($|\.)", RegexOptions.IgnoreCase)]
    private static partial Regex Reserved();
    [GeneratedRegex(@"\{([^{}]+)\}")]
    private static partial Regex Token();

    public static string Segment(string value)
    {
        var clean = Invalid().Replace(value, "_").TrimEnd(' ', '.');
        if (clean.Length == 0 || clean is "." or "..") clean = "Unknown";
        if (Reserved().IsMatch(clean)) clean = "_" + clean;
        if (clean.Length > 180) throw new IOException("NameTooLong");
        return clean;
    }

    public static string BackupScope(TransferOptions options)
    {
        if (!Path.IsPathFullyQualified(options.Destination)) throw new IOException("AbsoluteDestinationRequired");
        var root = Path.GetFullPath(options.Destination);
        if (options.AlbumFolderName == null) return root;
        var folder = Path.Combine(root, Segment(options.AlbumFolderName));
        EnsureUnderRoot(root, folder);
        RejectReparseAncestors(folder);
        return folder;
    }

    public static string Resolve(MediaAsset asset, TransferOptions options)
    {
        var root = BackupScope(options);
        if (options.AlbumFolderName != null)
        {
            var file = Path.Combine(root, Segment(asset.FileName));
            EnsureUnderRoot(root, file);
            RejectReparseAncestors(file);
            return file;
        }
        if (string.IsNullOrWhiteSpace(options.Pattern)) throw new IOException("EmptyPattern");
        var date = DateTime.TryParse(asset.OrganizationDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var anchorDate)
            ? anchorDate : asset.SourceDate;
        var kind = asset.OrganizationKind ?? asset.Kind;
        var tokens = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Year"] = date?.ToString("yyyy", CultureInfo.InvariantCulture) ?? "Unknown",
            ["Month"] = date?.ToString("MM", CultureInfo.InvariantCulture) ?? "Unknown",
            ["MonthName"] = date?.ToString("MMMM", CultureInfo.InvariantCulture) ?? "Unknown",
            ["Day"] = date?.ToString("dd", CultureInfo.InvariantCulture) ?? "Unknown",
            ["MediaType"] = kind == "Video" ? "Videos" : kind == "Photo" ? "Photos" : throw new IOException("UnsupportedMediaType"),
            ["DeviceName"] = Segment(asset.DeviceName),
            ["SourceFolder"] = Segment(asset.SourceFolder)
        };
        var parts = options.Pattern.Replace('\\', '/').Split('/');
        if (parts.Length > 12 || parts.Any(p => string.IsNullOrWhiteSpace(p) || p is "." or ".." || p.Contains(':')))
            throw new IOException("UnsafePattern");
        var expanded = parts.Select(p => Segment(Token().Replace(p, m =>
            tokens.TryGetValue(m.Groups[1].Value, out var v) ? v : throw new IOException("UnsupportedToken"))));
        var result = Path.GetFullPath(Path.Combine(new[] { root }.Concat(expanded).Append(Segment(asset.FileName)).ToArray()));
        EnsureUnderRoot(root, result);
        RejectReparseAncestors(result);
        return result;
    }

    public static void EnsureUnderRoot(string root, string path)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var fullRoot = Path.GetFullPath(root);
        var fullPath = Path.GetFullPath(path);
        var prefix = Path.EndsInDirectorySeparator(fullRoot) ? fullRoot : fullRoot + Path.DirectorySeparatorChar;
        if (!fullPath.Equals(fullRoot, comparison) && !fullPath.StartsWith(prefix, comparison))
            throw new IOException("DestinationEscapesRoot");
    }

    public static void RejectReparseAncestors(string path)
    {
        for (var p = Path.GetFullPath(path); !string.IsNullOrEmpty(p); p = Path.GetDirectoryName(p))
            if ((File.Exists(p) || Directory.Exists(p)) &&
                (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("ReparseDestinationNotSupported");
    }

    public static string UnusedName(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        for (int n = 1; n <= 10000; n++)
        {
            var p = Path.Combine(Path.GetDirectoryName(path)!,
                $"{Path.GetFileNameWithoutExtension(path)} ({n}){Path.GetExtension(path)}");
            if (!File.Exists(p) && !Directory.Exists(p)) return p;
        }
        throw new IOException("TooManyCollisions");
    }
}

public static class CompanionSelection
{
    // Heuristic, not a claim of authoritative Live Photo identity.
    public static IReadOnlyList<MediaAsset> Expand(IEnumerable<MediaAsset> selected, IEnumerable<MediaAsset> catalog)
    {
        static string Group(MediaAsset a) => a.DeviceId + "|" +
            Path.GetDirectoryName(a.SourcePath.Replace('/', Path.DirectorySeparatorChar)) + "|" +
            Path.GetFileNameWithoutExtension(a.FileName).ToUpperInvariant();
        var picked = selected.Where(a => a.Kind is "Photo" or "Video").ToList();
        var groups = picked.Select(Group).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var expanded = picked.Concat(catalog.Where(a => a.Kind is "Photo" or "Video" && groups.Contains(Group(a))))
            .DistinctBy(a => a.StableKey).ToList();
        var anchors = expanded.GroupBy(Group, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key,
            g => g.OrderBy(a => a.Kind == "Photo" ? 0 : 1)
                .ThenBy(a => a.FileName, StringComparer.Ordinal).First(), StringComparer.OrdinalIgnoreCase);
        return expanded.Select(a => a with { OrganizationKind = anchors[Group(a)].Kind,
            OrganizationDate = anchors[Group(a)].Created }).ToList();
    }
}
