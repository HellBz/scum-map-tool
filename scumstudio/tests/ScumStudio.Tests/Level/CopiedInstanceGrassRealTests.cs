using System.Numerics;
using ScumStudio.Assets.Catalog;
using ScumStudio.Assets.Landscape;
using ScumStudio.Core.Mathematics;
using ScumStudio.Level.Editing;
using ScumStudio.Level.Export;
using ScumStudio.Level.Model;
using ScumStudio.Level.Projects;
using ScumStudio.Level.Reading;
using ScumStudio.Pak;
using TransformValue = ScumStudio.Level.Model.TransformValue;

namespace ScumStudio.Tests.Level;

/// <summary>
/// Discord (#bug-reports, a user, 2026-10-23, 3.6.0): copies of a stack "behave as instance, not as mesh", have no "Clear
/// grass and spawns under it" and the grass around them was cleared. On the real island two copies made the way the Map
/// makes them stand on the meadow of Landscape_B_4_2b: a new instance of the C_0 plant's instanced deck slabs (far from the
/// plant, so the export writes it into the meadow's tile as a mesh of its own) and a new instance of the tile's own foliage
/// rock (it stays an instance). Exported and read back the way the game reads the tile's grass. Real game files only.
/// </summary>
public sealed class CopiedInstanceGrassRealTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private const string Tile = MapSlice.MapsPath + "Landscape_B_4_2b";
    private const string Plant = MapSlice.MapsPath + "C_0_NuclearPlant_04_TurbineBuilding_Surroundings";
    private const string SlabActor = "SM_ConcreteFloorBlock_400x200x15ISMA";
    private const string RockComponent = "FoliageInstancedStaticMeshComponent_80";

    private static readonly Cue4ParseLevelReaderOptions Plain = new() { ExpandBlueprintComponents = false, ExpandChildActors = false, ReadInstances = true };

    [PaksFact]
    public async Task ACopiedInstanceClearsTheGrassUnderItOnlyWhenSwitchedOn()
    {
        using var catalog = AssetCatalog.OpenPaks(RealPaks.Folder!, new AssetCatalogOptions { AesKey = AesKeyText.FromEnvironmentOrStore() });
        var tile = LevelDocument.Load(new Cue4ParseLevelReader(catalog, Plain), Tile);
        var plant = LevelDocument.Load(new Cue4ParseLevelReader(catalog, Plain), Plant);
        var slabs = plant.FindActor(SlabActor)!;
        var deck = slabs.Components.First(c => c is { IsInstanced: true, IsSynthesized: false, Instances.Count: > 0 });
        var foliage = tile.Actors.Single(a => a.Name == "InstancedFoliageActor_0");
        var rock = foliage.FindComponent(RockComponent)!;

        // Two grassy spots of the meadow 30 m apart or more: the slab on the grassiest, the rock on the next.
        var stock = LandscapeLayerReader.ReadPackage(catalog, Tile);
        var surfaces = LandscapeExtractor.Extract(catalog, Tile, new LandscapeExtractOptions { ReadGrass = false, ComputeNormals = false, PackedNormals = false })
            .SelectMany(p => p.Components).ToDictionary(c => c.Name, c => c.Surface!);
        var grassy = stock.SelectMany(c => Enumerable.Range(0, c.SampleCount * c.SampleCount)
                .Select(i => (At: surfaces[c.Name].WorldPosition(i % c.SampleCount, i / c.SampleCount), Density: c.Grass.Where(g => !g.GrassTypeName.Contains("Underwater", StringComparison.Ordinal)).Sum(g => g.Density[i]))))
            .Where(s => s.Density > 0).OrderByDescending(s => s.Density).ToList();
        var slabAt = grassy[0].At;
        var rockAt = grassy.First(s => Vector2.Distance(new Vector2(s.At.X, s.At.Y), new Vector2(slabAt.X, slabAt.Y)) > 3_000f).At;
        output.WriteLine($"slab copy at ({slabAt.X:0}, {slabAt.Y:0}), rock copy at ({rockAt.X:0}, {rockAt.Y:0}); {rock.StaticMeshPath}");

        using var temp = new LevelTempDirectory();
        using var project = Project.Create(temp.Combine("Copies.ssproj"), "Copies");
        var slabCopy = EditOpFactory.AddInstance(plant, slabs, deck.Name, Local(deck, slabAt), project.State);
        var rockCopy = EditOpFactory.AddInstance(tile, foliage, rock.Name, Local(rock, rockAt), project.State);
        project.Apply(new BatchOp("Copies", [slabCopy, rockCopy]));

        // Not switched on (a copy made before 3.7.0, or switched off): nothing cleared under either.
        var off = await new ProjectExporter().ExportAsync(project, catalog, new ExportOptions { OutputDirectory = temp.Combine("off"), WritePak = false });
        var moved = Assert.Single(off.FarPlaced);
        Assert.Equal(slabCopy.Target, moved.Instance);
        Assert.Equal(Tile, moved.To.Level);
        var offTile = Assert.Single(off.Levels, l => l.PackagePath == Tile);
        output.WriteLine($"off: {offTile.Report.ClearedGrassSamples} grass sample(s) zeroed in the tile; the slab written as {moved.To}");
        Assert.Equal(0, offTile.Report.ClearedGrassSamples);
        using (var offWritten = AssetCatalog.OpenLoose(off.StagingDirectory))
        {
            Assert.Equal(Densities(stock), Densities(LandscapeLayerReader.ReadPackage(offWritten, Tile)));
        }

        // Switched on (a copy's Settings default, or by hand): the grass goes under each copy and nowhere else.
        project.Apply(new BatchOp("On", [new SetInstanceClearGrassOp(slabCopy.Target, null, true), new SetInstanceClearGrassOp(rockCopy.Target, null, true)]));
        var on = await new ProjectExporter().ExportAsync(project, catalog, new ExportOptions { OutputDirectory = temp.Combine("on"), WritePak = false });
        var onTile = Assert.Single(on.Levels, l => l.PackagePath == Tile);
        using var written = AssetCatalog.OpenLoose(on.StagingDirectory);
        var bounds = new BendSupport(catalog);
        var slabMesh = LevelDocument.Load(new Cue4ParseLevelReader(written, Plain), Tile).FindActor(Assert.Single(on.FarPlaced).To.Actor)!;
        var slabPrints = GrassClearing.Footprints(slabMesh, m => bounds.Describe(m)?.Bounds);
        var rockPrint = GrassClearing.InstanceVolume(rock, rockCopy.Transform.ToTransform(), bounds.Describe(rock.StaticMeshPath!)!.Bounds);
        Assert.True(rockPrint.Solid); // a rock: nothing spawns inside it either
        var after = LandscapeLayerReader.ReadPackage(written, Tile);
        int underSlab = 0, underRock = 0, strays = 0;
        foreach (var c in stock)
        {
            var a = after.Single(x => x.Name == c.Name);
            for (var i = 0; i < c.SampleCount * c.SampleCount; i++)
            {
                var w = surfaces[c.Name].WorldPosition(i % c.SampleCount, i / c.SampleCount);
                var p = new Vector2(w.X, w.Y);
                var (slab, stone) = (GrassClearing.Covers(slabPrints, p), GrassClearing.Covers([rockPrint.Outline], p));
                var had = c.Grass.Any(g => g.Density[i] > 0);
                if (slab || stone)
                {
                    Assert.All(a.Grass, g => Assert.Equal(0, g.Density[i]));
                    underSlab += slab && had ? 1 : 0;
                    underRock += stone && had ? 1 : 0;
                }
                else if (Enumerable.Range(0, c.Grass.Count).Any(g => c.Grass[g].Density[i] != a.Grass[g].Density[i])
                         && !GrassClearing.Covers(slabPrints.Append(rockPrint.Outline).Select(o => GrassClearing.Grow(o, 300f)), p))
                {
                    strays++; // changed more than two quads off both copies
                }
            }
        }

        output.WriteLine($"on: {onTile.Report.ClearedGrassSamples} sample(s) zeroed; grassy samples under the slab {underSlab}, under the rock {underRock}; changed elsewhere {strays}");
        Assert.True(onTile.Report.ClearedGrassSamples > 0);
        Assert.True(underSlab > 0 && underRock > 0);
        Assert.Equal(0, strays);

        // The dedicated server's cook writes the same: nothing cleared off, the same samples on.
        if (Environment.GetEnvironmentVariable("SCUM_SERVER_PAKS") is { Length: > 0 } serverPaks && Directory.Exists(serverPaks))
        {
            using var server = AssetCatalog.OpenPaks(serverPaks, new AssetCatalogOptions { AesKey = AesKeyText.FromEnvironmentOrStore() });
            var serverGrass = LandscapeLayerReader.ReadPackage(server, Tile).Sum(c => c.Grass.Count);
            var serverOn = await new ProjectExporter().ExportAsync(project, server, new ExportOptions { OutputDirectory = temp.Combine("server"), WritePak = false, ClientCatalog = catalog }, ProjectSourceRole.Server);
            var serverTile = Assert.Single(serverOn.Levels, l => l.PackagePath == Tile);
            output.WriteLine($"server: {serverGrass} grass map(s) in the stock tile, {serverTile.Report.ClearedGrassSamples} sample(s) zeroed; slab written as {Assert.Single(serverOn.FarPlaced).To}");
            Assert.Equal(moved.To, serverOn.FarPlaced[0].To);
            Assert.Equal(serverGrass == 0 ? 0 : onTile.Report.ClearedGrassSamples, serverTile.Report.ClearedGrassSamples);
        }
    }

    private static List<byte[]> Densities(IEnumerable<LandscapeComponentLayers> components) =>
        components.OrderBy(c => c.Name, StringComparer.Ordinal).SelectMany(c => c.Grass.Select(g => g.Density.ToArray())).ToList();

    private static TransformValue Local(ComponentRecord component, Vector3 at) =>
        TransformValue.FromTransform(new FTransform(new FVector(at.X, at.Y, at.Z)).GetRelativeTransform(component.WorldTransform));
}
