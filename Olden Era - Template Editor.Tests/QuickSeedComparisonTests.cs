using System.Text.Json;
using Olden_Era___Template_Editor.Models;
using Olden_Era___Template_Editor.Services;
using Olden_Era___Template_Editor.Services.Analysis;
using Olden_Era___Template_Editor.Services.Generation;

namespace Olden_Era___Template_Editor.Tests;

public class QuickSeedComparisonTests
{
    private static QuickGenerateOptions Input(int seed = 1729) => new()
    {
        Seed = seed, PlayerCount = 4, Scale = QuickMapScale.Medium, Portals = true,
        ProfileOptions = GenerationProfileOptions.CurrentDefaults()
    };

    [Theory]
    [InlineData(1729)]
    [InlineData(-5)]
    [InlineData(int.MaxValue)]
    [InlineData(int.MinValue)]
    public async Task SelectionIsReproducibleAndInputsAreDetached(int seed)
    {
        var input = Input(seed);
        input.ProfileOptions.GameSeed = 789;
        input.ProfileOptions.TemplateSeed = 11;
        string original = JsonSerializer.Serialize(input);
        var task = QuickSeedComparison.CompareAsync(input, null);
        Assert.Equal(original, JsonSerializer.Serialize(input));
        input.PlayerCount = 8;
        input.ProfileOptions.GameSeed = 9999;
        var batch = await task;
        Assert.Empty(batch.Rejected);
        Assert.Equal(16, batch.Choices.Count);
        Assert.Equal(16, batch.Choices.Select(c => new Random(c.Options.Seed).Next()).Distinct().Count());
        var first = Assert.Single(batch.Choices, choice => choice.IsOriginal);
        Assert.Equal(seed, first.Options.Seed);
        Assert.Equal(seed.ToString("X8"), first.Hex);
        Assert.Equal(batch.Choices.Select(c => c.Score).OrderDescending(), batch.Choices.Select(c => c.Score));
        foreach (var choice in batch.Choices)
        {
            Assert.Equal(4, choice.Settings.PlayerCount);
            Assert.Equal(789, choice.Settings.ProfileOptions.GameSeed);
            Assert.Equal(choice.Options.Seed, choice.Settings.ProfileOptions.TemplateSeed);
            var regenerated = TemplateGenerator.Generate(RandomTemplateBuilder.Build(choice.Options));
            Assert.Equal(JsonSerializer.Serialize(choice.Template, JsonExport.Options), JsonSerializer.Serialize(regenerated, JsonExport.Options));
        }
    }

    [Fact]
    public void DefaultNamesIdentifyTheEffectiveModeAndKeepCustomAndLegacyNames()
    {
        var options = Input();
        options.GameType = QuickGameType.Lanes;
        Assert.Equal("Quick Lanes 000006C1", RandomTemplateBuilder.Build(options).TemplateName);
        options.VictoryCondition = "win_condition_6";
        Assert.Equal("Quick Tournament 000006C1", RandomTemplateBuilder.Build(options).TemplateName);
        options.GameType = QuickGameType.Solo;
        Assert.Equal("Quick Solo 000006C1", RandomTemplateBuilder.Build(options).TemplateName);
        options.ProfileOptions.AlgorithmVersion = GenerationProfileOptions.PreviousAlgorithm;
        Assert.Equal("Quick FFA 000006C1", RandomTemplateBuilder.Build(options).TemplateName);
        options.TemplateName = "My Realm";
        Assert.Equal("My Realm", RandomTemplateBuilder.Build(options).TemplateName);
    }

    [Fact]
    public async Task TeamsUseTheLowerScoreAndSoloDoesNotClaimFairness()
    {
        var input = Input();
        input.GameType = QuickGameType.Team;
        input.ProfileOptions.Alliances.Preset = "1v3";
        var teams = await QuickSeedComparison.CompareAsync(input, null);
        Assert.Empty(teams.Rejected);
        Assert.All(teams.Choices, c => Assert.Equal(Math.Min(c.Balance.TeamScore, c.Balance.Score), c.Score));
        Assert.True(teams.Choices.Select(c => c.Topology).Distinct().Count() > 1);
        Assert.All(teams.Choices, c => Assert.True(c.HasSameLayout(teams.Choices[0])));
        input.ProfileOptions.Alliances.Layout = AllianceLayout.ExistingTopology;
        var topology = await QuickSeedComparison.CompareAsync(input, null);
        Assert.Empty(topology.Rejected);
        Assert.Contains(topology.Choices, c => !c.HasSameLayout(topology.Choices[0]));
        Assert.DoesNotContain(topology.Choices, c => c.HasSameLayout(teams.Choices[0]));
        input.GameType = QuickGameType.Solo;
        var solo = await QuickSeedComparison.CompareAsync(input, null);
        Assert.Empty(solo.Rejected);
        Assert.True(solo.Choices[0].IsOriginal);
        Assert.All(solo.Choices, c => Assert.Null(c.Score));
    }

    [Fact]
    public async Task CancellationAndInvalidSettingsDoNotSubstituteMaps()
    {
        var input = Input();
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => QuickSeedComparison.CompareAsync(input, null, cancel.Token));
        input.ProfileOptions.AlgorithmVersion = "unknown";
        var batch = await QuickSeedComparison.CompareAsync(input, null);
        Assert.Empty(batch.Choices);
        Assert.Equal(16, batch.Rejected.Count);
        Assert.Contains("000006C1", batch.Rejected[0]);
        Assert.Contains("unknown", batch.Rejected[0]);
        input = Input();
        var missing = new TemplateReferenceCatalog { IsComplete = true, Pools = new HashSet<string>() };
        var unavailable = await QuickSeedComparison.CompareAsync(input, missing);
        Assert.Empty(unavailable.Choices);
        Assert.Equal(16, unavailable.Rejected.Count);
    }

    [Fact]
    public async Task ComparisonChecksRealOptionsAcrossLayoutsAndVictoryModes()
    {
        foreach (var type in Enum.GetValues<QuickGameType>())
        foreach (var condition in new[] { "win_condition_1", "win_condition_5", "win_condition_6", "win_condition_4" })
        {
            if (type == QuickGameType.Team && condition is "win_condition_4" or "win_condition_6") continue;
            var input = Input(-17);
            input.GameType = type;
            input.PlayerCount = condition is "win_condition_4" or "win_condition_6" ? 2 : 8;
            input.Scale = QuickMapScale.Small;
            input.Chaos = QuickChaos.Wild;
            input.ProfileOptions.Tempo = MapTempo.Exploration;
            input.Water = true;
            input.VictoryCondition = condition;
            var batch = await QuickSeedComparison.CompareAsync(input, null);
            Assert.True(batch.Rejected.Count == 0, $"{type} {condition}: {batch.Rejected.FirstOrDefault()}");
            Assert.All(batch.Choices, c =>
            {
                Assert.True(c.Settings.MapSize * c.Settings.MapSize >= c.Content.ZoneCount * 1024);
                Assert.DoesNotContain(c.Balance.Findings, f => f.Key is "S.Bal.Find.Disconnected" or "S.Bal.Find.GoalMissing");
            });
        }
    }
}
