using System.Text.Json;
using OldenEraTemplateEditor.Models;

namespace Olden_Era___Template_Editor.Services.Analysis;

internal static partial class TemplateRepair
{
    private static void FixOrientation(Variant variant, string path, List<TemplateChange> changes)
    {
        if (variant.Orientation is not { ZeroAngleZone: "Spawn-A", BaseAngleMin: 0, BaseAngleMax: 0,
            RandomAngleAmplitude: 0, RandomAngleStep: 0 } orientation || variant.Zones!.Any(z => z.Name == "Spawn-A")) return;
        var player = variant.Zones!.Where(z => z.MainObjects?.Any(o => o is { Type: "Spawn", Spawn: "Player1" }) == true).ToArray();
        if (player.Length != 1) return;
        orientation.ZeroAngleZone = player[0].Name;
        changes.Add(new("Orientation", path + ".orientation.zeroAngleZone", "Spawn-A", player[0].Name));
    }

    private static void FixLinks(Variant variant, string path, List<TemplateChange> changes)
    {
        var links = variant.Connections ?? [];
        var zones = variant.Zones!.ToDictionary(z => z.Name, StringComparer.Ordinal);
        var names = links.Select(c => c.Name).OfType<string>().ToHashSet(StringComparer.Ordinal);
        foreach (var group in links.Where(c => !string.IsNullOrWhiteSpace(c.Name)).GroupBy(c => c.Name!, StringComparer.Ordinal))
        {
            if (group.Count() < 2) continue;
            var first = group.First();
            string original = JsonSerializer.Serialize(first, JsonExport.Options);
            if (group.Skip(1).All(c => JsonSerializer.Serialize(c, JsonExport.Options) == original))
            {
                changes.Add(new("DuplicateLink", path + ".connections", $"{group.Key} × {group.Count()}", group.Key));
                foreach (var copy in group.Skip(1)) links.Remove(copy);
                continue;
            }
            // Require both endpoint zones to already use the same unambiguous canonical
            // name. Do not rename a shared identifier purely because of string similarity.
            if (group.Count() != 2 || group.Count(c => c.Name == $"{c.From}-{c.To}") != 1) continue;
            var link = group.Single(c => c.Name != $"{c.From}-{c.To}");
            string expected = $"{link.From}-{link.To}";
            if (names.Contains(expected) || !zones.TryGetValue(link.From, out var from)
                || !zones.TryGetValue(link.To, out var to) || !UsesRoad(from, expected) || !UsesRoad(to, expected)) continue;
            changes.Add(new("RenameLink", $"{path}.connections[{links.IndexOf(link)}].name", group.Key, expected));
            link.Name = expected;
            names.Add(expected);
        }

        for (int i = 0; i < variant.Zones!.Count; i++)
        {
            var zone = variant.Zones[i];
            if (zone.Roads is not { Count: > 0 } roads) continue;
            string roadPath = $"{path}.zones[{i}].roads";
            var local = links.Where(c => (c.From == zone.Name || c.To == zone.Name) && !string.IsNullOrWhiteSpace(c.Name))
                .Select(c => c.Name!).ToHashSet(StringComparer.Ordinal);
            var anchors = RoadAnchors(zone).ToList();
            var dangling = anchors.Where(a => !local.Contains(a.Args![0])).ToList();
            var unused = local.Except(anchors.Select(a => a.Args![0]), StringComparer.Ordinal).ToList();
            if (dangling.Count == 1 && unused.Count == 1 && !names.Contains(dangling[0].Args![0]))
            {
                var old = dangling[0].Args![0];
                changes.Add(new("Road", roadPath, old, unused[0]));
                dangling[0].Args![0] = unused[0];
            }
            // A pair of matching road segments through an absent center becomes one
            // continuous road, with both original exits and their endpoint data intact.
            if (zone.MainObjects is { Count: > 0 } || roads.Count != 2 || roads[0].Type != roads[1].Type
                || roads.Any(r => r.Extra is { Count: > 0 } || r.From is not { Type: "MainObject", Args: ["0"], Extra: null }
                    || r.To is not { Type: "Connection", Args: [var target] } || !local.Contains(target))
                || roads[0].To!.Args![0] == roads[1].To!.Args![0]) continue;
            roads[0].From = roads[1].To;
            roads.RemoveAt(1);
            changes.Add(new("Connector", roadPath, zone.Name + " · MainObject 0",
                $"{roads[0].From!.Args![0]} ↔ {roads[0].To!.Args![0]}"));
        }
    }

    private static bool UsesRoad(Zone zone, string name) => RoadAnchors(zone).Any(e => e.Args![0] == name);

    private static IEnumerable<RoadEndpoint> RoadAnchors(Zone zone) =>
        (zone.Roads ?? []).SelectMany(r => new[] { r.From, r.To }).OfType<RoadEndpoint>()
            .Where(e => e is { Type: "Connection", Args.Count: 1 });
}
