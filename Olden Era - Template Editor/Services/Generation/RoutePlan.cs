using Olden_Era___Template_Editor.Models;
using OldenEraTemplateEditor.Models;

namespace Olden_Era___Template_Editor.Services.Generation;

/// <summary>Plan neutral slots before building the graph. The caller owns a private settings snapshot.</summary>
internal static class RoutePlan
{
    internal static int HubCount(GeneratorSettings s) => s.Topology != MapTopology.HubAndSpoke ? 0
        : s.TournamentRules.Enabled || s.GameEndConditions.VictoryCondition == "win_condition_6" ? 2 : 1;

    // With a shared inner graph the shortest path runs through both private approaches.
    internal static int ApproachLength(GeneratorSettings s) =>
        s.PlayerCount > 1 && s.MinNeutralZonesBetweenPlayers > 1
        && s.Topology is MapTopology.SharedWeb or MapTopology.HubAndSpoke or MapTopology.Balanced or MapTopology.Random
            ? s.MinNeutralZonesBetweenPlayers / 2 : 0;

    public static void Prepare(GeneratorSettings s, AlliancePlan alliance, bool tournament)
    {
        var cfg = s.ZoneCfg;
        var tiers = cfg.Advanced;
        int[] counts = [tiers.NeutralLowNoCastleCount, tiers.NeutralLowCastleCount,
            tiers.NeutralMediumNoCastleCount, tiers.NeutralMediumCastleCount,
            tiers.NeutralHighNoCastleCount, tiers.NeutralHighCastleCount];
        int capacity = TemplateGenerator.ZoneLetters.Length - s.PlayerCount - HubCount(s);
        if (counts.Any(n => n < 0 || n > capacity) || cfg.NeutralZoneCount < 0)
            throw CapacityError();
        int existing = counts.Sum();
        bool useTiers = tiers.Enabled || existing != 0;
        if (!useTiers) existing = cfg.NeutralZoneCount;

        int required = !tournament && s.Topology == MapTopology.SharedWeb ? 1 : 0;
        if (!tournament)
        {
            if (s.GameEndConditions.CityHold || s.GameEndConditions.VictoryCondition == "win_condition_5"
                || s.ProfileOptions.NeutralTownCount > 0 || s.Topology == MapTopology.Lanes)
                required = Math.Max(required, 1 - HubCount(s));

            if ((!alliance.Enabled || s.ProfileOptions.Alliances.Layout == AllianceLayout.ExistingTopology) && s.PlayerCount > 1)
            {
                int pace = s.ProfileOptions.Tempo switch { MapTempo.Balanced => 1, MapTempo.Exploration => 2, _ => 0 };
                int depth = Math.Max(s.MinNeutralZonesBetweenPlayers, Math.Max(pace, s.NoDirectPlayerConnections ? 1 : 0));
                s.MinNeutralZonesBetweenPlayers = depth;
                s.NoDirectPlayerConnections = depth > 0;
                required = Math.Max(required, s.Topology switch
                {
                    MapTopology.Default => s.PlayerCount * depth,
                    MapTopology.Chain => (s.PlayerCount - 1) * depth,
                    MapTopology.Lanes => 1 + s.PlayerCount * (depth / 2),
                    MapTopology.HubAndSpoke => s.PlayerCount * ApproachLength(s),
                    _ when depth > 0 => s.PlayerCount * ApproachLength(s) + 1,
                    _ => 0
                });
            }
        }
        int total = Math.Max(required, existing);
        if (total > capacity) throw CapacityError();
        if (total > existing)
        {
            // A basic configuration's castle count applies to its requested zones only. Expanding
            // a route must not multiply those towns or turn every new approach into a castle.
            if (!useTiers && cfg.NeutralZoneCastles > 0) tiers.NeutralMediumCastleCount = existing;
            else if (!useTiers) tiers.NeutralMediumNoCastleCount = existing;
            tiers.NeutralLowNoCastleCount += total - existing;
        }
        cfg.NeutralZoneCount = total;
    }

    private static ArgumentException CapacityError() =>
        new("The selected layout, hubs and neutral buffers must fit in 48 zones. Reduce zone counts or buffer depth.");

    internal static int TeamZoneCount(GeneratorSettings s, AlliancePlan plan, int total)
    {
        var layout = s.ProfileOptions.Alliances.Layout;
        if (!plan.Enabled || s.TournamentRules.Enabled || s.GameEndConditions.VictoryCondition == "win_condition_6") return total;
        if (layout == AllianceLayout.ExistingTopology)
            return s.NoDirectPlayerConnections ? Math.Max(s.PlayerCount + 1, total) : total;
        bool mirrored = s.ProfileOptions.Symmetry == MapSymmetry.Teams;
        int branches = layout == AllianceLayout.TeamLanes && !mirrored ? s.PlayerCount : plan.Groups.Count;
        bool hold = s.GameEndConditions.CityHold || s.GameEndConditions.VictoryCondition == "win_condition_5";
        int shared = layout == AllianceLayout.TeamRegions && !mirrored && !hold ? 0 : 1;
        int neutral = Math.Max(branches * TeamDepth(s) + shared, total - s.PlayerCount);
        if (mirrored)
        {
            neutral = (neutral - shared + branches - 1) / branches * branches + shared;
            // Full sets of towns belong to the mirrored branches. Leftovers and a required
            // objective use common zones, including extra common slots when one is insufficient.
            int mandatory = hold ? 1 : 0;
            int cap = s.ProfileOptions.MaximumTownsPerZone ?? 8;
            if (cap > 0 && s.ProfileOptions.NeutralTownCount is int desired && desired >= mandatory)
            {
                int reserved = mandatory + (desired - mandatory) % branches;
                neutral += Math.Max(0, (reserved + cap - 1) / cap - shared);
            }
        }
        return s.PlayerCount + neutral;
    }

    internal static int TeamDepth(GeneratorSettings s) => Math.Max(s.MinNeutralZonesBetweenPlayers,
        s.ProfileOptions.Tempo switch { MapTempo.Exploration => 3, MapTempo.Balanced => 2, _ => 1 });

    // A portal is optional. Test the accumulated graph, since two individually safe shortcuts
    // can form a short route together. Special match events are added after this step.
    public static void FilterPortals(Variant variant, GeneratorSettings settings, AlliancePlan plan)
    {
        var edges = variant.Connections!;
        var portals = edges.Where(e => e.ConnectionType == "Portal").ToArray();
        if (portals.Length == 0) return;
        edges.RemoveAll(e => e.ConnectionType == "Portal");
        var graph = variant.Zones!.ToDictionary(z => z.Name, _ => new List<string>(), StringComparer.Ordinal);
        void Link(Connection edge)
        {
            graph[edge.From].Add(edge.To);
            graph[edge.To].Add(edge.From);
        }
        foreach (var edge in edges.Where(ConnectionRules.AllowsTravel)) Link(edge);
        var teams = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var zone in variant.Zones!)
            if (zone.MainObjects?.FirstOrDefault(o => o.Type == "Spawn")?.Spawn is { } player)
                teams.Add(zone.Name, plan.GroupFor(player));
        int depth = Math.Max(settings.NoDirectPlayerConnections ? 1 : 0, settings.MinNeutralZonesBetweenPlayers);
        if (plan.Enabled && settings.ProfileOptions.Alliances.Layout != AllianceLayout.ExistingTopology)
            depth = Math.Max(depth, TeamDepth(settings));
        var pairs = new HashSet<(string, string)>();
        foreach (var portal in portals)
        {
            if (pairs.Contains((portal.To, portal.From)) || !pairs.Add((portal.From, portal.To))) continue;
            Link(portal);
            if (depth > 0 && teams.Keys.Any(TooClose))
            {
                graph[portal.From].RemoveAt(graph[portal.From].Count - 1);
                graph[portal.To].RemoveAt(graph[portal.To].Count - 1);
                continue;
            }
            edges.Add(portal);
        }

        bool TooClose(string start)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal) { start };
            var queue = new Queue<(string Name, int Distance)>();
            queue.Enqueue((start, 0));
            while (queue.TryDequeue(out var current))
                foreach (string next in graph[current.Name])
                {
                    if (!seen.Add(next)) continue;
                    if (teams.TryGetValue(next, out var team) && team != teams[start]) return true;
                    if (current.Distance + 1 < depth) queue.Enqueue((next, current.Distance + 1));
                }
            return false;
        }
    }
}
