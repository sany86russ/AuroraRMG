using Olden_Era___Template_Editor.Models;
using Olden_Era___Template_Editor.Services.Generation;
using OldenEraTemplateEditor.Models;

namespace Olden_Era___Template_Editor.Services;

public static partial class TemplateGenerator
{
    // Build the selected topology first. Extra portals must never be its only connecting edges.
    private static Variant BuildPlannedVariant(GeneratorSettings settings, List<string> players,
        List<NeutralZonePlan> neutrals, GenerationTuning tuning, bool hold, AlliancePlan teams)
    {
        if (settings.TournamentRules.Enabled || settings.GameEndConditions.VictoryCondition == "win_condition_6")
            return BuildVariant(settings, players, neutrals, tuning);

        bool preserveRoutes = !teams.Enabled || settings.ProfileOptions.Alliances.Layout == AllianceLayout.ExistingTopology;
        int length = preserveRoutes ? RoutePlan.ApproachLength(settings) : 0;
        int reserved = players.Count * length;
        var inner = reserved == 0 ? neutrals : neutrals.Skip(reserved).ToList();
        bool portals = settings.RandomPortals;
        // Only the private copy made by Prepare reaches this point.
        settings.RandomPortals = false;
        Variant variant;
        try
        {
            variant = BuildVariant(settings, players, inner, tuning, hubIsHoldCity: hold && settings.Topology == MapTopology.HubAndSpoke);
        }
        finally { settings.RandomPortals = portals; }

        var zones = variant.Zones!;
        var edges = variant.Connections!;
        var starts = players.Select(p => $"Spawn-{p}").ToHashSet(StringComparer.Ordinal);
        if (preserveRoutes && settings.NoDirectPlayerConnections)
        {
            // Previous builders can repair a disconnected component by linking players. Reconnect
            // through neutral territory before extending approaches, even on maps without roads.
            edges.RemoveAll(e => starts.Contains(e.From) && starts.Contains(e.To) && ConnectionRules.AllowsTravel(e));
            EnsureGraphConnected(players, zones, edges, tuning);
        }
        if (reserved > 0)
        {
            var gateways = new Dictionary<string, string>(StringComparer.Ordinal);
            var originalEdges = edges.ToArray();
            for (int p = 0; p < players.Count; p++)
            {
                string start = $"Spawn-{players[p]}";
                string previous = start;
                for (int level = 0; level < length; level++)
                {
                    var slot = neutrals[level * players.Count + p];
                    var approach = BuildNeutralZone(slot, [], settings.ZoneCfg.Advanced.NeutralZoneSize,
                        settings.SpawnRemoteFootholds, settings.GenerateRoads, tuning);
                    zones.Add(approach);
                    edges.Add(new()
                    {
                        From = previous, To = approach.Name, Name = $"Approach-{slot.Letter}",
                        ConnectionType = "Direct", GuardZone = previous, GuardEscape = false, SimTurnSquad = true,
                        GuardValue = ScaleBorderGuardValue(15000 + (int)slot.Quality * 5000, tuning),
                        GuardWeeklyIncrement = .15, GuardMatchGroup = $"approach_guard_{slot.Letter}"
                    });
                    previous = approach.Name;
                }
                gateways.Add(start, previous);
            }
            foreach (var edge in originalEdges)
            {
                edge.From = gateways.GetValueOrDefault(edge.From, edge.From);
                edge.To = gateways.GetValueOrDefault(edge.To, edge.To);
                if (edge.GuardZone is { } guard) edge.GuardZone = gateways.GetValueOrDefault(guard, guard);
            }
            variant.Orientation!.RandomAngleStep = 360.0 / zones.Count;
        }

        if (portals)
        {
            var letters = players.Concat(neutrals.Select(z => z.Letter)).ToList();
            edges.AddRange(BuildRandomPortalConnections(players, letters, tuning, settings.MaxPortalConnections));
            if (!teams.Enabled) RoutePlan.FilterPortals(variant, settings, teams);
        }

        if (hold && settings.Topology != MapTopology.HubAndSpoke)
        {
            // Lanes have a designated central arena. Otherwise rank the actual paths, including
            // accepted portals, instead of guessing distances from a ring of the same size.
            string target = settings.Topology == MapTopology.Lanes
                ? BuildLanePlan(players, neutrals).Arena : SelectHoldCity(variant, players, neutrals);
            int index = zones.FindIndex(z => z.Name == $"Neutral-{target}");
            int slot = neutrals.FindIndex(z => z.Letter == target);
            var plan = neutrals[slot];
            if (plan.CastleCount == 0) neutrals[slot] = plan = plan with { CastleCount = 1 };
            var city = BuildNeutralZone(plan, [], settings.ZoneCfg.Advanced.NeutralZoneSize,
                settings.SpawnRemoteFootholds, settings.GenerateRoads, tuning, isHoldCity: true);
            city.GeneratorRing = zones[index].GeneratorRing;
            city.GeneratorPosition = zones[index].GeneratorPosition;
            zones[index] = city;
        }
        if (preserveRoutes && settings.Topology == MapTopology.SharedWeb)
            PlaceSharedWeb(zones, players, neutrals, length);
        return variant;
    }

    // The shared-web builder emits the inner ring in traversal order, then starts. Private
    // approaches are added later and occupy evenly spaced points along their player's spoke.
    private static void PlaceSharedWeb(List<Zone> zones, List<string> players, List<NeutralZonePlan> neutrals, int length)
    {
        var index = zones.ToDictionary(z => z.Name, StringComparer.Ordinal);
        int core = neutrals.Count - players.Count * length;
        if (core < 1) return;
        static (double, double) Point(double angle, double radius) =>
            (.5 + radius * Math.Cos(angle), .5 + radius * Math.Sin(angle));
        const double outer = .42;
        double inner = core == 1 ? 0 : .22;
        for (int i = 0; i < core; i++)
            zones[i].GeneratorPosition = Point((i - .5) * Math.Tau / core - Math.PI / 2, inner);
        for (int p = 0; p < players.Count; p++)
        {
            double angle = p * Math.Tau / players.Count - Math.PI / 2;
            index[$"Spawn-{players[p]}"].GeneratorPosition = Point(angle, outer);
            for (int level = 1; level <= length; level++)
            {
                string letter = neutrals[(level - 1) * players.Count + p].Letter;
                index[$"Neutral-{letter}"].GeneratorPosition = Point(angle, outer - (outer - inner) * level / (length + 1));
            }
        }
    }

    private static string SelectHoldCity(Variant variant, List<string> players, List<NeutralZonePlan> neutrals)
    {
        var adjacency = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var letter in players.Concat(neutrals.Select(n => n.Letter))) adjacency.Add(letter, []);
        foreach (var edge in variant.Connections!.Where(ConnectionRules.AllowsTravel))
        {
            string a = edge.From[(edge.From.IndexOf('-') + 1)..];
            string b = edge.To[(edge.To.IndexOf('-') + 1)..];
            adjacency[a].Add(b);
            adjacency[b].Add(a);
        }
        return PickHoldCityNeutralLetter(neutrals, players, adjacency)
            ?? throw new ArgumentException("City hold requires at least one neutral zone.");
    }
}
