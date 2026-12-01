using System.Buffers.Binary;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using ScumStudio.Assets.Catalog;
using ScumStudio.Assets.Landscape;
using ScumStudio.Core.Mathematics;
using ScumStudio.Formats.Properties;
using ScumStudio.Level.Editing;
using ScumStudio.Level.Export;
using ScumStudio.Level.Model;
using ScumStudio.Level.Projects;
using ScumStudio.Level.Reading;
using ScumStudio.Modding.Catalog;
using ScumStudio.Pak;
using CookedPackage = ScumStudio.Formats.Packages.CookedPackage;
using TransformValue = ScumStudio.Level.Model.TransformValue;

namespace ScumStudio.Tests.Level;

/// <summary>
/// In-app report (3.5.0, 2026-10-18): "in game the trees appearing and disappearing after deleting some in an area is
/// happening again". Every tree and bush of a forest tile within 40 m of a spot is deleted the way the brush deletes them
/// (one batch of instance deletes), a mesh with "Clear grass and spawns under it" stands in the same tile, and the written
/// tile is read back the way UE 4.27 loads a HISM: each edited foliage component keeps its cooked draw copy, which draws
/// every instance where the array has it (a deleted one collapsed in place), its cluster tree holds every instance in
/// draw order with leaf and node bounds around them and valid scale ranges, its reorder and sorted tables stay the cooked
/// permutations, its built bounds are the root's and its built count the array's; every other export of the tile is
/// byte for byte as cooked except the grass bytes of its landscape components. The server's cook collapses the same
/// trees. What the game draws for the tile from beyond its streaming distance, its far model, was the flicker: 3.6.0 kept
/// every forest card of the deleted trees (they stood there again whenever the tile was not loaded) and cut holes into the
/// distant ground under them; now the cards go and the ground stays whole. Real game files only (<c>SCUM_PAKS</c>; the
/// server part with <c>SCUM_SERVER_PAKS</c>).
/// </summary>
public sealed class FoliageAreaDeleteRealTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private const string Tile = MapSlice.MapsPath + "Landscape_Z_4_2";
    private const string Bridge = "/Game/ConZ_Files/Models/Road/RiverBridge/SM_RiverBridge_01.SM_RiverBridge_01";
    private const float RadiusCm = 4_000f;

    [PaksFact]
    public async Task DeletingTheTreesOfAnAreaKeepsEveryFoliageComponentLoadingAsCooked()
    {
        using var catalog = AssetCatalog.OpenPaks(RealPaks.Folder!, new AssetCatalogOptions { AesKey = AesKeyText.FromEnvironmentOrStore() });
        var tile = LevelDocument.Load(new Cue4ParseLevelReader(catalog), Tile);
        var meshes = new BendSupport(catalog);
        var foliage = tile.Actors.Single(a => a.ClassName == "InstancedFoliageActor");
        static bool Tree(ComponentRecord c) => c.ClassName.Contains("Tree", StringComparison.OrdinalIgnoreCase) || c.StaticMeshPath?.Contains("/Trees/", StringComparison.OrdinalIgnoreCase) == true;
        static bool Bush(ComponentRecord c) => c.ClassName.Contains("Bush", StringComparison.OrdinalIgnoreCase);

        // The spot with the most trees within 40 m: a forest.
        var trees = foliage.InstanceTransforms.Where(i => foliage.FindComponent(i.ComponentName) is { } c && Tree(c)).ToList();
        var spot = trees.MaxBy(t => trees.Count(o => Flat(o.WorldTransform.Translation, t.WorldTransform.Translation) < RadiusCm))!.WorldTransform.Translation;
        var area = foliage.InstanceTransforms.Where(i => foliage.FindComponent(i.ComponentName) is { } c && (Tree(c) || Bush(c))
                                                          && Flat(i.WorldTransform.Translation, spot) < RadiusCm).ToList();
        Assert.True(area.Count(i => Tree(foliage.FindComponent(i.ComponentName)!)) >= 20, $"{area.Count} trees and bushes around {spot}");
        output.WriteLine($"{Tile}: {area.Count} trees and bushes within {RadiusCm / 100f:0} m of ({spot.X:0}, {spot.Y:0}) in {area.Select(i => i.ComponentName).Distinct().Count()} components");

        using var temp = new LevelTempDirectory();
        using var project = Project.Create(temp.Combine("Area.ssproj"), "Area");
        project.Apply(new BatchOp("Brush delete", area.Select(i => (EditOp)EditOpFactory.DeleteInstance(tile, foliage, i.ComponentName, i.InstanceIndex, project.State)).ToList()));

        // A mesh clearing the grass in the same tile, on its grassiest ground: the grass pass writes the tile on top of the foliage edits.
        var surfaces = LandscapeExtractor.Extract(catalog, Tile, new LandscapeExtractOptions { ReadGrass = false, ComputeNormals = false, PackedNormals = false })
            .SelectMany(p => p.Components).ToDictionary(c => c.Name, c => c.Surface!);
        var grassiest = LandscapeLayerReader.ReadPackage(catalog, Tile)
            .SelectMany(c => Enumerable.Range(0, c.SampleCount * c.SampleCount).Select(i => (At: surfaces[c.Name].WorldPosition(i % c.SampleCount, i / c.SampleCount),
                Density: c.Grass.Where(g => !g.GrassTypeName.Contains("Underwater", StringComparison.Ordinal)).Sum(g => g.Density[i]))))
            .MaxBy(s => s.Density);
        Assert.True(grassiest.Density > 0, "no grass in the tile");
        var bridgeAt = new TransformValue(new FVector(grassiest.At.X, grassiest.At.Y, grassiest.At.Z), new FRotator(0, 0, 0), FVector.One);
        var bridge = EditOpFactory.AddStaticMeshActor(tile, Bridge, bridgeAt, project.State);
        project.Apply(bridge);
        Assert.True(project.State.ClearsGrass(bridge.Created));
        var result = await new ProjectExporter().ExportAsync(project, catalog, new ExportOptions { OutputDirectory = temp.Combine("out"), WritePak = false });
        foreach (var w in result.Warnings)
        {
            output.WriteLine("warning: " + w);
        }

        var level = Assert.Single(result.Levels, l => l.PackagePath == Tile);
        output.WriteLine($"written: {level.Report.DeletedInstances} instance(s) collapsed, {level.Report.ClearedGrassSamples} grass density sample(s) zeroed");
        Assert.Equal(area.Count, level.Report.DeletedInstances);

        using var written = AssetCatalog.OpenLoose(result.StagingDirectory);
        var after = LevelDocument.Load(new Cue4ParseLevelReader(written), Tile);
        var stockPackage = ModdableAssets.ReadPackage(catalog, Tile);
        var writtenPackage = ModdableAssets.ReadPackage(written, Tile);
        var foliageAfter = after.Actors.Single(a => a.Name == foliage.Name);
        var deleted = area.Select(i => (i.ComponentName, i.InstanceIndex)).ToHashSet();
        var edited = area.Select(i => i.ComponentName).ToHashSet(StringComparer.Ordinal);
        var problems = new List<string>();
        foreach (var group in foliage.InstanceTransforms.GroupBy(i => i.ComponentName).Where(g => edited.Contains(g.Key)))
        {
            var index = Enumerable.Range(0, stockPackage.Exports.Count).Single(i => stockPackage.ResolveName(stockPackage.Exports[i].ObjectName) == group.Key
                && stockPackage.GetExportClassName(i) == foliage.FindComponent(group.Key)!.ClassName);
            var component = foliage.FindComponent(group.Key)!;
            var mesh = meshes.Describe(component.StaticMeshPath!)!.Bounds;
            var before = group.OrderBy(i => i.InstanceIndex).Select(i => i.LocalTransform).ToList();
            var now = foliageAfter.InstanceTransforms.Where(i => i.ComponentName == group.Key).OrderBy(i => i.InstanceIndex).Select(i => i.LocalTransform).ToList();
            Assert.Equal(before.Count, now.Count);
            for (var i = 0; i < now.Count; i++)
            {
                // A deleted one collapsed where it stood, every other one exactly as cooked: no index moved.
                Assert.True(deleted.Contains((group.Key, i)) ? now[i].Scale3D.X < 0.001f && Flat(now[i].Translation, before[i].Translation) < 1f : now[i].Equals(before[i], 0.01f),
                    $"{group.Key}[{i}]: {before[i]} -> {now[i]}");
            }

            var stockBlock = stockPackage.ReadProperties(index);
            var block = writtenPackage.ReadProperties(index);
            var report = Inspect(writtenPackage, index, now, mesh);
            output.WriteLine($"{component.ClassName} {group.Key}: {now.Count} instances, {group.Count(i => deleted.Contains((group.Key, i.InstanceIndex)))} deleted; {report.Summary}");
            problems.AddRange(report.Problems.Select(p => $"{group.Key}: {p}"));
            Assert.Empty(Inspect(stockPackage, index, before, mesh).Problems); // the checker reads the game's own data as consistent

            // The tables the game draws and culls with: as cooked (no instance left out or renumbered).
            foreach (var table in new[] { "InstanceReorderTable", "SortedInstances" })
            {
                Assert.Equal(Ints(stockBlock, table), Ints(block, table));
            }

            if (Ints(block, "SortedInstances") is { Count: > 0 } sorted && Ints(block, "InstanceReorderTable") is { Count: > 0 } reorder)
            {
                Assert.All(Enumerable.Range(0, sorted.Count), d => Assert.Equal(d, reorder[sorted[d]])); // inverse permutations
            }

            Assert.Equal(now.Count, (block.Find("NumBuiltInstances")?.Value as IntValue)?.Value);
            Assert.Equal(0, (block.Find("UnbuiltInstanceBoundsList")?.Value as ArrayValue)?.Items.Count ?? 0);
            problems.AddRange(ScaleRanges(writtenPackage.GetExportBytes(index), report.TreeAt).Select(p => $"{group.Key}: {p}"));
        }

        // Nothing else of the tile changed: the other foliage and the actors byte for byte; a texture only in the file offset
        // of its inline mip, moved by what the header grew (the same for all); the landscape is checked by the grass tests.
        Assert.Equal(stockPackage.Exports.Count + 2, writtenPackage.Exports.Count); // the bridge's actor and mesh component, appended
        var shifts = new HashSet<long>();
        for (var e = 0; e < stockPackage.Exports.Count; e++)
        {
            var name = stockPackage.ResolveName(stockPackage.Exports[e].ObjectName);
            if (edited.Contains(name) || stockPackage.GetExportClassName(e) is "Level" or "LandscapeComponent")
            {
                continue;
            }

            var (s, w) = (stockPackage.GetExportBytes(e), writtenPackage.GetExportBytes(e));
            var at = Enumerable.Range(0, Math.Min(s.Length, w.Length)).Where(i => s[i] != w[i]).ToList();
            if (s.Length == w.Length && at.Count == 0)
            {
                continue;
            }

            if (stockPackage.GetExportClassName(e) == "Texture2D" && s.Length == w.Length && at[^1] - at[0] < 8 && at[0] + 8 <= s.Length)
            {
                shifts.Add(BinaryPrimitives.ReadInt64LittleEndian(w.AsSpan(at[0])) - BinaryPrimitives.ReadInt64LittleEndian(s.AsSpan(at[0])));
                continue;
            }

            problems.Add($"{name} ({stockPackage.GetExportClassName(e)}) changed: {s.Length}->{w.Length} B, {at.Count} byte(s) at {string.Join(",", at.Take(12))}");
        }

        output.WriteLine($"textures: inline mip offsets moved by {string.Join(", ", shifts)} B");
        Assert.True(shifts.Count <= 1, string.Join(", ", shifts));

        foreach (var p in problems)
        {
            output.WriteLine("  " + p);
        }

        Assert.Empty(problems);
        Assert.True(level.Report.ClearedGrassSamples > 0, "no grass cleared under the bridge");

        // The dedicated server's cook (the server decides which trees stand and replicates their chopping by index): the
        // same trees collapsed at the same indices, every other instance as the server has it.
        if (Environment.GetEnvironmentVariable("SCUM_SERVER_PAKS") is { Length: > 0 } serverPaks && Directory.Exists(serverPaks))
        {
            using var server = AssetCatalog.OpenPaks(serverPaks, new AssetCatalogOptions { AesKey = AesKeyText.FromEnvironmentOrStore() });
            var serverStock = LevelDocument.Load(new Cue4ParseLevelReader(server), Tile).Actors.Single(a => a.Name == foliage.Name);
            var serverExport = await new ProjectExporter().ExportAsync(project, server, new ExportOptions { OutputDirectory = temp.Combine("server"), WritePak = false, ClientCatalog = catalog }, ProjectSourceRole.Server);
            var serverLevel = Assert.Single(serverExport.Levels, l => l.PackagePath == Tile);
            using var serverWritten = AssetCatalog.OpenLoose(serverExport.StagingDirectory);
            var serverAfter = LevelDocument.Load(new Cue4ParseLevelReader(serverWritten), Tile).Actors.Single(a => a.Name == foliage.Name);
            var same = 0;
            foreach (var group in foliage.InstanceTransforms.GroupBy(i => i.ComponentName).Where(g => edited.Contains(g.Key)))
            {
                var client = group.OrderBy(i => i.InstanceIndex).Select(i => i.LocalTransform).ToList();
                var before = serverStock.InstanceTransforms.Where(i => i.ComponentName == group.Key).OrderBy(i => i.InstanceIndex).Select(i => i.LocalTransform).ToList();
                var now = serverAfter.InstanceTransforms.Where(i => i.ComponentName == group.Key).OrderBy(i => i.InstanceIndex).Select(i => i.LocalTransform).ToList();
                Assert.Equal(client.Count, before.Count);
                Assert.Equal(before.Count, now.Count);
                for (var i = 0; i < now.Count; i++)
                {
                    same += Flat(before[i].Translation, client[i].Translation) < 1f ? 1 : 0;
                    Assert.True(deleted.Contains((group.Key, i)) ? now[i].Scale3D.X < 0.001f && Flat(now[i].Translation, before[i].Translation) < 1f : now[i].Equals(before[i], 0.01f),
                        $"server {group.Key}[{i}]: {before[i]} -> {now[i]}");
                }
            }

            output.WriteLine($"server: {serverLevel.Report.DeletedInstances} instance(s) collapsed; {same} of {foliage.InstanceTransforms.Count(i => edited.Contains(i.ComponentName))} instances of the edited components stand where the client has them");
            Assert.Equal(area.Count, serverLevel.Report.DeletedInstances);
            Assert.Equal(foliage.InstanceTransforms.Count(i => edited.Contains(i.ComponentName)), same);
        }

        // From beyond the tile's streaming distance the game draws its far model instead (DistantLevelManager): the ground
        // stays whole (3.6.0 cut 17 + 2 of its triangles under the deleted trees: holes in the distant ground), and the
        // forest cards that stand for the deleted trees and bushes go (3.6.0 kept every one: the trees stood there again each
        // time the player walked away, and went when they came back).
        output.WriteLine($"far models: {string.Join("; ", result.FarModels)}");
        var description = FarModels.ReadDescriptions(ModdableAssets.ReadPackage(catalog, FarModels.IslandLevel), out _).Single(d => d.Name == "Landscape_Z_4_2");
        var plants = foliage.InstanceTransforms.Select(i => (At: i.WorldTransform.Translation, Removed: deleted.Contains((i.ComponentName, i.InstanceIndex)))).ToList();
        var (groundKept, cardsCut, cardsKept) = (0, 0, 0);
        foreach (var path in description.Meshes)
        {
            var stock = catalog.LoadObject<UStaticMesh>(path);
            var cutMesh = written.TryLoadObject<UStaticMesh>(path, out var w) ? w : stock;
            var (lod, lodAfter) = (stock.RenderData!.LODs[0], cutMesh.RenderData!.LODs[0]);
            var slots = ScumStudio.Assets.Meshes.MeshExtractor.DescribeStaticMesh(stock).Materials;
            var verts = lod.PositionVertexBuffer!.Verts.Select(p => description.World.TransformPosition(new FVector(p.X, p.Y, p.Z))).ToArray();
            var (was, now) = (Indices(lod), Indices(lodAfter));
            Assert.Equal(was.Length, now.Length);
            foreach (var s in lod.Sections)
            {
                var material = slots[s.MaterialIndex].MaterialPath;
                for (var t = s.FirstIndex; t < s.FirstIndex + (s.NumTriangles * 3); t += 3)
                {
                    var empty = now[t] == now[t + 1] && now[t] == now[t + 2];
                    if (material.Contains("MI_DistantLandscape", StringComparison.Ordinal))
                    {
                        Assert.False(empty, $"{path}: ground triangle {t / 3} cut");
                        groundKept++;
                        continue;
                    }

                    // A card goes with the plant nearest its middle when that plant was deleted (and stood within 15 m of it).
                    var middle = new FVector((verts[was[t]].X + verts[was[t + 1]].X + verts[was[t + 2]].X) / 3f, (verts[was[t]].Y + verts[was[t + 1]].Y + verts[was[t + 2]].Y) / 3f, 0f);
                    var nearest = plants.MinBy(p => Flat(p.At, middle));
                    var goes = nearest.Removed && Flat(nearest.At, middle) <= FarModels.CardReachCm;
                    Assert.True(goes == empty, $"{path}: card {t / 3} {(empty ? "cut" : "kept")}, its nearest plant {(nearest.Removed ? "deleted" : "kept")} {Flat(nearest.At, middle) / 100f:0.0} m away");
                    (cardsCut, cardsKept) = (cardsCut + (empty ? 1 : 0), cardsKept + (empty ? 0 : 1));
                }
            }
        }

        output.WriteLine($"far model of {description.Name}: {groundKept} ground triangles all kept; {cardsCut} forest card triangles cut, {cardsKept} kept");
        Assert.True(cardsCut > 0);
    }

    private static uint[] Indices(FStaticMeshLODResources lod) =>
        lod.IndexBuffer!.Indices32 is { Length: > 0 } wide ? wide : lod.IndexBuffer!.Indices16!.Select(i => (uint)i).ToArray();

    private sealed record Inspection(string Summary, List<string> Problems, int TreeAt);

    private static Inspection Inspect(CookedPackage package, int index, IReadOnlyList<FTransform> instances, ScumStudio.Core.Geometry.BoundingBox mesh)
    {
        var payload = package.GetExportBytes(index);
        var block = package.ReadProperties(index);
        var (offset, size) = LevelPackageEditor.FindInstanceArray(payload, block.EndOffset, instances) ?? throw new InvalidOperationException("instance array not found");
        var arrayEnd = offset + (size * instances.Count);
        var report = HismTail.Check(payload, arrayEnd, instances, Ints(block, "InstanceReorderTable"), mesh, requireCopy: true);
        var customSize = BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(arrayEnd));
        var customCount = BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(arrayEnd + 4));
        var copyAt = arrayEnd + 8 + (customSize * customCount);
        var treeAt = copyAt + 8 + (int)BinaryPrimitives.ReadInt64LittleEndian(payload.AsSpan(copyAt));

        // The component's built bounds are its root cluster's (ApplyBuildTree).
        if (block.Find("BuiltInstanceBounds") is { Size: 25 } built && BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(treeAt + 4)) > 0)
        {
            for (var k = 0; k < 3; k++)
            {
                var (b, r) = (BinaryPrimitives.ReadSingleLittleEndian(payload.AsSpan(built.ValueOffset + (k * 4))), BinaryPrimitives.ReadSingleLittleEndian(payload.AsSpan(treeAt + 8 + (k * 4))));
                if (MathF.Abs(b - r) > 0.5f)
                {
                    report.Problems.Add($"BuiltInstanceBounds min {k} {b} is not the root's {r}");
                }
            }
        }

        return new Inspection(report.Summary, report.Problems, treeAt);
    }

    /// <summary>Every cluster's instance scale range (what the game picks LODs and cull distances with) is a usable range.</summary>
    private static IEnumerable<string> ScaleRanges(byte[] payload, int treeAt)
    {
        var nodes = BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(treeAt + 4));
        for (var n = 0; n < nodes; n++)
        {
            var b = treeAt + 8 + (n * 64);
            for (var k = 0; k < 3; k++)
            {
                var (lo, hi) = (BinaryPrimitives.ReadSingleLittleEndian(payload.AsSpan(b + 40 + (k * 4))), BinaryPrimitives.ReadSingleLittleEndian(payload.AsSpan(b + 52 + (k * 4))));
                if (!float.IsFinite(lo) || !float.IsFinite(hi) || lo <= 0f || lo > hi)
                {
                    yield return $"node {n} scale range {lo}..{hi} on axis {k}";
                }
            }
        }
    }

    private static List<int>? Ints(PropertyBlock block, string name) =>
        block.Find(name)?.Value is ArrayValue table ? table.Items.OfType<IntValue>().Select(v => v.Value).ToList() : null;

    private static float Flat(FVector a, FVector b) => MathF.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Y - b.Y) * (a.Y - b.Y)));
}
