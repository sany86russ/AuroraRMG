using System.Globalization;
using System.Text.Json;
using OldenEraTemplateEditor.Models;
using Olden_Era___Template_Editor.Services.Localization;

namespace Olden_Era___Template_Editor.Services;

/// <summary>Mandatory groups are document-wide, while placement arguments refer to their consuming zone.</summary>
internal static class MandatoryPlacementEdits
{
    internal readonly record struct RuleChange(bool Remove, string? Argument)
    {
        public bool ChangesRule => Remove || Argument is not null;
    }

    private sealed record Edit(Zone Zone, MandatoryContentGroup Original, MandatoryContentGroup Replacement);

    // Rules are authored before teams, caps and town distribution have settled. Check
    // the actual consumer in each variant. Keep non-numeric or unknown rule forms visible
    // to the validator instead of attempting to interpret them.
    internal static bool MissingObject(Zone zone, ContentPlacementRule rule) =>
        rule is { Type: "MainObject", Args.Count: 1 }
        && int.TryParse(rule.Args[0], NumberStyles.None, CultureInfo.InvariantCulture, out int index)
        && index >= (zone.MainObjects?.Count ?? 0);

    internal static void FitToFinalZones(RmgTemplate template, IEnumerable<Zone> zones) =>
        Prepare(template, zones, (zone, rule) => MissingObject(zone, rule) ? new(true, null) : default)();

    internal static RuleChange ReindexMainObject(ContentPlacementRule rule, int deletedIndex)
    {
        if (rule is not { Type: "MainObject", Args.Count: > 0 }
            || !int.TryParse(rule.Args[0], NumberStyles.None, CultureInfo.InvariantCulture, out int index))
            return default;
        if (index == deletedIndex) return new(true, null);
        return index > deletedIndex ? new(false, (index - 1).ToString(CultureInfo.InvariantCulture)) : default;
    }

    /// <summary>Resolves all affected groups before the caller changes graph or content state.</summary>
    internal static Action Prepare(RmgTemplate? template, IEnumerable<Zone> zones,
        Func<Zone, ContentPlacementRule, RuleChange> decide)
    {
        if (template?.MandatoryContent is not { Count: > 0 } definitions) return static () => { };
        var editedZones = zones.Distinct().ToArray();
        var byName = definitions.Where(group => group is not null).ToLookup(group => group.Name, StringComparer.Ordinal);
        var consumers = (template.Variants ?? []).Where(variant => variant is not null)
            .SelectMany(variant => variant.Zones ?? []).Where(zone => zone is not null).Concat(editedZones).Distinct()
            .SelectMany(zone => (zone.MandatoryContent ?? []).Distinct(StringComparer.Ordinal))
            .Where(name => !string.IsNullOrEmpty(name)).ToLookup(name => name, StringComparer.Ordinal);
        var reserved = byName.Select(group => group.Key).Concat(consumers.Select(group => group.Key)).ToHashSet(StringComparer.Ordinal);
        var plan = new List<Edit>();
        foreach (var zone in editedZones)
        foreach (string name in (zone.MandatoryContent ?? []).Where(name => !string.IsNullOrEmpty(name)).Distinct(StringComparer.Ordinal))
        {
            var matching = byName[name];
            // A decision may concern a specific occurrence of an otherwise identical rule.
            // Evaluate it once against the original and apply it at the same slot on the copy.
            var decisions = new Dictionary<(int Item, int Rule), RuleChange>();
            MandatoryContentGroup? changed = null;
            foreach (var group in matching)
            {
                for (int i = 0; i < (group.Content?.Count ?? 0); i++)
                {
                    if (group.Content![i]?.Rules is not { } rules) continue;
                    for (int r = 0; r < rules.Count; r++)
                    {
                        if (rules[r] is not { } rule) continue;
                        var change = decide(zone, rule);
                        if (change.ChangesRule) decisions.Add((i, r), change);
                    }
                }
                if (decisions.Count > 0) { changed = group; break; }
            }
            if (changed is null) continue;
            if (matching.Skip(1).Any())
                throw new InvalidOperationException(LocalizationManager.T("S.EC.AmbiguousMandatoryPlacement", name, zone.Name));

            // Only one zone owns a uniquely consumed definition. Otherwise keep the original
            // available to every other zone, including zones in other variants.
            var copy = JsonSerializer.Deserialize<MandatoryContentGroup>(
                JsonSerializer.Serialize(changed, JsonExport.Options), JsonExport.Options)!;
            if (consumers[name].Skip(1).Any())
            {
                string stem = name + "__aurora";
                copy.Name = stem;
                for (int suffix = 2; !reserved.Add(copy.Name); suffix++)
                    copy.Name = stem + "_" + suffix.ToString(CultureInfo.InvariantCulture);
            }
            for (int i = 0; i < (copy.Content?.Count ?? 0); i++)
            {
                var item = copy.Content![i];
                if (item?.Rules is not { Count: > 0 } rules) continue;
                for (int r = rules.Count - 1; r >= 0; r--)
                {
                    if (!decisions.TryGetValue((i, r), out var change)) continue;
                    if (change.Remove) rules.RemoveAt(r);
                    else if (change.Argument is { } replacement) rules[r].Args![0] = replacement;
                }
                if (rules.Count == 0) item.Rules = null;
            }
            plan.Add(new(zone, changed, copy));
        }
        return () =>
        {
            foreach (var edit in plan)
            {
                if (edit.Original.Name == edit.Replacement.Name)
                    definitions[definitions.IndexOf(edit.Original)] = edit.Replacement;
                else
                {
                    definitions.Add(edit.Replacement);
                    var assigned = edit.Zone.MandatoryContent!;
                    for (int i = 0; i < assigned.Count; i++)
                        if (assigned[i] == edit.Original.Name) assigned[i] = edit.Replacement.Name;
                }
            }
        };
    }
}
