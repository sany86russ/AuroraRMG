using System.Collections.Generic;
using System.Linq;
using Olden_Era___Template_Editor.Models;
using Olden_Era___Template_Editor.Services;
using Olden_Era___Template_Editor.Services.Analysis;
using Olden_Era___Template_Editor.Services.Generation;
using OldenEraTemplateEditor.Models;

namespace Olden_Era___Template_Editor.Tests;

public class BalanceReportTests
{
    [Fact]
    public void Analyze_ProximityIsNotAPassage_AndDisconnectedStartsAreNotWellBalanced()
    {
        var template = Template([Spawn("A", "Player1", 500), Spawn("B", "Player2", 500)],
            [new Connection { From = "A", To = "B", ConnectionType = "Proximity" }]);
        var report = TemplateBalanceReport.Analyze(template);
        Assert.Equal(0, report.Score);
        Assert.Contains(report.Findings, f => f.Key == "S.Bal.Find.Disconnected");
        Assert.DoesNotContain(report.Findings, f => f.Key == "S.Bal.Find.WellBalanced");
        template.Variants![0].Connections![0].ConnectionType = "Portal";
        Assert.Equal(100, TemplateBalanceReport.Analyze(template).Score);
    }

    [Fact]
    public void Analyze_TournamentIslands_AreIntentional()
    {
        var settings = RandomTemplateBuilder.Build(new QuickGenerateOptions { Seed = 7, PlayerCount = 2, VictoryCondition = "win_condition_6" });
        var report = TemplateBalanceReport.Analyze(TemplateGenerator.Generate(settings));
        Assert.DoesNotContain(report.Findings, f => f.Key == "S.Bal.Find.Disconnected");
    }

    // ── Hand-built templates: deterministic, language-independent assertions ──────

    private static RmgTemplate Template(List<Zone> zones, List<Connection> connections) =>
        new() { Variants = [new Variant { Zones = zones, Connections = connections }] };

    private static Zone Spawn(string name, string player, int wealth) =>
        new() { Name = name, GuardedContentValue = wealth, MainObjects = [new MainObject { Type = "Spawn", Spawn = player }] };

    private static Zone Neutral(string name, int wealth, bool castle = false) =>
        new()
        {
            Name = name,
            GuardedContentValue = wealth,
            MainObjects = castle ? [new MainObject { Type = "City" }] : null,
        };

    private static Connection Conn(string a, string b) => new() { From = a, To = b };

    [Fact]
    public void Analyze_SymmetricTwoPlayers_ScoresPerfect_AndReportsWellBalanced()
    {
        // P1 — N — P2, both starts identical: nothing to fault.
        var report = TemplateBalanceReport.Analyze(Template(
            [Spawn("P1", "Player1", 500), Spawn("P2", "Player2", 500), Neutral("N", 200)],
            [Conn("P1", "N"), Conn("P2", "N")]));

        Assert.True(report.Applicable);
        Assert.Equal(100, report.Score);
        Assert.Equal(2, report.Players.Count);
        Assert.Contains(report.Findings, f => f.Key == "S.Bal.Find.WellBalanced");
        Assert.DoesNotContain(report.Findings, f => f.Severity == BalanceSeverity.Warning);
    }

    [Fact]
    public void Analyze_LopsidedStart_FlagsThePoorerPlayer_AndLowersScore()
    {
        var report = TemplateBalanceReport.Analyze(Template(
            [Spawn("P1", "Player1", 1000), Spawn("P2", "Player2", 100), Neutral("N", 200)],
            [Conn("P1", "N"), Conn("P2", "N")]));

        Assert.True(report.Applicable);
        Assert.True(report.Score < 100, $"expected an imbalance penalty, got {report.Score}");

        BalanceFinding poor = Assert.Single(report.Findings, f => f.Key == "S.Bal.Find.PoorStart");
        Assert.Equal(BalanceSeverity.Warning, poor.Severity);
        Assert.Equal(2, (int)poor.Args[0]);   // Player2 is the poorer one
        Assert.Equal(90, (int)poor.Args[1]);  // 90% poorer
    }

    [Fact]
    public void Analyze_UnevenCastleAccess_IsFlagged()
    {
        // P1 sits next to the neutral castle (1 hop) while P2 is twice as far (via Mid) — uneven access.
        var report = TemplateBalanceReport.Analyze(Template(
            [Spawn("P1", "Player1", 500), Spawn("P2", "Player2", 500), Neutral("Castle", 300, castle: true), Neutral("Mid", 100)],
            [Conn("P1", "Castle"), Conn("Castle", "Mid"), Conn("Mid", "P2")]));

        Assert.True(report.Applicable);
        Assert.Contains(report.Findings, f => f.Key == "S.Bal.Find.CastleUneven");
        Assert.True(report.Score < 100);
    }

    [Fact]
    public void HoldCityComparesShortestPathAndCheapestGuardPathSeparately()
    {
        var goal = Neutral("Goal", 100, true);
        goal.MainObjects![0].HoldCityWinCon = true;
        var map = Template([Spawn("A", "Player1", 100), Spawn("B", "Player2", 100), goal, Neutral("Detour", 0)],
            [new() { From = "A", To = "Goal", GuardValue = 400 },
             new() { From = "A", To = "Detour", GuardValue = 20 },
             new() { From = "Detour", To = "Goal", GuardValue = 30 },
             new() { From = "B", To = "Goal", GuardValue = 200 },
             new() { From = "A", To = "Goal", ConnectionType = "Proximity" }]);
        var report = TemplateBalanceReport.Analyze(map);
        Assert.All(report.Players, player => Assert.Equal(1, player.ObjectiveHops));
        Assert.Equal(50L, report.Players[0].ObjectiveGuardBudget);
        Assert.Equal(200L, report.Players[1].ObjectiveGuardBudget);
        Assert.Contains(report.Findings, f => f.Key == "S.Bal.Find.GoalUneven");
        Assert.True(report.Score < 100 && report.TeamScore < 100);
        map.Variants![0].Connections = [Conn("A", "B")];
        var broken = TemplateBalanceReport.Analyze(map);
        Assert.Equal(0, broken.Score);
        Assert.Equal(0, broken.TeamScore);
        Assert.Contains(broken.Findings, f => f.Key == "S.Bal.Find.GoalMissing");
    }

    [Fact]
    public void HoldRuleControlsWhetherTheObjectiveIsRequiredOrIgnored()
    {
        var goal = Neutral("Goal", 100, true);
        goal.MainObjects![0].HoldCityWinCon = true;
        var map = Template([Spawn("A", "Player1", 100), Spawn("B", "Player2", 100), goal],
            [Conn("A", "Goal"), Conn("B", "Goal")]);
        map.GameRules = new() { WinConditions = new() { CityHold = false } };
        var disabled = TemplateBalanceReport.Analyze(map);
        Assert.False(disabled.HasHoldObjective);
        Assert.All(disabled.Players, p => Assert.Null(p.ObjectiveHops));
        Assert.Equal(100, disabled.Score);
        map.GameRules.WinConditions.CityHold = true;
        goal.MainObjects[0].HoldCityWinCon = false;
        var missing = TemplateBalanceReport.Analyze(map);
        Assert.True(missing.HasHoldObjective);
        Assert.Contains(missing.Findings, f => f.Key == "S.Bal.Find.GoalMissing");
        Assert.Equal(0, missing.Score);
        Assert.Equal(0, missing.TeamScore);
    }

    [Fact]
    public void OwnedCitiesAndBrokenPortalsDoNotCreateNeutralTargetsOrRoutes()
    {
        var owned = Neutral("C", 100, true);
        owned.MainObjects![0].Owner = "Player1";
        var map = Template([Spawn("A", "Player1", 100), Spawn("B", "Player2", 100), owned],
            [Conn("A", "C"), Conn("B", "C"), new() { From = "A", To = "Gone", ConnectionType = "Portal" },
             new() { From = "B", To = "B", ConnectionType = "Portal" }]);
        var report = TemplateBalanceReport.Analyze(map);
        Assert.Empty(report.Portals);
        Assert.All(report.Players, player => Assert.Null(player.CastleHops));
        Assert.Equal(0, TemplateContentSummary.Analyze(map).CastleZones);
    }

    [Fact]
    public void Analyze_SinglePlayer_IsNotApplicable()
    {
        var report = TemplateBalanceReport.Analyze(Template(
            [Spawn("P1", "Player1", 500), Neutral("N", 200)],
            [Conn("P1", "N")]));

        Assert.False(report.Applicable);
        Assert.Empty(report.Players);
    }

    [Fact]
    public void Analyze_NullOrEmptyTemplate_IsNotApplicable_AndDoesNotThrow()
    {
        Assert.False(TemplateBalanceReport.Analyze(null).Applicable);
        Assert.False(TemplateBalanceReport.Analyze(new RmgTemplate()).Applicable);
    }

    // ── Smoke test over real generated maps ───────────────────────────────────────

    [Fact]
    public void Analyze_GeneratedQuickMaps_ProduceSaneReports()
    {
        foreach (int players in new[] { 2, 4, 6 })
        foreach (QuickMapScale scale in new[] { QuickMapScale.Medium, QuickMapScale.Large })
        for (int seed = 0; seed < 5; seed++)
        {
            GeneratorSettings settings = RandomTemplateBuilder.Build(new QuickGenerateOptions
            {
                Seed = seed * 17 + players, PlayerCount = players, GameType = QuickGameType.FreeForAll,
                Scale = scale, Length = QuickGameLength.Medium, Chaos = QuickChaos.Normal,
            });
            RmgTemplate tpl = TemplateGenerator.Generate(settings);
            BalanceReport report = TemplateBalanceReport.Analyze(tpl);
            string id = $"p={players}/{scale}/seed={seed}";

            Assert.True(report.Applicable, $"{id}: expected an applicable report");
            Assert.InRange(report.Score, 0, 100);
            Assert.Equal(settings.PlayerCount, report.Players.Count);
            Assert.All(report.Players, p =>
            {
                Assert.True(p.StartWealth >= 0, $"{id}: negative start wealth");
                Assert.True(p.NearestOpponentHops >= 1, $"{id}: opponent at {p.NearestOpponentHops} hops");
            });
        }
    }
}
