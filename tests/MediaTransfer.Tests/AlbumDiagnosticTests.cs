using MediaTransfer.Core;

namespace MediaTransfer.Tests;

internal static partial class Program
{
    private static async Task RunAlbumDiagnosticTests()
    {
        const string date = "2026-09-09T10:30:00";
        static AlbumManifest List(params string[] records) => AlbumManifest.Parse(
            "IMT-ALBUM-MANIFEST-V1\nAlbum|Family\n" + string.Join('\n', records));
        await Test("album diagnostics distinguish unique records, eligible media and intentional copies", () =>
        {
            var manifest = List("Exact|" + date, "exact|" + date, "Imported|" + date, "Missing|" + date,
                "Crowded|" + date, "Unique|" + date);
            var exact = Asset("Exact.HEIC");
            var copy = exact with { PersistentId = "other-copy", ObjectId = "other-object" };
            var imported = Asset("Imported.png") with { Created = null };
            var missing = Asset("Missing.aae") with { Kind = "Metadata" };
            var collision = Asset("Crowded.jpg") with { Created = "2026-09-09T10:31:00" };
            var movie = Asset("Unique.MOV");
            var catalog = new[] { exact, copy, imported, missing, collision, collision with { PersistentId = "other" }, movie };
            var match = manifest.ResolveMatches(catalog);
            Check(match.Records.Select(r => r.Status).SequenceEqual(new[] { AlbumRecordStatus.Matched, AlbumRecordStatus.Matched,
                AlbumRecordStatus.Missing, AlbumRecordStatus.Ambiguous, AlbumRecordStatus.Matched }), "incorrect record diagnostics or ordering");
            Check(match.Assets.SetEquals([exact, copy, imported, movie]) && match.MatchedUniqueRecords == 3 &&
                match.ExactDateMatches == 3 && match.UniqueNameFallbackMatches == 1 && match.Records[0].CandidateCount == 2 &&
                match.Records[2].CandidateCount == 0 && match.Records[3].CandidateCount == 2, "incorrect asset or candidate accounting");
            Check(match.Records.All(r => !string.IsNullOrWhiteSpace(r.Reason)) && match.Records[0].DateTaken == exact.SourceDate,
                "missing file-level explanations");
            var deduplicated = manifest.ResolveMatches(catalog, false);
            Check(deduplicated.Records[0].CandidateCount == 1 && deduplicated.SkippedRepeatedRecords == 1,
                "duplicate selection policy was lost");
            return Task.CompletedTask;
        });
        await Test("one scanned name cannot be assigned to competing manifest dates", () =>
        {
            var manifest = List("CHATGPT_IMAGE|2026-09-01T10:00:00", "CHATGPT_IMAGE|2026-09-02T10:00:00");
            var one = Asset("CHATGPT_IMAGE.PNG");
            var conflict = manifest.ResolveMatches([one]);
            Check(conflict.Assets.Count == 0 && conflict.Records.All(r => r.Status == AlbumRecordStatus.Ambiguous && r.CandidateCount == 1),
                "assigned one candidate arbitrarily");
            var exact = one with { Created = "2026-09-02T10:00:00" };
            var preferred = manifest.ResolveMatches([exact]);
            Check(preferred.Assets.SetEquals([exact]) && preferred.Records[0].Status == AlbumRecordStatus.Missing &&
                preferred.Records[1].Status == AlbumRecordStatus.Matched, "weaker fallback claimed an exact match");
            return Task.CompletedTask;
        });
        await Test("UUID timestamp diagnostics require a unique file and a unique record within the existing tolerance", () =>
        {
            const string id1 = "077C2BD0-781C-4257-B1F2-A09FA130B0A3";
            const string id2 = "077C2BD0-781C-4257-B1F2-A09FA130B0A4";
            var file = Asset("JILC3550.PNG") with { Created = "2026-09-09T10:30:30" };
            var boundary = List(id1 + "|" + date);
            Check(boundary.ResolveMatches([file]).Records.Single().Status == AlbumRecordStatus.Matched,
                "inclusive upper boundary regressed");
            Check(boundary.ResolveMatches([file with { Created = "2026-09-09T10:30:30.001" }]).Records.Single().Status == AlbumRecordStatus.Missing,
                "new fuzzy match outside existing tolerance");
            var overlap = List(id1 + "|" + date, id2 + "|2026-09-09T10:30:40");
            var second = file with { PersistentId = "second", Created = "2026-09-09T10:31:00" };
            var conflict = overlap.ResolveMatches([file, second]);
            Check(conflict.Assets.Count == 0 && conflict.Records.All(r => r.Status == AlbumRecordStatus.Ambiguous) &&
                conflict.Records.Select(r => r.CandidateCount).SequenceEqual([1, 2]), "overlap between two UUID records claimed a file");
            var exactUuid = file with { FileName = id1 + ".PNG", Created = date };
            var complete = boundary.ResolveMatches([exactUuid, file]);
            Check(complete.Assets.SetEquals([exactUuid]) && complete.ImportedNameTimestampFallbackMatches == 0,
                "UUID record with exact match claimed another nearby file");
            return Task.CompletedTask;
        });
    }
}
