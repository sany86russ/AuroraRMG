using System.Text.Json;
using OldenEraTemplateEditor.Models;

namespace Olden_Era___Template_Editor.Services.Analysis;

/// <summary>Changes to victory rules, towns, hero limits and loot are opt-in independently.</summary>
internal sealed record RepairOptions(bool Capitals = false, bool HeroLimit = false,
    bool Objectives = false, bool Content = false, int PoolVariant = 1, bool RelatedLimits = false);

internal sealed record TemplateChange(string Kind, string Path, string Before, string After, bool Gameplay = false);

internal sealed record RepairPlan(RmgTemplate Template, IReadOnlyList<TemplateValidationIssue> Before,
    IReadOnlyList<TemplateValidationIssue> After, IReadOnlyList<TemplateChange> Changes);

/// <summary>Work on a detached document. Inspect every variant, never infer a fix from a localized message.</summary>
internal static partial class TemplateRepair
{
    internal static RepairPlan Analyze(RmgTemplate source, TemplateReferenceCatalog catalog, RepairOptions options,
        RmgTemplate? limitSource = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(options);
        if (options.PoolVariant is < 1 or > 3) throw new ArgumentOutOfRangeException(nameof(options));
        var before = TemplateCompatibilityValidator.Validate(source, TemplateValidationMode.TolerantImport, catalog);
        var map = TemplateRefactor.CreateEditingCopy(source);
        var changes = new List<TemplateChange>();
        if (before.All(i => i.Severity == TemplateIssueSeverity.Information) ||
            before.Any(i => i.Code is "node.null" or "reference.duplicate" or "variants.empty" or "zones.empty"))
            return new(map, before, before, changes);

        var missing = before.Where(i => i.Code == "reference.missing").Select(i => i.Path).ToHashSet(StringComparer.Ordinal);
        if (options.RelatedLimits && limitSource != null)
            RestoreMatchingLimits(map, limitSource, missing, changes);
        var limits = (map.ContentCountLimits ?? []).Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        if (options.HeroLimit && map.GameRules is { HeroCountMax: > 10, HeroCountMin: null or <= 10 } rules)
        {
            changes.Add(new("Heroes", "gameRules.heroCountMax", rules.HeroCountMax.ToString()!, "10", true));
            rules.HeroCountMax = 10;
        }
        for (int i = 0; i < (map.Variants?.Count ?? 0); i++)
        {
            var variant = map.Variants![i];
            if (variant.Zones is not { Count: > 0 } zones ||
                zones.Any(z => string.IsNullOrWhiteSpace(z.Name)) ||
                zones.Select(z => z.Name).Distinct(StringComparer.Ordinal).Count() != zones.Count) continue;
            string path = $"variants[{i}]";
            FixObjectives(variant, map.GameRules?.WinConditions, path, options, changes);
            FixLinks(variant, path, changes);
            FixOrientation(variant, path, changes);
            for (int j = 0; j < zones.Count; j++)
            {
                var zone = zones[j];
                string zonePath = $"{path}.zones[{j}]";
                FixReferences(zone, zonePath, missing, limits, catalog, options, changes);
                FixAnchors(map, zone, zonePath, changes);
            }
        }
        var after = TemplateCompatibilityValidator.Validate(map, TemplateValidationMode.TolerantImport, catalog);
        return new(map, before, after, changes);
    }

    private static void FixObjectives(Variant variant, WinConditions? win, string path, RepairOptions options, List<TemplateChange> changes)
    {
        var objects = variant.Zones!.SelectMany((zone, z) => (zone.MainObjects ?? []).Select((obj, j) =>
            (Zone: zone, Object: obj, Path: $"{path}.zones[{z}].mainObjects[{j}]"))).ToArray();
        var starts = objects.Where(x => KnownValues.IsPlayerStart(x.Object)).ToArray();

        // Preserve the second town and its owner. Only a clear primary or a numbered pair
        // is actionable. A different pair of unnumbered starts remains for manual review.
        if (options.Objectives)
        {
            foreach (var group in starts.GroupBy(x => x.Object.Spawn))
            {
                if (group.Count() != 2) continue;
                var pair = group.OrderBy(x => x.Zone.Name, StringComparer.Ordinal).ToArray();
                var first = pair[0]; var other = pair[1];
                if (!first.Zone.Name.EndsWith("-1", StringComparison.Ordinal)
                    || other.Zone.Name != first.Zone.Name[..^1] + "2"
                    || other.Object.IsStartCity == true || other.Object.IsKeyObject == true
                    || other.Object.Owner is { Length: > 0 } owner && owner != "None" && owner != group.Key) continue;
                other.Object.Type = "City";
                other.Object.Owner = group.Key;
                other.Object.Spawn = null;
                changes.Add(new("SecondTown", other.Path, $"{other.Zone.Name} · Spawn {group.Key}", $"City · {group.Key}", true));
            }
            if (win?.CityHold == true && !objects.Any(x => x.Object is { Type: "City" or "Spawn", HoldCityWinCon: true }))
            {
                var targets = objects.Where(x => x.Zone.Name == "Center" &&
                    x.Object is { Type: "City", Placement: "Center", Owner: null or "" or "None", HoldCityWinCon: not true }).ToList();
                if (targets.Count == 1)
                {
                    var target = targets[0];
                    changes.Add(new("Objective", target.Path + ".holdCityWinCon", target.Object.HoldCityWinCon == false ? "false" : "—", "Center · City", true));
                    target.Object.HoldCityWinCon = true;
                }
            }
            if (win is { CityHold: false, GladiatorArena: true })
                foreach (var item in objects.Where(x => x.Object is { Type: "GladiatorArena", HoldCityWinCon: true }))
                {
                    item.Object.HoldCityWinCon = null;
                    changes.Add(new("Arena", item.Path + ".holdCityWinCon", "true", "—", true));
                }
        }
        if (options.Capitals && win?.LostStartCity == true)
        {
            var keyCities = objects.Select(x => x.Object).Where(o => o.IsKeyObject == true && o.Type is "Spawn" or "City").ToArray();
            if (keyCities.Any(o => o.Type == "City" && o.Owner is null or "" or "None")) return;
            foreach (var group in starts.Where(s => s.Object.Type == "Spawn").GroupBy(x => x.Object.Spawn))
            {
                if (group.Count() != 1 || keyCities.Any(k => k.Type == "City" && k.Owner == group.Key)) continue;
                var start = group.Single();
                if (start.Object.IsKeyObject.HasValue) continue;
                start.Object.IsKeyObject = true;
                changes.Add(new("Capital", start.Path + ".isKeyObject", start.Zone.Name, $"{group.Key} · true", true));
            }
        }
    }

    // A reference template is optional. Only restore full lists from zones with identical
    // budgets, ordered pools, town layouts and ordered limit references. Never combine
    // incompatible economies, take a partial list or overwrite a local definition.
    private static void RestoreMatchingLimits(RmgTemplate map, RmgTemplate donor, HashSet<string> missing,
        List<TemplateChange> changes)
    {
        if (donor.ContentCountLimits is not { Count: > 0 } definitions || donor.Variants is not { Count: > 0 }) return;
        var source = definitions.OfType<ContentCountLimit>().ToLookup(x => x.Name, StringComparer.Ordinal);
        var examples = donor.Variants.OfType<Variant>().SelectMany(v => v.Zones ?? []).OfType<Zone>().ToArray();
        var wanted = new SortedSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < (map.Variants?.Count ?? 0); i++)
        {
            var zones = map.Variants![i].Zones ?? [];
            for (int j = 0; j < zones.Count; j++)
            {
                var zone = zones[j];
                if (zone.ContentCountLimits is not { Count: > 1 } ids) continue;
                var needed = ids.Where((_, k) => missing.Contains($"variants[{i}].zones[{j}].contentCountLimits[{k}]")).ToArray();
                if (needed.Length == 0) continue;
                if (needed.Length != ids.Count || !examples.Any(other => IsSameEconomy(zone, other))) return;
                wanted.UnionWith(needed);
            }
        }
        if (wanted.Count == 0 || wanted.Any(id => source[id].Count() != 1 || source[id].First().Limits is not { Count: > 0 }
            || map.ContentCountLimits?.Any(c => c.Name == id) == true)) return;
        map.ContentCountLimits ??= [];
        foreach (var id in wanted)
        {
            var definition = source[id].First();
            map.ContentCountLimits.Add(JsonSerializer.Deserialize<ContentCountLimit>(
                JsonSerializer.Serialize(definition, JsonExport.Options), JsonExport.Options)!);
            changes.Add(new("RelatedLimits", $"contentCountLimits[{map.ContentCountLimits.Count - 1}]", donor.Name, id, true));
        }

        static bool IsSameEconomy(Zone a, Zone b) =>
            a.GuardedContentValue is > 0 && a.GuardedContentValue == b.GuardedContentValue
            && a.UnguardedContentValue == b.UnguardedContentValue
            && a.GuardedContentValuePerArea == b.GuardedContentValuePerArea
            && a.UnguardedContentValuePerArea == b.UnguardedContentValuePerArea
            && a.ResourcesValue == b.ResourcesValue && a.ResourcesValuePerArea == b.ResourcesValuePerArea
            && a.GuardCutoffValue == b.GuardCutoffValue
            && a.GuardedContentPool is { Count: > 0 } && a.GuardedContentPool.SequenceEqual(b.GuardedContentPool ?? [])
            && a.UnguardedContentPool is { Count: > 0 } && a.UnguardedContentPool.SequenceEqual(b.UnguardedContentPool ?? [])
            && (a.ResourcesContentPool ?? []).SequenceEqual(b.ResourcesContentPool ?? [])
            && a.ContentCountLimits!.SequenceEqual(b.ContentCountLimits ?? [])
            && a.MainObjects is { Count: > 0 } && a.MainObjects.Select(o => (o.Type, o.Placement))
                .SequenceEqual((b.MainObjects ?? []).Select(o => (o?.Type, o?.Placement)));
    }

    private static void FixReferences(Zone zone, string path, HashSet<string> missing, HashSet<string> limits,
        TemplateReferenceCatalog catalog, RepairOptions options, List<TemplateChange> changes)
    {
        if (options.Content && zone is { Name: "Center", MainObjects.Count: 1, ZoneBiome.Type: "MatchMainObject" }
            && zone.ZoneBiome.Args is ["0"] && zone.MainObjects[0].Type is null
            && JsonSerializer.Serialize(zone.MainObjects[0], JsonExport.Options) == "{}")
        {
            zone.MainObjects[0].Type = "City";
            changes.Add(new("TownType", path + ".mainObjects[0].type", "{}", "City", true));
        }
        // Only repair proven unresolved IDs. Local definitions and partial catalogs win
        // over all guesses, even if an identifier looks like a known spelling mistake.
        for (int i = 0; i < (zone.ContentCountLimits?.Count ?? 0); i++)
        {
            string target = $"{path}.contentCountLimits[{i}]";
            if (!missing.Contains(target)) continue;
            string id = zone.ContentCountLimits![i];
            string? substitute = id switch
            {
                "content_limits_spaws" => "content_limits_spawns",
                "content_limits_supertreasures" when options.Content => "content_limits_treasures",
                _ => null
            };
            if (substitute == null || !limits.Contains(substitute) || zone.ContentCountLimits.Contains(substitute)) continue;
            zone.ContentCountLimits[i] = substitute;
            changes.Add(new("Limit", target, id, substitute, id == "content_limits_supertreasures"));
        }
        if (!options.Content || catalog.Pools == null) return;
        // Never mix pool generations or silently choose the first available number.
        const string prefix = "content_pool_template_jebus_outcast_pools_";
        string guarded = prefix + "guarded_start_zone", unguarded = prefix + "unguarded_start_zone";
        if (zone.GuardedContentPool is not [var g] || g != guarded ||
            zone.UnguardedContentPool is not [var u] || u != unguarded ||
            !missing.Contains(path + ".guardedContentPool[0]") || !missing.Contains(path + ".unguardedContentPool[0]")) return;
        string suffix = "_" + options.PoolVariant;
        if (!catalog.Pools.Contains(g + suffix) || !catalog.Pools.Contains(u + suffix)) return;
        zone.GuardedContentPool[0] = g + suffix;
        zone.UnguardedContentPool[0] = u + suffix;
        changes.Add(new("Pool", path + ".guardedContentPool[0]", g, g + suffix, true));
        changes.Add(new("Pool", path + ".unguardedContentPool[0]", u, u + suffix, true));
    }

    private static void FixAnchors(RmgTemplate map, Zone zone, string path, List<TemplateChange> changes)
    {
        if (map.MandatoryContent == null || zone.MandatoryContent == null) return;
        var remove = new HashSet<ContentPlacementRule>();
        for (int i = 0; i < zone.MandatoryContent.Count; i++)
        {
            string name = zone.MandatoryContent[i];
            var group = map.MandatoryContent.FirstOrDefault(g => g.Name == name);
            if (group?.Content == null) continue;
            for (int j = 0; j < group.Content.Count; j++)
            {
                var item = group.Content[j];
                if (item.Rules == null || !item.Rules.Any(r => r is { Type: "Road" or "Crossroads" } ||
                    r is { Type: "MainObject", Args.Count: 1 } && int.TryParse(r.Args[0], out int a) && a >= 0 && a < zone.MainObjects?.Count)) continue;
                for (int k = 0; k < item.Rules.Count; k++)
                {
                    var rule = item.Rules[k];
                    if (rule == null || rule.Extra is { Count: > 0 } || !MandatoryPlacementEdits.MissingObject(zone, rule)) continue;
                    remove.Add(rule);
                    changes.Add(new("Anchor", $"{path}.mandatoryContent[{i}] · {name}.content[{j}].rules[{k}]",
                        $"{item.Sid} · MainObject {rule.Args![0]}", "—"));
                }
            }
        }
        // The edit planner keeps shared groups intact for the other zones and variants.
        if (remove.Count == 0) return;
        MandatoryPlacementEdits.Prepare(map, [zone], (_, rule) => remove.Contains(rule) ? new(true, null) : default)();
    }
}
