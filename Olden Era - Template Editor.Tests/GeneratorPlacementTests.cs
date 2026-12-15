using System.Text.Json;
using Olden_Era___Template_Editor.Models;
using Olden_Era___Template_Editor.Services;
using Olden_Era___Template_Editor.Services.Analysis;
using Olden_Era___Template_Editor.Services.Generation;
using OldenEraTemplateEditor.Models;

namespace Olden_Era___Template_Editor.Tests;

public class GeneratorPlacementTests
{
    [Fact]
    public void CitySpawnReferenceNeitherCreatesNorDuplicatesPlayers()
    {
        var map = new RmgTemplate
        {
            Name = "Spawns", SizeX = 128, SizeZ = 128,
            Variants = [new()
            {
                Zones = [
                    new() { Name = "A", MainObjects = [new() { Type = "Spawn", Spawn = "Player1" }] },
                    new() { Name = "B", MainObjects = [new() { Type = "Spawn", Spawn = "Player2" }] },
                    new() { Name = "Center", MainObjects = [] }
                ],
                Connections = [new() { Name = "A-Center", From = "A", To = "Center" },
                    new() { Name = "B-Center", From = "B", To = "Center" }]
            }]
        };
        var zones = map.Variants![0].Zones!;
        zones[2].MainObjects!.Add(new() { Type = "City", Spawn = "Player2" });
        Assert.Empty(ZoneGraphValidator.ValidateSpawns(zones));
        Assert.Empty(TemplateCompatibilityValidator.Validate(map));
        zones[1].MainObjects!.Clear();
        map.SpawnInfos = [new() { Spawn = "Player1" }, new() { Spawn = "Player2" }];
        Assert.Contains(TemplateCompatibilityValidator.Validate(map), issue => issue.Code == "alliance.spawn");
        zones[0].MainObjects!.Clear();
        Assert.NotEmpty(ZoneGraphValidator.ValidateSpawns(zones));
    }

    [Fact]
    public void ReferencedCityDoesNotReceiveTeamSupportOrBypassNeutralTownCaps()
    {
        var settings = new GeneratorSettings { Seed = 7, PlayerCount = 3, ProfileOptions = GenerationProfileOptions.CurrentDefaults() };
        settings.ProfileOptions.Alliances = new()
        {
            Enabled = true, Preset = "1v2", Layout = AllianceLayout.ExistingTopology, SmallerTeamEconomyMultiplier = 2
        };
        var map = TemplateGenerator.Generate(settings);
        var zones = map.Variants![0].Zones!;
        var neutral = new Zone { Name = "Reference", GuardedContentValue = 100, MainObjects = [new() { Type = "City", Spawn = "Player1" }] };
        zones.Add(neutral);
        GenerationProfileApplier.Apply(map, settings);
        Assert.Equal(100, neutral.GuardedContentValue);
        settings.ProfileOptions.MaximumTownsPerZone = 0;
        GenerationProfileApplier.Apply(map, settings);
        Assert.Empty(neutral.MainObjects ?? []);
        Assert.Equal(3, zones.Count(z => z.MainObjects?.Any(KnownValues.IsPlayerStart) == true));
    }

    [Fact]
    public void GenerationUsesFinalObjectSlotsWithoutMutatingUserSettings()
    {
        var settings = new GeneratorSettings { Seed = 7, ProfileOptions = GenerationProfileOptions.CurrentDefaults() };
        settings.ZoneCfg.PlayerZoneCastles = 1;
        settings.PlayerZoneMandatoryContent = [new() { Sid = "mine_gold", Rules = [
            new() { Type = "MainObject", Args = ["1"] }, new() { Type = "MainObject", Args = ["0"] }] }];
        string original = JsonSerializer.Serialize(settings);
        var generated = TemplateGenerator.Generate(settings);
        Assert.DoesNotContain(TemplateCompatibilityValidator.Validate(generated), i => i.Code == "placement.mainObjectTarget");
        Assert.Equal(original, JsonSerializer.Serialize(settings));
        var mines = generated.MandatoryContent!.SelectMany(g => g.Content ?? []).Where(c => c.Sid == "mine_gold").ToArray();
        Assert.NotEmpty(mines);
        Assert.All(mines, mine => Assert.Equal("0", Assert.Single(mine.Rules!).Args![0]));
    }

    [Fact]
    public void StartingCapacityCountsOnlyOwnedTownsAndIgnoresHiddenInputsInSingleHeroMode()
    {
        Assert.Equal(17_179_869_176L, TemplateGenerator.StartingTownGrant(8, int.MaxValue));
        var settings = new GeneratorSettings
        {
            Seed = 7, ProfileOptions = GenerationProfileOptions.CurrentDefaults(), PlayerStartsWithCastles = true,
            HeroSettings = new() { HeroCountMin = 3, HeroCountMax = 12, HeroCountIncrement = 2 }
        };
        settings.ZoneCfg.PlayerZoneCastles = 2;
        Assert.Throws<ArgumentException>(() => TemplateGenerator.Generate(settings));
        settings.PlayerStartsWithCastles = false;
        var normal = TemplateGenerator.Generate(settings).GameRules!;
        Assert.Equal(1, normal.HeroCountMin);
        Assert.Equal(12, normal.HeroCountMax);
        settings.PlayerStartsWithCastles = true;
        settings.HeroSettings.HeroCountMin = 4;
        Assert.Equal(0, TemplateGenerator.Generate(settings).GameRules!.HeroCountMin);
        settings.HeroSettings.HeroCountMax = 1;
        Assert.Throws<ArgumentException>(() => TemplateGenerator.Generate(settings));
        settings.SingleHeroMode = true;
        var solo = TemplateGenerator.Generate(settings).GameRules!;
        Assert.Equal(1, solo.HeroCountMin);
        Assert.Equal(1, solo.HeroCountMax);
        Assert.Equal(1, solo.HeroCountIncrement);
    }
}
