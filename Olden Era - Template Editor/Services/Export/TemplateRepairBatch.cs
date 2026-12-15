using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Olden_Era___Template_Editor.Services.Analysis;
using OldenEraTemplateEditor.Models;

namespace Olden_Era___Template_Editor.Services.Export;

internal sealed record RepairReview(string FileName, string? SourceSha256, string? OutputSha256,
    IReadOnlyList<TemplateValidationIssue> Before, IReadOnlyList<TemplateValidationIssue> After,
    IReadOnlyList<TemplateChange> Changes, string? Error)
{
    [JsonIgnore] internal string SourcePath { get; init; } = "";
    [JsonIgnore] internal string? LimitSourcePath { get; init; }
    public int InitialCount => Before.Count(i => i.Severity != TemplateIssueSeverity.Information);
    public int RemainingCount => After.Count(i => i.Severity != TemplateIssueSeverity.Information);
    public bool ChangesGameplay => Changes.Any(c => c.Gameplay);
    public bool Ready => Error == null && Changes.Count > 0 && RemainingCount == 0 && OutputSha256 != null;
    public string? Entry => Ready ? (ChangesGameplay ? "review/" : "technical/") + FileName : null;
}

internal sealed record RepairBatch(RepairOptions Options, IReadOnlyList<RepairReview> Files)
{
    public int Initial => Files.Sum(f => f.InitialCount);
    public int Remaining => Files.Sum(f => f.RemainingCount);
    public int Skipped => Files.Count(f => f.Error != null);
    public int Copies => Files.Count(f => f.Ready);
}

internal static class TemplateRepairBatch
{
    private static readonly JsonSerializerOptions ReadOptions = new(JsonExport.Options)
        { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, MaxDepth = 128 };
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static Task<RepairBatch> InspectAsync(IEnumerable<string> paths, TemplateReferenceCatalog catalog,
        RepairOptions options, CancellationToken token = default, IProgress<(int Done, int Total)>? progress = null)
        => Task.Run(() =>
        {
            var files = paths.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase).ToArray();
            var reviews = new List<RepairReview>();
            foreach (string file in files)
            {
                token.ThrowIfCancellationRequested();
                string? sha = null;
                try
                {
                    byte[] bytes = File.ReadAllBytes(file);
                    sha = Hash(bytes);
                    string? reference = options.RelatedLimits && Path.GetFileName(file).Equals("Jebus Cross F x4.rmg.json", StringComparison.OrdinalIgnoreCase)
                        ? files.FirstOrDefault(p => Path.GetDirectoryName(p) == Path.GetDirectoryName(file)
                            && Path.GetFileName(p).Equals("Jebus Cross Classic.rmg.json", StringComparison.OrdinalIgnoreCase)) : null;
                    var review = Inspect(Path.GetFileName(file), bytes, catalog, options, reference, out _);
                    reviews.Add(review with { SourcePath = file, LimitSourcePath = reference });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or
                    InvalidOperationException or ArgumentException or FormatException or OverflowException or NotSupportedException)
                {
                    // This message also goes into the portable ZIP report. Keep local directories private.
                    string message = ex is IOException or UnauthorizedAccessException
                        ? ex.GetType().Name + " · " + Path.GetFileName(file) : ex.Message;
                    reviews.Add(new(Path.GetFileName(file), sha, null, [], [], [], message) { SourcePath = file });
                }
                progress?.Report((reviews.Count, files.Length));
            }
            token.ThrowIfCancellationRequested();
            return new RepairBatch(options, reviews);
        }, token);

    // Reopen the exact bytes that will be written. A valid import can contain native guard
    // markers that strict generation forbids. Only accept those already present on input.
    private static RepairReview Inspect(string name, byte[] bytes, TemplateReferenceCatalog catalog, RepairOptions options,
        string? reference, out byte[]? output)
    {
        output = null;
        string original = Utf8.GetString(bytes).TrimStart('\uFEFF');
        RmgTemplate source;
        List<TemplateChange> recovered = [];
        try { source = TemplateJsonReader.Deserialize(original, ReadOptions) ?? throw new JsonException("Missing template root."); }
        catch (DuplicateJsonPropertyException)
        {
            if (!TryRecoverDefinitions(original, recovered, out string repaired)) throw;
            original = repaired;
            source = TemplateJsonReader.Deserialize(original, ReadOptions) ?? throw new JsonException("Missing template root.");
        }
        RmgTemplate? donor = null;
        if (reference != null)
        {
            string jsonSource = Utf8.GetString(File.ReadAllBytes(reference)).TrimStart('\uFEFF');
            donor = TemplateJsonReader.Deserialize(jsonSource, ReadOptions) ?? throw new JsonException("Missing reference template.");
            if (TemplateCompatibilityValidator.Validate(donor, TemplateValidationMode.TolerantImport, catalog)
                .Any(i => i.Severity != TemplateIssueSeverity.Information)) donor = null;
        }
        var plan = TemplateRepair.Analyze(source, catalog, options, donor);
        var duplicates = recovered.Select(c => new TemplateValidationIssue("json.repeatedDefinition", c.Path,
            TemplateIssueSeverity.Warning, "A repeated block is an exact subset of another block."));
        var review = new RepairReview(name, Hash(bytes), null, [.. duplicates, .. plan.Before], plan.After,
            [.. recovered, .. plan.Changes], null);
        if (review.Changes.Count == 0 || review.RemainingCount > 0) return review;
        if (!catalog.IsComplete) return review with { Error = "A complete game catalog is required to verify copies." };
        var preservation = TemplateRoundTripAudit.Compare(original, JsonSerializer.Serialize(source, JsonExport.Options));
        if (!preservation.PreservesValues)
            return review with { Error = "Import changes an original value at " + preservation.Differences[0].Path };

        string json = JsonSerializer.Serialize(plan.Template, JsonExport.Options);
        var readBack = TemplateJsonReader.Deserialize(json, ReadOptions) ?? throw new JsonException("Empty repaired template.");
        if (JsonSerializer.Serialize(readBack, JsonExport.Options) != json)
            return review with { Error = "The exported template is not stable when reopened." };
        var strict = TemplateCompatibilityValidator.Validate(readBack, TemplateValidationMode.StrictExport, catalog);
        foreach (var issue in strict.Where(i => i.Severity == TemplateIssueSeverity.Error))
        {
            if (issue.Code is "guard.nativeValue" or "guard.nativeCenter" && plan.Before.Contains(
                issue with { Severity = TemplateIssueSeverity.Information })) continue;
            return review with { Error = $"{issue.Path} · {issue.Message}" };
        }
        var again = TemplateRepair.Analyze(readBack, catalog, options);
        if (again.Changes.Count != 0 || again.Before.Any(i => i.Severity != TemplateIssueSeverity.Information))
            return review with { Error = "The exported template still requires repairs." };
        output = Utf8.GetBytes(json);
        return review with { OutputSha256 = Hash(output) };
    }

    internal static Task SaveAsync(string destination, RepairBatch batch, TemplateReferenceCatalog catalog,
        CancellationToken token = default) => Task.Run(async () =>
    {
        if (!destination.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || batch.Copies == 0)
            throw new InvalidOperationException("Choose a ZIP destination and resolve all warnings in at least one template.");
        if (batch.Files.Any(f => string.Equals(f.SourcePath, Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("The selected destination is an input file.");
        var entries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await AtomicArchive.WriteAsync(destination, async (zip, cancel) =>
        {
            foreach (var file in batch.Files.Where(f => f.Ready))
            {
                cancel.ThrowIfCancellationRequested();
                if (Path.GetFileName(file.SourcePath) != file.FileName || !file.FileName.EndsWith(".rmg.json", StringComparison.OrdinalIgnoreCase)
                    || file.FileName.IndexOfAny(['/', '\\', ':']) >= 0 || !entries.Add(file.Entry!))
                    throw new InvalidOperationException("Ambiguous output name: " + file.FileName);
                var bytes = await File.ReadAllBytesAsync(file.SourcePath, cancel).ConfigureAwait(false);
                if (Hash(bytes) != file.SourceSha256) throw new IOException("Source changed since preview: " + file.FileName);
                var rechecked = Inspect(file.FileName, bytes, catalog, batch.Options, file.LimitSourcePath, out var output);
                if (!rechecked.Ready || output == null || rechecked.OutputSha256 != file.OutputSha256)
                    throw new InvalidOperationException("Repair result changed since preview: " + file.FileName);
                await AtomicArchive.AddAsync(zip, file.Entry!, output, cancel);
            }
            await AtomicArchive.AddTextAsync(zip, "report.json", JsonSerializer.Serialize(batch, JsonExport.Options), cancel);
        }, token);
    }, token);

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    // Repair-only recovery. Do not select the last property or concatenate blocks.
    // One existing array must already contain every definition in all copies, with
    // byte-identical values and the same relative order. Normal imports remain strict.
    private static bool TryRecoverDefinitions(string json, List<TemplateChange> changes, out string result)
    {
        result = json;
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
            { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, MaxDepth = 128 });
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
        var fields = doc.RootElement.EnumerateObject().GroupBy(p => p.Name, StringComparer.Ordinal).ToList();
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (var field in fields)
            {
                if (field.Count() == 1) { field.First().WriteTo(writer); continue; }
                if (field.Key is not ("zoneLayouts" or "mandatoryContent") ||
                    field.Any(p => p.Value.ValueKind != JsonValueKind.Array || p.Value.GetArrayLength() == 0)) return false;
                var complete = field.OrderByDescending(p => p.Value.GetArrayLength()).First();
                var definitions = new Dictionary<string, (int Index, string Value)>(StringComparer.Ordinal);
                foreach (var item in complete.Value.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("name", out var id)
                        || id.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(id.GetString())
                        || !definitions.TryAdd(id.GetString()!, (definitions.Count, item.GetRawText()))) return false;
                }
                foreach (var block in field)
                {
                    int previous = -1;
                    foreach (var item in block.Value.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("name", out var id)
                            || id.ValueKind != JsonValueKind.String || !definitions.TryGetValue(id.GetString()!, out var existing)
                            || existing.Index <= previous || existing.Value != item.GetRawText()) return false;
                        previous = existing.Index;
                    }
                }
                complete.WriteTo(writer);
                changes.Add(new("Repeated", "$." + field.Key, string.Join(" + ", field.Select(p => p.Value.GetArrayLength())),
                    definitions.Count.ToString()));
            }
            writer.WriteEndObject();
        }
        if (changes.Count == 0) return false;
        result = Utf8.GetString(buffer.ToArray());
        return true;
    }
}
