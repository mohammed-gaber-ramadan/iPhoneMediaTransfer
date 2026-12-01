using System.Globalization;
using System.Text.Json;
using MediaTransfer.Core;
using MediaTransfer.Infrastructure;

namespace MediaTransfer.Cli;

internal static class Program
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    public static async Task<int> Main(string[] args)
    {
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancel.Cancel(); };
        try
        {
            if (args.Length == 0 || args[0] == "help") { Help(); return 0; }
            if (!OperatingSystem.IsWindows()) { Console.Error.WriteLine("USB commands require Windows 11."); return 2; }
            var (source, index, transfer) = Services.Create();
            string? Option(string key)
            {
                int position = Array.IndexOf(args, key);
                if (position < 0) return null;
                if (position + 1 == args.Length) throw new ArgumentException($"Missing value for {key}");
                return args[position + 1];
            }
            bool Has(string flag) => args.Contains(flag, StringComparer.Ordinal);
            async Task<DeviceInfo> Device()
            {
                var devices = new List<DeviceInfo>();
                await foreach (var d in source.DiscoverAsync(cancel.Token)) devices.Add(d);
                var id = Option("--device");
                if (id != null) return devices.Single(d => d.Id == id);
                var apple = devices.Where(d => d.Manufacturer.Contains("Apple", StringComparison.OrdinalIgnoreCase) ||
                    d.Name.Contains("iPhone", StringComparison.OrdinalIgnoreCase)).ToList();
                if (apple.Count == 1) return apple[0];
                throw new InvalidOperationException("Use devices to inspect results, then specify --device. No automatic choice among multiple devices.");
            }
            switch (args[0])
            {
                case "devices":
                    var devices = new List<DeviceInfo>();
                    await foreach (var d in source.DiscoverAsync(cancel.Token)) devices.Add(d);
                    Console.WriteLine(JsonSerializer.Serialize(devices, Json)); return 0;
                case "watch":
                    var previous = new HashSet<string>();
                    while (!cancel.IsCancellationRequested)
                    {
                        var current = new List<DeviceInfo>();
                        await foreach (var d in source.DiscoverAsync(cancel.Token)) current.Add(d);
                        foreach (var d in current.Where(d => !previous.Contains(d.Id))) Console.WriteLine(JsonSerializer.Serialize(new { at = DateTimeOffset.UtcNow, state = "Connected", device = d }));
                        foreach (var id in previous.Except(current.Select(d => d.Id))) Console.WriteLine(JsonSerializer.Serialize(new { at = DateTimeOffset.UtcNow, state = "Disconnected", deviceId = id }));
                        previous = current.Select(d => d.Id).ToHashSet();
                        await Task.Delay(2000, cancel.Token);
                    }
                    return 0;
                case "scan":
                    var device = await Device();
                    var catalogPath = Option("--out") ?? "catalog.jsonl";
                    await using (var writer = new StreamWriter(catalogPath, append: false))
                    {
                        int count = 0;
                        await foreach (var a in source.ScanAsync(device, cancel.Token))
                        {
                            await writer.WriteLineAsync(JsonSerializer.Serialize(a)); count++;
                            if (count % 100 == 0) Console.Error.WriteLine($"Scanned {count:N0} media resources");
                        }
                        Console.Error.WriteLine($"Scan complete: {count:N0} resources. Metadata is stored locally in {catalogPath}.");
                    }
                    return 0;
                case "copy":
                case "import-new":
                case "retry":
                {
                    var connected = await Device();
                    var all = new List<MediaAsset>();
                    // Always rescan. Persisted object IDs from an earlier session are never reused.
                    await foreach (var a in source.ScanAsync(connected, cancel.Token)) all.Add(a);
                    IEnumerable<MediaAsset> selected = all;
                    if (Option("--name") is { } name) selected = selected.Where(a => a.FileName.Equals(name, StringComparison.OrdinalIgnoreCase));
                    if (Has("--videos")) selected = selected.Where(a => a.Kind == "Video");
                    if (Option("--min-mb") is { } min) selected = selected.Where(a => a.Size >= double.Parse(min, CultureInfo.InvariantCulture) * 1_000_000);
                    if (Option("--from") is { } from) selected = selected.Where(a => a.SourceDate >= DateTime.ParseExact(from, "yyyy-MM-dd", CultureInfo.InvariantCulture));
                    if (Option("--to") is { } to) selected = selected.Where(a => a.SourceDate < DateTime.ParseExact(to, "yyyy-MM-dd", CultureInfo.InvariantCulture).AddDays(1));
                    if (args[0] == "retry")
                    {
                        var retry = (await index.IncompleteAsync(connected.Id, cancel.Token)).Select(a => a.StableKey).ToHashSet();
                        selected = selected.Where(a => retry.Contains(a.StableKey));
                    }
                    var destination = Option("--destination") ?? throw new ArgumentException("--destination is required.");
                    var options = new TransferOptions(Path.GetFullPath(destination),
                        Pattern: Option("--pattern") ?? "{MediaType}\\{Year}\\{Month} {MonthName}",
                        Verification: Enum.Parse<VerificationMode>(Option("--verify") ?? "Standard", ignoreCase: true),
                        Duplicates: Enum.Parse<DuplicateMode>(Option("--duplicates") ?? "Smart", ignoreCase: true),
                        ReserveBytes: long.Parse(Option("--reserve-mb") ?? "2048", CultureInfo.InvariantCulture) * 1024 * 1024,
                        OriginalsConfirmed: Has("--originals-confirmed"));
                    var list = CompanionSelection.Expand(selected, all).ToList();
                    if (args[0] == "import-new")
                    {
                        var fresh = new List<MediaAsset>();
                        foreach (var a in list) if (!await transfer.IsBackedUpAsync(a, options.Destination, cancel.Token)) fresh.Add(a);
                        list = fresh;
                    }
                    Console.Error.WriteLine($"Selected {list.Count:N0} resources including possible companions; {list.Sum(a => a.Size ?? 0) / 1_000_000d:N1} MB.");
                    if (list.Count == 0) return 0;
                    if (!Has("--all") && Option("--name") == null && args[0] == "copy")
                        throw new ArgumentException("Use --name for a test file or --all to copy the filtered collection.");
                    using var sleep = new SleepGuard(options.PreventSleep);
                    var report = new Progress<TransferProgress>(p => Console.Error.WriteLine(JsonSerializer.Serialize(p)));
                    var results = await transfer.RunAsync(list, options, new PauseGate(), report, null, cancel.Token);
                    var reportPath = Option("--report") ?? "transfer-report.json";
                    await File.WriteAllTextAsync(reportPath, JsonSerializer.Serialize(new
                    {
                        product = "iPhone Media Transfer USB gate probe", at = DateTimeOffset.UtcNow,
                        os = Environment.OSVersion.ToString(), runtime = Environment.Version.ToString(),
                        mode = options.Verification.ToString(), results,
                        note = "Contains local media metadata. No automatic upload. Throughput is not independently certified."
                    }, Json));
                    return results.Any(r => r.Status is TransferStatus.Failed or TransferStatus.Cancelled) || results.Count != list.Count ? 1 : 0;
                }
                default: Help(); return 2;
            }
        }
        catch (OperationCanceledException) { Console.Error.WriteLine("Cancelled. Retry will restart incomplete files."); return 130; }
        catch (Exception e)
        {
            Console.Error.WriteLine(e is SourceFailure sf ? sf.Code : $"Command failed ({e.GetType().Name}). Check arguments, device unlock/trust and destination access.");
            return 1;
        }
    }
    private static void Help() => Console.WriteLine("""
        iPhone Media Transfer — USB gate probe, not a qualified production release
        devices
        watch                                      (Ctrl+C to stop)
        scan [--device ID] --out catalog.jsonl
        copy --name IMG_1234.MOV --destination D:\Imports --originals-confirmed
        copy --all --videos --min-mb 1024 --destination D:\Imports --originals-confirmed
        import-new --destination D:\Imports --originals-confirmed
        retry --destination D:\Imports --originals-confirmed
        Options: --device ID --from yyyy-MM-dd --to yyyy-MM-dd --pattern PATTERN
                 --verify Fast|Standard|Maximum --duplicates Smart|SkipExisting|Rename|Replace
                 --reserve-mb 2048 --report transfer-report.json
        Keep Originals must be enabled on the iPhone. Copy selection includes possible
        same-folder, same-stem companions. No source deletions. No telemetry.
        """);
}
