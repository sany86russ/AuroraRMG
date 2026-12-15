using System.Text.Json;
using Olden_Era___Template_Editor.Models;
using Olden_Era___Template_Editor.Services;
using Olden_Era___Template_Editor.Services.Analysis;
using Olden_Era___Template_Editor.Services.Generation;
using OldenEraTemplateEditor.Models;

namespace Olden_Era___Template_Editor.Tests;

public class RoutePlanningTests
{
    private static GeneratorSettings Settings(MapTopology topology = MapTopology.Default) => new()
    {
        Seed = 1729, PlayerCount = 4, MapSize = 192, Topology = topology,
        ProfileOptions = GenerationProfileOptions.CurrentDefaults()
    };

    [Theory]
    [InlineData(MapTopology.Default)]
    [InlineData(MapTopology.Chain)]
    [InlineData(MapTopology.Lanes)]
    [InlineData(MapTopology.Random)]
    [InlineData(MapTopology.Balanced)]
    [InlineData(MapTopology.SharedWeb)]
    [InlineData(MapTopology.HubAndSpoke)]
    public void ShortcutsAndRepairsRespectSelectedPaceAndTopology(MapTopology topology)
    {
        foreach (int depth in new[] { 1, 2, 3 })
        foreach (int seed in new[] { 0, 7, 42, -1601 })
        {
            var s = Settings(topology);
            s.Seed = seed;
            s.ProfileOptions.Tempo = depth == 1 ? MapTempo.Balanced : MapTempo.Exploration;
            s.MinNeutralZonesBetweenPlayers = depth == 3 ? 3 : 0;
            s.RandomPortals = true;
            s.GenerateRoads = seed % 2 == 0;
            s.ZoneCfg.Advanced = new() { Enabled = true, NeutralHighNoCastleCount = 1 };
            string before = JsonSerializer.Serialize(s, SettingsSnapshotMapper.SnapshotOptions);
            var map = TemplateGenerator.Generate(s, out var layout);
            Assert.Equal(topology, layout);
            Assert.Equal(before, JsonSerializer.Serialize(s, SettingsSnapshotMapper.SnapshotOptions));
            var v = Assert.Single(map.Variants!);
            Assert.InRange(v.Zones!.Count, 5, 48);
            Assert.Equal(360.0 / v.Zones.Count, v.Orientation!.RandomAngleStep);
            Assert.DoesNotContain(TemplateCompatibilityValidator.Validate(map), issue => issue.Severity == TemplateIssueSeverity.Error);
            var players = TemplateBalanceReport.Analyze(map).Players;
            Assert.Equal(4, players.Count);
            Assert.All(players, p => Assert.True(p.NearestOpponentHops > depth, $"{topology} depth {depth}, seed {seed}, {p}"));
            Assert.All(v.Zones, z =>
            {
                if (!s.GenerateRoads) Assert.Empty(z.Roads ?? []);
                foreach (var road in z.Roads ?? [])
                    Assert.False(road.From!.Type == road.To!.Type && road.From.Args!.SequenceEqual(road.To.Args!));
            });
            if (!s.GenerateRoads) Assert.DoesNotContain(v.Connections!, c => c.Road == true);
            Assert.Equal(JsonSerializer.Serialize(map, JsonExport.Options), JsonSerializer.Serialize(TemplateGenerator.Generate(s), JsonExport.Options));
        }
    }

    [Fact]
    public void CombinedPortalsCannotBypassBuffer()
    {
        var s = Settings();
        s.MinNeutralZonesBetweenPlayers = 2;
        var variant = new Variant
        {
            Zones = [new() { Name = "A", MainObjects = [new() { Type = "Spawn", Spawn = "Player1" }] },
                new() { Name = "B", MainObjects = [new() { Type = "Spawn", Spawn = "Player2" }] },
                new() { Name = "C" }],
            Connections = [new() { ConnectionType = "Portal", From = "A", To = "C" },
                new() { ConnectionType = "Portal", From = "C", To = "B" }]
        };
        RoutePlan.FilterPortals(variant, s, AlliancePlan.Resolve(2, new()));
        Assert.Equal("A", Assert.Single(variant.Connections).From);
    }

    [Fact]
    public void QuickGenerationSizesForEffectiveGraphIncludingTeamBuffers()
    {
        foreach (var type in Enum.GetValues<QuickGameType>())
        foreach (int seed in new[] { 1, 2, 17, 100 })
        {
            var profile = GenerationProfileOptions.CurrentDefaults();
            profile.Tempo = MapTempo.Exploration;
            if (type == QuickGameType.Team) profile.Alliances.Layout = AllianceLayout.TeamLanes;
            var input = RandomTemplateBuilder.Build(new() { Seed = seed, GameType = type, PlayerCount = 8,
                Scale = QuickMapScale.Small, Length = QuickGameLength.Short, ProfileOptions = profile, Portals = true });
            var map = TemplateGenerator.Generate(input);
            var v = Assert.Single(map.Variants!);
            Assert.True(input.MapSize * input.MapSize >= v.Zones!.Count * 1024);
            Assert.DoesNotContain(TemplateCompatibilityValidator.Validate(map), issue => issue.Severity == TemplateIssueSeverity.Error);
            if (type == QuickGameType.Lanes)
            {
                Assert.Equal(25, v.Zones.Count);
                for (int i = 0; i < 8; i++)
                    Assert.Equal(3, v.Connections!.Count(c => c.Name?.StartsWith($"Lane{i}-") == true));
            }
            if (type == QuickGameType.Solo) Assert.Single(v.Zones.SelectMany(z => z.MainObjects ?? []), o => o.HoldCityWinCon == true);
        }
    }

    [Fact]
    public void AddingPrivateApproachesDoesNotCreateAdditionalTowns()
    {
        var s = Settings(MapTopology.SharedWeb);
        s.ProfileOptions.Tempo = MapTempo.Exploration;
        s.ZoneCfg.NeutralZoneCount = 1;
        s.ZoneCfg.NeutralZoneCastles = 2;
        var map = TemplateGenerator.Generate(s);
        Assert.Equal(9, map.Variants![0].Zones!.Count);
        Assert.Equal(2, TemplateContentSummary.Analyze(map).NeutralTowns);
        Assert.Equal(1, s.ZoneCfg.NeutralZoneCount);
        Assert.Equal(0, s.ZoneCfg.Advanced.NeutralLowNoCastleCount);
    }

    [Theory]
    [InlineData(2, QuickGameLength.Short)]
    [InlineData(4, QuickGameLength.Medium)]
    [InlineData(8, QuickGameLength.Long)]
    public void QuickLanesWithEqualStartsHaveEqualAccessToTowns(int players, QuickGameLength length)
    {
        foreach (bool strong in new[] { true, false })
        {
            var input = RandomTemplateBuilder.Build(new() { Seed = 1729, PlayerCount = players, GameType = QuickGameType.Lanes,
                ProfileOptions = GenerationProfileOptions.CurrentDefaults(), Length = length, StrongNeutrals = strong });
            var map = TemplateGenerator.Generate(input);
            var report = TemplateBalanceReport.Analyze(map);
            Assert.Equal(players, report.Players.Count);
            Assert.All(report.Players, p => Assert.Equal(2, p.CastleHops));
            Assert.Single(report.Players.Select(p => p.ClosestCastleGuardBudget).Distinct());
        }
    }

    [Fact]
    public void HoldCityUsesFinalRoutesIncludingPortals()
    {
        foreach (var layout in new[] { MapTopology.Random, MapTopology.Balanced, MapTopology.Chain })
        foreach (var seed in new[] { 1, 3, 5, 17 })
        {
            var s = Settings(layout);
            s.Seed = seed;
            s.RandomPortals = true;
            s.GameEndConditions.CityHold = true;
            s.ZoneCfg.NeutralZoneCount = 10;
            s.ZoneCfg.NeutralZoneCastles = 0;
            var map = TemplateGenerator.Generate(s);
            var v = map.Variants![0];
            var held = Assert.Single(v.Zones!, z => z.MainObjects!.Any(o => o.HoldCityWinCon == true));
            var starts = v.Zones!.Where(z => z.Name.StartsWith("Spawn-")).ToArray();
            int Distance(string name)
            {
                var visited = new HashSet<string> { name };
                for (int steps = 0; steps <= v.Zones!.Count; steps++)
                {
                    if (starts.Any(z => visited.Contains(z.Name))) return steps;
                    var reached = v.Connections!.Where(c => ConnectionRules.AllowsTravel(c) && (visited.Contains(c.From) || visited.Contains(c.To)))
                        .SelectMany(c => new[] { c.From, c.To }).ToArray();
                    visited.UnionWith(reached);
                }
                throw new InvalidOperationException("No route to a player.");
            }
            Assert.Equal(v.Zones!.Max(z => Distance(z.Name)), Distance(held.Name));
        }
    }

    [Fact]
    public void NeutralCapRetainsOriginalTownsAndDensityHasOneBaseline()
    {
        var s = Settings();
        s.ZoneCfg.Advanced = new() { Enabled = true, NeutralHighCastleCount = 2, NeutralLowNoCastleCount = 2 };
        s.ZoneCfg.NeutralZoneCastles = 2;
        s.ProfileOptions.MaximumTownsPerZone = 1;
        var map = TemplateGenerator.Generate(s);
        var zones = map.Variants![0].Zones!;
        Assert.All(zones.Where(z => z.Name is "Neutral-E" or "Neutral-F"), z => Assert.Empty(z.MainObjects!));
        Assert.All(zones.Where(z => z.Name is "Neutral-G" or "Neutral-H"),
            z => Assert.Equal("rich_buildings_construction", Assert.Single(z.MainObjects!).BuildingsConstructionSid));
        s.ProfileOptions.AlgorithmVersion = GenerationProfileOptions.PreviousAlgorithm;
        var previous = TemplateGenerator.Generate(s);
        var oldStart = previous.Variants![0].Zones!.First(z => z.Name == "Spawn-A");
        Assert.InRange(zones.First(z => z.Name == "Spawn-A").ResourcesValue!.Value, 2 * oldStart.ResourcesValue!.Value, 2 * oldStart.ResourcesValue.Value + 1);
    }

    [Fact]
    public void OutOfRangeBudgetsCannotWrapToEmptyZones()
    {
        var s = Settings();
        s.ZoneCfg.ResourceDensityPercent = int.MaxValue;
        Assert.Throws<ArgumentOutOfRangeException>(() => TemplateGenerator.Generate(s));
        s.ZoneCfg.ResourceDensityPercent = 100;
        s.ZoneCfg.BorderGuardStrengthPercent = -1;
        Assert.Throws<ArgumentException>(() => TemplateGenerator.Generate(s));
        s.ZoneCfg.BorderGuardStrengthPercent = 0;
        s.ZoneCfg.NeutralZoneCastles = 5;
        Assert.Throws<ArgumentException>(() => TemplateGenerator.Generate(s));
    }

    [Fact]
    public void SizingCountsExtraSharedTownsAndNeverPacksMoreThanEightPerZone()
    {
        var s = Settings();
        s.ProfileOptions.Alliances = new() { Enabled = true, Preset = "2v2", Layout = AllianceLayout.TeamRegions };
        s.ProfileOptions.Symmetry = MapSymmetry.Teams;
        s.GameEndConditions.CityHold = true;
        s.ProfileOptions.NeutralTownCount = 2;
        s.ProfileOptions.MaximumTownsPerZone = 1;
        var prepared = GenerationProfileApplier.Prepare(s, out var plan);
        int count = RoutePlan.TeamZoneCount(prepared, plan, prepared.PlayerCount + prepared.ZoneCfg.NeutralZoneCount);
        var zones = TemplateGenerator.Generate(s).Variants![0].Zones!;
        Assert.Equal(count, zones.Count);
        Assert.Equal(2, zones.Count(z => z.GeneratorAllianceKey == "contested"));
        Assert.Equal(zones.Count, zones.Select(z => z.GeneratorPosition).Distinct().Count());
        s = Settings(MapTopology.HubAndSpoke);
        s.ZoneCfg.NeutralZoneCount = 0;
        s.ProfileOptions.NeutralTownCount = 9;
        Assert.Throws<ArgumentException>(() => TemplateGenerator.Generate(s));
    }

    [Fact]
    public void TournamentQuickSettingsAreReopenableWithPairedTiers()
    {
        for (int seed = 0; seed < 16; seed++)
        {
            var input = RandomTemplateBuilder.Build(new() { Seed = seed, GameType = QuickGameType.Duel,
                VictoryCondition = "win_condition_6", ProfileOptions = GenerationProfileOptions.CurrentDefaults() });
            var tiers = input.ZoneCfg.Advanced;
            Assert.All(new[] { tiers.NeutralHighNoCastleCount, tiers.NeutralHighCastleCount, tiers.NeutralLowNoCastleCount,
                tiers.NeutralLowCastleCount, tiers.NeutralMediumCastleCount, tiers.NeutralMediumNoCastleCount }, count => Assert.Equal(0, count % 2));
            Assert.All(TemplateBalanceReport.Analyze(TemplateGenerator.Generate(input)).Players, p => Assert.Equal(0, p.NearestOpponentHops));
        }
    }

    [Fact]
    public void HubRespectsCustomGuardRandomizationAndEveryCooperativeSizeIsSelectable()
    {
        var s = Settings(MapTopology.HubAndSpoke);
        s.ZoneCfg.Advanced = new() { Enabled = true, GuardRandomization = .23 };
        var v = Assert.Single(TemplateGenerator.Generate(s).Variants!);
        Assert.All(v.Zones!, z => Assert.Equal(.23, z.GuardRandomization));
        Assert.All(PatchPresets.Cooperative, preset => Assert.Contains(preset.Settings.MapSize, KnownValues.MapSizes));
    }

    [Fact]
    public void CapacityIncludesHiddenHubsAndDoesNotTruncateLargeTiers()
    {
        var s = Settings(MapTopology.HubAndSpoke);
        s.ZoneCfg.Advanced = new() { Enabled = true, NeutralLowNoCastleCount = 43 };
        Assert.Equal(48, TemplateGenerator.Generate(s).Variants![0].Zones!.Count);
        s.ZoneCfg.Advanced.NeutralLowNoCastleCount++;
        Assert.Throws<ArgumentException>(() => TemplateGenerator.Generate(s));
        s.PlayerCount = 2;
        s.TournamentRules.Enabled = true;
        Assert.Equal(48, TemplateGenerator.Generate(s).Variants![0].Zones!.Count);
        s.ZoneCfg.Advanced.NeutralLowNoCastleCount++;
        Assert.Throws<ArgumentException>(() => TemplateGenerator.Generate(s));
    }

    [Fact]
    public void OldFilesRetainPreviousAlgorithmAndUnrecognizedVersionsAreNotMislabelled()
    {
        var s = Settings(MapTopology.Lanes);
        s.ProfileOptions = JsonSerializer.Deserialize<GenerationProfileOptions>("{}")!;
        Assert.Equal(GenerationProfileOptions.PreviousAlgorithm, s.ProfileOptions.AlgorithmVersion);
        s.ProfileOptions.AlgorithmVersion = "future-99";
        Assert.Throws<NotSupportedException>(() => TemplateGenerator.Generate(s));
        Assert.Throws<ArgumentException>(() => AlliancePlan.Resolve(2, new() { Enabled = true, Preset = "2147483647v1" }));
    }
}
