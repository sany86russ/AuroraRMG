using Olden_Era___Template_Editor.Models;
using Olden_Era___Template_Editor.Services;

namespace Olden_Era___Template_Editor.Tests;

public class TemplatePreviewLayoutTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(12)]
    public void SharedWebDrawsNeutralRingInsidePrivatePathsAndStartZones(int ringSize)
    {
        var s = new GeneratorSettings { PlayerCount = 4, Seed = 42, Topology = MapTopology.SharedWeb,
            MinNeutralZonesBetweenPlayers = 4, ZoneCfg = new() { NeutralZoneCount = 8 + ringSize },
            ProfileOptions = GenerationProfileOptions.CurrentDefaults() };
        var template = TemplateGenerator.Generate(s);
        var variant = Assert.Single(template.Variants!);
        var points = TemplatePreviewPngWriter.ComputeLayout(template, MapTopology.SharedWeb);
        Assert.Equal(12 + ringSize, points.Values.Distinct().Count());
        double Radius(string name) => (points[name] - new System.Windows.Point(350, 350)).Length;
        Assert.All(variant.Connections!.Where(c => c.Name!.StartsWith("Approach-") || c.Name!.StartsWith("Web-")),
            c => Assert.True(Radius(c.From) > Radius(c.To)));
        Assert.Equal(ringSize == 1 ? 0 : ringSize == 2 ? 1 : ringSize, variant.Connections!.Count(c => c.Name!.StartsWith("NRing-")));
    }

    [Fact]
    public void RichnessDoesNotRecolorAllNeutralsAsOneTier()
    {
        var s = new GeneratorSettings { Seed = 17, PlayerCount = 2, ProfileOptions = GenerationProfileOptions.CurrentDefaults() };
        s.ZoneCfg.Advanced = new() { Enabled = true, NeutralLowNoCastleCount = 1, NeutralHighNoCastleCount = 1,
            NeutralMediumNoCastleCount = 1 };
        foreach (var richness in Enum.GetValues<MapRichness>())
        {
            s.ProfileOptions.Richness = richness;
            var map = TemplateGenerator.Generate(s);
            var neutrals = map.Variants![0].Zones!.Where(z => z.Name.StartsWith("Neutral-"));
            Assert.Equal(Enum.GetValues<NeutralZoneQuality>(), neutrals.Select(TemplatePreviewPngWriter.PreviewQuality).Order());
            Assert.DoesNotContain("GeneratorQuality", System.Text.Json.JsonSerializer.Serialize(map, JsonExport.Options), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [InlineData(AllianceLayout.TeamArena)]
    [InlineData(AllianceLayout.TeamLanes)]
    [InlineData(AllianceLayout.TeamRegions)]
    public void TeamPreviewFollowsTheBranchesRegardlessOfOriginalTopology(AllianceLayout layout)
    {
        var s = new GeneratorSettings { PlayerCount = 6, Seed = 17, Topology = MapTopology.Default,
            ZoneCfg = new() { NeutralZoneCount = 10 }, ProfileOptions = GenerationProfileOptions.CurrentDefaults() };
        s.ProfileOptions.Alliances = new() { Enabled = true, Layout = layout, Preset = "2v2v2", RandomizePlayerAssignment = true };
        s.GameEndConditions.CityHold = true;
        var map = TemplateGenerator.Generate(s);
        var zones = map.Variants![0].Zones!;
        var center = Assert.Single(zones, z => z.MainObjects!.Any(o => o.HoldCityWinCon == true));
        var points = TemplatePreviewPngWriter.ComputeLayout(map);
        Assert.Equal(350, points[center.Name].X);
        Assert.Equal(350, points[center.Name].Y);
        Assert.Equal(zones.Count, points.Count);
        double radius = TemplatePreviewPngWriter.GetLastZoneRadius();
        foreach (var pair in points)
        {
            Assert.InRange(pair.Value.X, radius + 16, 684 - radius);
            Assert.InRange(pair.Value.Y, radius + 16, 684 - radius);
            foreach (var other in points.Where(x => x.Key != pair.Key))
                Assert.True((other.Value - pair.Value).Length >= 2 * radius + 7.999);
        }
    }

    [Fact]
    public void TwoLanesCenterTheRealArenaWhenAllNeutralsHaveTheSameDegree()
    {
        var s = new GeneratorSettings { Seed = 42, Topology = MapTopology.Lanes, ProfileOptions = GenerationProfileOptions.CurrentDefaults(),
            ZoneCfg = new() { Advanced = new() { Enabled = true, NeutralLowNoCastleCount = 4, NeutralHighCastleCount = 1 } } };
        var map = TemplateGenerator.Generate(s);
        var points = TemplatePreviewPngWriter.ComputeLayout(map, MapTopology.Lanes);
        Assert.Equal(350, points["Neutral-G"].X);
        Assert.Equal(350, points["Neutral-G"].Y);
    }

    [Theory]
    [InlineData(2, 0)]
    [InlineData(2, 2)]
    [InlineData(2, 4)]
    [InlineData(4, 0)]
    [InlineData(4, 2)]
    [InlineData(4, 4)]
    [InlineData(8, 0)]
    [InlineData(8, 2)]
    [InlineData(8, 4)]
    public void LanesPreview_KeepsWholeNodesInsideFrameAndSeparated(int players, int depth)
    {
        var template = TemplateGenerator.Generate(new GeneratorSettings
        {
            PlayerCount = players,
            Topology = MapTopology.Lanes,
            ZoneCfg = new ZoneConfiguration
            {
                Advanced = new AdvancedSettings
                {
                    Enabled = true,
                    // Spread the fixture across tiers to stay below the per-tier cap of 30.
                    NeutralLowNoCastleCount = players * depth / 2,
                    NeutralMediumNoCastleCount = players * depth / 2,
                    NeutralHighCastleCount = 1,
                },
            },
        });
        var positions = TemplatePreviewPngWriter.ComputeLayout(template, MapTopology.Lanes);
        double radius = TemplatePreviewPngWriter.GetLastZoneRadius();
        Assert.Equal(players * (depth + 1) + 1, positions.Count);
        foreach (var point in positions.Values)
        {
            Assert.InRange(point.X - radius, 19.999, 680.001);
            Assert.InRange(point.X + radius, 19.999, 680.001);
            Assert.InRange(point.Y - radius, 19.999, 680.001);
            Assert.InRange(point.Y + radius, 19.999, 680.001);
        }
        var points = positions.Values.ToArray();
        for (int i = 0; i < points.Length; i++)
            for (int j = i + 1; j < points.Length; j++)
                Assert.True((points[i] - points[j]).Length >= 2 * radius + 7.999,
                    $"Nodes {i} and {j} overlap or lack the preview gap");
    }
}
