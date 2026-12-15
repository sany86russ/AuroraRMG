using System.IO.Compression;
using System.Text.Json;
using Olden_Era___Template_Editor.Services;
using Olden_Era___Template_Editor.Services.Analysis;
using Olden_Era___Template_Editor.Services.Export;
using OldenEraTemplateEditor.Models;

namespace Olden_Era___Template_Editor.Tests;

public class TemplateRepairTests
{
    private static readonly TemplateReferenceCatalog Catalog = new() { IsComplete = true, CountLimits = new HashSet<string>() };
    private static readonly RepairOptions All = new(true, true, true, true);
    private static RmgTemplate Map() => new()
    {
        Name = "Review", SizeX = 128, SizeZ = 128,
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

    private static Road RoadTo(string name) => new()
    {
        Type = "Stone", From = new() { Type = "MainObject", Args = ["0"] },
        To = new() { Type = "Connection", Args = [name] }
    };

    [Fact]
    public void RepairsUniqueRoadNamesAndPreservesOriginalAndNativeMarkers()
    {
        var map = Map();
        var v = map.Variants![0];
        v.Connections![0].GuardZone = "CenterMarker";
        v.Connections[0].GuardValue = -5000;
        v.Connections[1].Name = "A-Center";
        v.Zones![1].Roads = [RoadTo("B-Center")];
        v.Zones[2].Roads = [RoadTo("A-Center"), RoadTo("B-Center")];
        string source = JsonSerializer.Serialize(map, JsonExport.Options);
        var plan = TemplateRepair.Analyze(map, Catalog, new());
        Assert.Equal(source, JsonSerializer.Serialize(map, JsonExport.Options));
        Assert.Contains(plan.Changes, c => c.Kind == "RenameLink");
        Assert.Contains(plan.Changes, c => c.Kind == "Connector");
        Assert.Contains(plan.After, i => i.Code == "reference.zone");
        Assert.Contains(plan.After, i => i.Code == "guard.nativeValue" && i.Severity == TemplateIssueSeverity.Information);
        Assert.DoesNotContain(plan.After, i => i.Code == "graph.invalid");
        Assert.Empty(TemplateRepair.Analyze(plan.Template, Catalog, All).Changes);
    }

    [Fact]
    public void AmbiguousExitsAndNonidenticalParallelLinksStayVisible()
    {
        var map = Map();
        var v = map.Variants![0];
        v.Connections!.Add(new() { Name = "A-B", From = "A", To = "B" });
        v.Zones![0].Roads = [RoadTo("missing")];
        Assert.Empty(TemplateRepair.Analyze(map, Catalog, All).Changes);
        v.Connections.Add(new() { Name = "A-B", From = "A", To = "B", GuardValue = 50 });
        Assert.Empty(TemplateRepair.Analyze(map, Catalog, All).Changes);
        v.Connections[3].GuardValue = null;
        var repaired = TemplateRepair.Analyze(map, Catalog, All);
        Assert.Equal("DuplicateLink", Assert.Single(repaired.Changes).Kind);
        Assert.Contains(repaired.After, i => i.Code == "graph.invalid");
        v.Connections.RemoveRange(2, 2);
        Assert.Equal("Road", Assert.Single(TemplateRepair.Analyze(map, Catalog, new()).Changes).Kind);
    }

    [Fact]
    public void GameplayChangesAreIndependentAndRequireUnambiguousTargets()
    {
        var map = Map();
        map.GameRules = new() { HeroCountMin = 2, HeroCountMax = 12,
            WinConditions = new() { LostStartCity = true, LostStartCityDay = 3, CityHold = true, CityHoldDays = 4 } };
        var v = map.Variants![0];
        v.Zones![2].MainObjects = [new() { Type = "City", Placement = "Center" }, new() { Type = "City", Placement = "Uniform" }];
        Assert.Empty(TemplateRepair.Analyze(map, Catalog, new()).Changes);
        var caps = TemplateRepair.Analyze(map, Catalog, new(Capitals: true));
        Assert.Equal(2, caps.Changes.Count);
        Assert.All(caps.Changes, c => Assert.Equal("Capital", c.Kind));
        Assert.Equal(12, caps.Template.GameRules!.HeroCountMax);
        var full = TemplateRepair.Analyze(map, Catalog, All);
        Assert.Empty(full.After);
        Assert.Equal(10, full.Template.GameRules!.HeroCountMax);
        Assert.True(full.Template.Variants![0].Zones![2].MainObjects![0].HoldCityWinCon);
        v.Zones[2].MainObjects![1].Placement = "Center";
        v.Zones[0].MainObjects![0].IsKeyObject = true;
        Assert.Contains(TemplateCompatibilityValidator.Validate(map), i => i.Code == "win.capitalIncomplete");
        Assert.Contains(TemplateRepair.Analyze(map, Catalog, All).After, i => i.Code == "win.cityHoldTarget");
        map.GameRules.HeroCountMin = 11;
        Assert.Equal(12, TemplateRepair.Analyze(map, Catalog, All).Template.GameRules!.HeroCountMax);
    }

    [Fact]
    public void RepairSplitsSharedGroupsAndPreservesObjectsAndOtherVariants()
    {
        var map = Map();
        map.MandatoryContent = [new() { Name = "ore", Content = [new() { Sid = "mine_gold", Rules = [
            new() { Type = "MainObject", Args = ["0"] }, new() { Type = "Road", Weight = 2 }] }] }];
        var first = map.Variants![0];
        first.Zones![2].MandatoryContent = ["ore"];
        var second = TemplateRefactor.CreateEditingCopy(map).Variants![0];
        second.Zones![2].MainObjects = [new() { Type = "City" }];
        map.Variants.Add(second);
        var plan = TemplateRepair.Analyze(map, Catalog, new());
        Assert.Single(plan.Changes);
        Assert.Empty(plan.After);
        string replacement = plan.Template.Variants![0].Zones![2].MandatoryContent![0];
        Assert.NotEqual("ore", replacement);
        Assert.Equal("ore", plan.Template.Variants[1].Zones![2].MandatoryContent![0]);
        Assert.Equal(2, plan.Template.MandatoryContent![0].Content![0].Rules!.Count);
        Assert.Equal("Road", Assert.Single(plan.Template.MandatoryContent[1].Content![0].Rules!).Type);
        Assert.Empty(TemplateRepair.Analyze(plan.Template, Catalog, All).Changes);
    }

    [Fact]
    public async Task BatchKeepsOnlyProvenSupersetsRejectsConflictsAndRechecksSource()
    {
        string folder = Directory.CreateTempSubdirectory("Aurora-repair-").FullName;
        try
        {
            string input = Path.Combine(folder, "Repeated.rmg.json");
            string bad = Path.Combine(folder, "Different.rmg.json");
            string nested = Path.Combine(folder, "Nested.rmg.json");
            string output = Path.Combine(folder, "result.zip");
            const string blocks = """
                "zoneLayouts":[{"name":"base"}],
                "mandatoryContent":[{"name":"one","content":[]},{"name":"two","content":[]}],
                "zoneLayouts":[{"name":"base"}],
                "mandatoryContent":[{"name":"one","content":[]}],
                "unknownFutureSetting":{"keep":[1,false]},
                """;
            string json = "{" + blocks + JsonSerializer.Serialize(Map(), JsonExport.Options)[1..];
            File.WriteAllText(input, json);
            File.WriteAllText(bad, json.Replace("\"one\",\"content\":[]}]", "\"one\",\"content\":[{\"sid\":\"different\"}]}]"));
            File.WriteAllText(nested, json.Replace("\"base\"", "\"base\",\"name\":\"base\""));
            Assert.Throws<DuplicateJsonPropertyException>(() => TemplateJsonReader.Deserialize(json, JsonExport.Options));
            var batch = await TemplateRepairBatch.InspectAsync([input, bad, nested, input, Path.Combine(folder, "Missing.rmg.json")], Catalog, new());
            Assert.Equal(3, batch.Skipped);
            Assert.Equal(1, batch.Copies);
            var repaired = Assert.Single(batch.Files, f => f.Ready);
            Assert.Equal(2, repaired.Changes.Count);
            Assert.Equal("Repeated.rmg.json", repaired.FileName);
            await TemplateRepairBatch.SaveAsync(output, batch, Catalog);
            using (var zip = ZipFile.OpenRead(output))
            {
                Assert.Equal(2, zip.Entries.Count);
                using var report = new StreamReader(zip.GetEntry("report.json")!.Open());
                Assert.DoesNotContain(Path.GetFileName(folder), await report.ReadToEndAsync());
                using var reader = new StreamReader(zip.GetEntry(repaired.Entry!)!.Open());
                var saved = TemplateJsonReader.Deserialize(await reader.ReadToEndAsync(), JsonExport.Options)!;
                Assert.Equal(2, saved.MandatoryContent!.Count);
                Assert.False(saved.Extra!["unknownFutureSetting"].GetProperty("keep")[1].GetBoolean());
            }
            Assert.Equal(json, File.ReadAllText(input));
            var archive = File.ReadAllBytes(output);
            File.AppendAllText(input, " ");
            await Assert.ThrowsAsync<IOException>(() => TemplateRepairBatch.SaveAsync(output, batch, Catalog));
            Assert.Equal(archive, File.ReadAllBytes(output));
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                TemplateRepairBatch.InspectAsync([input], Catalog, new(), cancel.Token));
        }
        finally
        {
            foreach (var file in Directory.GetFiles(folder)) File.Delete(file);
            Directory.Delete(folder);
        }
    }

    [Fact]
    public void CapitalAndExtraStartsNeverTurnAnUnrelatedCityIntoASpawn()
    {
        var map = Map();
        var v = map.Variants![0];
        v.Zones![0].Name = "Start-1";
        v.Connections![0].From = "Start-1";
        v.Zones[2].Name = "Start-2";
        v.Zones[2].MainObjects = [new() { Type = "Spawn", Spawn = "Player1" }];
        foreach (var edge in v.Connections) edge.To = "Start-2";
        v.Orientation = new() { ZeroAngleZone = "Spawn-A", BaseAngleMin = 0, BaseAngleMax = 0, RandomAngleStep = 0, RandomAngleAmplitude = 0 };
        Assert.Empty(TemplateRepair.Analyze(map, Catalog, new()).Changes);
        var repaired = TemplateRepair.Analyze(map, Catalog, new(Objectives: true));
        Assert.Empty(repaired.After);
        var result = repaired.Template.Variants![0];
        Assert.Equal("Start-1", result.Orientation!.ZeroAngleZone);
        Assert.True(result.Zones![2].MainObjects![0] is { Type: "City", Spawn: null, Owner: "Player1" });
        v.Zones[2].Name = "Another";
        Assert.DoesNotContain(TemplateRepair.Analyze(map, Catalog, All).Changes, c => c.Kind == "SecondTown");
    }

    [Fact]
    public void RelatedLimitsRequireAnOptInAndCompleteEconomyMatchWithoutOverwritingLocalRules()
    {
        var catalog = new TemplateReferenceCatalog
        {
            IsComplete = true, CountLimits = new HashSet<string>(), Pools = new HashSet<string> { "g", "u" }
        };
        var map = Map();
        var zone = map.Variants![0].Zones![0];
        zone.GuardedContentValue = 100;
        zone.UnguardedContentValue = 20;
        zone.GuardedContentPool = ["g"];
        zone.UnguardedContentPool = ["u"];
        zone.ContentCountLimits = ["first", "second"];
        var donor = TemplateRefactor.CreateEditingCopy(map);
        donor.ContentCountLimits = [
            new() { Name = "first", Limits = [new() { Sid = "mine_gold", MaxCount = 1 }] },
            new() { Name = "second", Limits = [new() { Sid = "mine_ore", MaxCount = 2 }] }
        ];
        var optIn = new RepairOptions(RelatedLimits: true);
        Assert.Empty(TemplateRepair.Analyze(map, catalog, All, donor).Changes);
        var plan = TemplateRepair.Analyze(map, catalog, optIn, donor);
        Assert.Empty(plan.After);
        Assert.Equal(2, plan.Changes.Count);
        Assert.All(plan.Changes, change => Assert.True(change is { Kind: "RelatedLimits", Gameplay: true }));
        Assert.Null(map.ContentCountLimits);
        Assert.NotSame(donor.ContentCountLimits[0].Limits, plan.Template.ContentCountLimits![0].Limits);
        Assert.Empty(TemplateRepair.Analyze(plan.Template, catalog, optIn, donor).Changes);
        zone.GuardedContentValue++;
        Assert.Empty(TemplateRepair.Analyze(map, catalog, optIn, donor).Changes);
        zone.GuardedContentValue--;
        zone.ResourcesValuePerArea = 42;
        Assert.Empty(TemplateRepair.Analyze(map, catalog, optIn, donor).Changes);
        zone.ResourcesValuePerArea = null;
        zone.ResourcesContentPool = ["g"];
        Assert.Empty(TemplateRepair.Analyze(map, catalog, optIn, donor).Changes);
        zone.ResourcesContentPool = null;
        zone.ContentCountLimits.Reverse();
        Assert.Empty(TemplateRepair.Analyze(map, catalog, optIn, donor).Changes);
        zone.ContentCountLimits.Reverse();
        map.ContentCountLimits = [new() { Name = "first", Limits = [new() { Sid = "mine_gold", MaxCount = 9 }] }];
        Assert.Empty(TemplateRepair.Analyze(map, catalog, optIn, donor).Changes);
        map.ContentCountLimits = null;
        donor.ContentCountLimits.RemoveAt(0);
        Assert.Empty(TemplateRepair.Analyze(map, catalog, optIn, donor).Changes);
    }

    [Fact]
    public void MissingPoolPairRequiresCompleteCatalogAndMatchingVersion()
    {
        const string prefix = "content_pool_template_jebus_outcast_pools_";
        string a = prefix + "guarded_start_zone", b = prefix + "unguarded_start_zone";
        var map = Map();
        var zone = map.Variants![0].Zones![0];
        zone.GuardedContentPool = [a]; zone.UnguardedContentPool = [b];
        var pools = new HashSet<string> { a + "_2", b + "_2", a + "_1" };
        var catalog = new TemplateReferenceCatalog { IsComplete = true, Pools = pools };
        Assert.Empty(TemplateRepair.Analyze(map, catalog, All).Changes);
        var alternate = All with { PoolVariant = 2 };
        Assert.Empty(TemplateRepair.Analyze(map, new() { Pools = pools }, alternate).Changes);
        var repaired = TemplateRepair.Analyze(map, catalog, alternate);
        Assert.Equal(2, repaired.Changes.Count);
        Assert.Empty(repaired.After);
        map.ContentPools = [new { name = a }];
        Assert.Empty(TemplateRepair.Analyze(map, catalog, alternate).Changes);
    }
}
