using Olden_Era___Template_Editor.Models;
using Olden_Era___Template_Editor.Services.Generation;
using OldenEraTemplateEditor.Models;

namespace Olden_Era___Template_Editor.Services.Analysis;

internal sealed record SeedCandidate(
    int Index, QuickGenerateOptions Options, GeneratorSettings Settings, RmgTemplate Template,
    MapTopology Topology, BalanceReport Balance, ContentSummary Content, IReadOnlyList<string> Warnings)
{
    public bool IsOriginal => Index == 0;
    public string Hex => unchecked((uint)Options.Seed).ToString("X8");
    // Team generation can replace the seed's initial topology with a fixed team layout.
    internal bool HasSameLayout(SeedCandidate other) =>
        Settings.EffectiveAllianceLayout == other.Settings.EffectiveAllianceLayout &&
        (Settings.EffectiveAllianceLayout != AllianceLayout.ExistingTopology || Topology == other.Topology);
    public int? Score => !Balance.Applicable ? null : Balance.Teams.Any(team => team.Players.Count > 1)
        ? Math.Min(Balance.Score, Balance.TeamScore) : Balance.Score;
}

internal sealed record SeedComparisonResult(IReadOnlyList<SeedCandidate> Choices, IReadOnlyList<string> Rejected);

/// <summary>Build a reproducible shortlist without modifying a document, its active seed or any files.</summary>
internal static class QuickSeedComparison
{
    internal const int Count = 16;

    internal static Task<SeedComparisonResult> CompareAsync(QuickGenerateOptions options,
        TemplateReferenceCatalog? catalog, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var snapshot = options.ForSeed(options.Seed);
        return Task.Run(() => Compare(snapshot, catalog, cancellationToken), cancellationToken);
    }

    private static SeedComparisonResult Compare(QuickGenerateOptions source, TemplateReferenceCatalog? catalog,
        CancellationToken token)
    {
        var choices = new List<SeedCandidate>(Count);
        var rejected = new List<string>();
        // System.Random(int) folds +/- seeds together and maps int.MinValue to int.MaxValue.
        // Preserve the exact entered seed and visit distinct streams even at the signed boundary.
        long start = Math.Min(int.MaxValue, Math.Abs((long)source.Seed));
        for (int i = 0; i < Count; i++)
        {
            token.ThrowIfCancellationRequested();
            int seed = i == 0 ? source.Seed : (int)((start + i) % int.MaxValue);
            var options = source.ForSeed(seed);
            GeneratorSettings settings;
            RmgTemplate template;
            MapTopology topology;
            try
            {
                settings = RandomTemplateBuilder.Build(options);
                template = TemplateGenerator.Generate(settings, out topology);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException)
            {
                rejected.Add($"{seed:X8} · {ex.Message}");
                continue;
            }

            token.ThrowIfCancellationRequested();
            var issues = TemplateCompatibilityValidator.Validate(template, TemplateValidationMode.StrictExport, catalog);
            if (issues.FirstOrDefault(x => x.Severity == TemplateIssueSeverity.Error) is { } error)
            {
                rejected.Add($"{seed:X8} · {error.Path} · {error.Message}");
                continue;
            }
            var report = TemplateBalanceReport.Analyze(template);
            var warnings = issues.Where(x => x.Severity == TemplateIssueSeverity.Warning)
                .Select(x => x.Message).Distinct(StringComparer.Ordinal).ToArray();
            choices.Add(new(i, options, settings, template, topology, report,
                TemplateContentSummary.Analyze(template), warnings));
        }

        token.ThrowIfCancellationRequested();
        // Keep the original first on a tie. Solo maps have no fairness score and stay in seed order.
        return new(choices.OrderByDescending(c => c.Score).ThenBy(c => c.Index).ToArray(), rejected);
    }
}
