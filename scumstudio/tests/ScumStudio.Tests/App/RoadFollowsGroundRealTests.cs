using System.Diagnostics;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Objects.PhysicsEngine;
using ScumStudio.App.Localization;
using ScumStudio.App.ViewModels;
using ScumStudio.Assets.Catalog;
using ScumStudio.Assets.Landscape;
using ScumStudio.Assets.Meshes;
using ScumStudio.Core.Abstractions;
using ScumStudio.Core.Mathematics;
using ScumStudio.Level.Editing;
using ScumStudio.Level.Export;
using ScumStudio.Level.Model;
using ScumStudio.Level.Projects;
using ScumStudio.Level.Reading;
using ScumStudio.Level.World;
using ScumStudio.Pak;
using ScumStudio.Tests.Level;
using Xunit.Abstractions;

namespace ScumStudio.Tests.App;

/// <summary>
/// Discord, a user (2026-11-02): "Its possible to add more spline point? I have only 2 but i need much more to fit road to
/// landscape terrain. 'Fit to ground' dont work, it hide road under terrain ... half of this road is under map, and other
/// half above flying". A 60 m asphalt road over uneven ground on the game's own terrain, made long with its end handle,
/// through the Map's commands: one tilt (3.6.0's Fit to ground) leaves its joints off the ground, Fit to ground and
/// Follow the ground put every joint on the terrain's full detail (the tiles loaded as a cell of the World tree loads
/// them, drawn from every 4th height sample), undo and redo work, Split in two keeps the road where it was, the client
/// export and the dedicated server's cook write the pieces the Map draws with collision on the drawn road, and with no
/// landscape loaded the tiles are read on a worker. Real game files only (<c>SCUM_PAKS</c>; <c>SCUM_SERVER_PAKS</c> for
/// the server's cook).
/// </summary>
public sealed class RoadFollowsGroundRealTests(ITestOutputHelper output)
{
    private const string Farm = "/Game/ConZ_Files/Maps/The_Island/A_3_Farm_01";
    private const string Road = "/Game/ConZ_Files/Models/Road/Asphalt_Road_02/Asphalt_Road_02.Asphalt_Road_02";
    private const float Length = 6000f;

    [PaksFact]
    public async Task ALongRoadFollowsTheGroundOnTheMapAndInTheExport()
    {
        using var ctx = AppTestContext.Create();
        ctx.Services.Keys.Set(AesKeyText.FromEnvironmentOrStore()!);
        ctx.Services.UpdateSettings(s => s with { GamePaksFolder = RealPaks.Folder! });
        await ctx.Services.Workspace.ConnectAsync(ProgressSink.Null);
        var map = new MapPageViewModel(ctx.Services);
        using var firstMap = map;
        await map.LoadCompletion;
        var project = await ctx.Services.Projects.CreateAsync(ctx.Combine("projects"), "Road");
        await map.LoadLevelsAsync([Farm]);
        var centre = map.AllActors.First(a => a.Actor.Kind == ActorKind.StaticMeshActor).Actor.WorldTransform.Translation;
        var catalog = ctx.Services.Workspace.Catalog!;
        var world = WorldIndex.FromCatalog(catalog).WithTileInfo(catalog, null);
        var tiles = MapPageViewModel.LevelsAround(world, centre, 10000f).Where(p => p.Contains("/Landscape_", StringComparison.OrdinalIgnoreCase)).ToList();

        // Everything is measured against every height sample of the tiles, read here on their own (as Fit to ground reads a
        // tile for a joint off the loaded ground: what one tile costs is printed).
        var surfaces = new List<LandscapeSurface>();
        foreach (var tile in tiles)
        {
            var (clock, allocated) = (Stopwatch.StartNew(), GC.GetTotalAllocatedBytes(true));
            surfaces.AddRange(LandscapeExtractor.Extract(catalog, tile, new LandscapeExtractOptions { Step = 1, ReadLayers = false, ReadGrass = false }).SelectMany(p => p.Components).Select(c => c.Surface!));
            output.WriteLine($"{tile}: every height sample read in {clock.ElapsedMilliseconds} ms, {(GC.GetTotalAllocatedBytes(true) - allocated) >> 20} MB allocated");
        }

        var full = new ScumStudio.Viewport.TerrainHeightField(surfaces.Select(s => (s, (LandscapeComponentLayers?)null)));
        float? Terrain(float x, float y) => full.SampleHeight(x, y);

        // Loaded as a cell of the World tree loads it: the ground drawn from every 4th height sample (6 m).
        await map.LoadLevelsAsync([Farm, .. tiles], landscapeStep: 4);
        var scene = map.PreparedScene!;

        // A 60 m line near the farm whose ground climbs along it and bends (as in the report): laid level at the height of
        // its middle the road floats at one end and runs under the ground at the other, and one tilt cannot fit this ground.
        var (start, way, climb, offPlane) = Enumerable.Range(0, 600)
            .Select(i => (Start: new FVector(centre.X + (MathF.Cos(i * 0.61f) * (3000f + (i * 16f))), centre.Y + (MathF.Sin(i * 0.61f) * (3000f + (i * 16f))), 0f), Angle: i * 0.37f))
            .Select(c => (c.Start, Way: new FVector(MathF.Cos(c.Angle), MathF.Sin(c.Angle), 0f)))
            .Select(c => (c.Start, c.Way, Shape: Unevenness(c.Start, c.Way)))
            .Select(c => (c.Start, c.Way, c.Shape.Climb, c.Shape.OffPlane))
            .MaxBy(c => MathF.Min(c.Climb, c.OffPlane));
        output.WriteLine($"line from {start} heading {MathF.Atan2(way.Y, way.X) * 180f / MathF.PI:0} deg: both ends {climb:0} cm or more off the middle's height, a least-squares tilt still {offPlane:0} cm off the ground somewhere");
        Assert.True(climb > 100f && offPlane > 50f, $"{climb} / {offPlane} cm");

        // The road placed along it, level at the height of the ground under the line's middle; it is made 60 m long with its
        // end handle below.
        var bounds = new BendSupport(ctx.Services.Workspace.Catalog!).Describe(Road)!.Bounds;
        var root = start + (way * (bounds.Size.X * 0.5f));
        map.AimPointProvider = () => root with { Z = Terrain(root.X, root.Y)!.Value };
        Assert.True(map.AddMeshActor(Road));
        var road = map.SelectedActor!;
        await WaitForMesh();
        var middle = start + (way * (Length * 0.5f));
        var flat = new FTransform(new FRotator(0f, MathF.Atan2(way.Y, way.X) * 180f / MathF.PI, 0f).Quaternion(), root with { Z = Terrain(middle.X, middle.Y)!.Value - bounds.Min.Z }, FVector.One);
        map.ApplyDraggedTransform(road.SelectableId, flat);

        // What 3.6.0's Fit to ground did to a long road: the whole object tilted to the slope under the straight mesh at its
        // root, which is still what it does to a single piece; made long after that, the rest runs on along that plane.
        await Bendable();
        map.FitToGroundCommand.Execute(null);
        await Bendable();
        map.DragShapeEnd(atEnd: true, new SplineEnd(new FVector(Length - bounds.Size.X, 0f, 0f)), welded: false);
        map.CommitShape();
        Assert.Equal(5, map.Bends[Now(road).SelectableId].Count);
        var tilted = Offsets(road);
        output.WriteLine($"one tilt (3.6.0): bottom over the ground at the joints {Line(tilted.Joints)} cm");
        Assert.True(tilted.Joints.Max(MathF.Abs) > 50f, "one tilt cannot lay it on this ground");

        // Laid level at the height of the ground under its middle, as in the report.
        map.ApplyDraggedTransform(Now(road).SelectableId, flat);
        await Bendable();
        var placed = Offsets(road);
        output.WriteLine($"placed: bottom over the ground at the joints {Line(placed.Joints)} cm");
        Assert.True(placed.Joints.Min() < -50f && placed.Joints.Max() > 50f, "half under the ground, half in the air, as in the report");

        // Fit to ground (End): every joint on the ground's full detail, from the loaded ground (no tile read), though the Map
        // draws it from every 4th sample here (how far that drawn ground is from the full detail at the joints is printed).
        map.FitToGroundCommand.Execute(null);
        Assert.NotEqual(Loc.T("Map.Ground.Reading"), map.LoadStatus);
        var fitted = Offsets(road);
        var joints = WorldPieces(road).Select(p => p.StartPos).Append(WorldPieces(road)[^1].EndPos).ToList();
        var loaded = joints.Select(j => scene.HeightField!.SampleHeight(j.X, j.Y)!.Value - Terrain(j.X, j.Y)!.Value).ToList();
        output.WriteLine($"Fit to ground: joints {Line(fitted.Joints)} cm off the full detail; between them {fitted.Low:0.0} .. {fitted.High:0.0} cm, {fitted.Under:0.0} % more than 10 cm under");
        output.WriteLine($"  at the joints the loaded ground is {Line(loaded)} cm from the full detail, the ground drawn from every 4th sample {Line(joints.Select(j => Drawn(j.X, j.Y)))} cm");
        Assert.All(fitted.Joints, d => Assert.InRange(d, -0.5f, 0.5f));
        Assert.All(loaded, d => Assert.InRange(d, -0.01f, 0.01f));
        Assert.True(fitted.Under < 10f, $"{fitted.Under} % under the ground");
        Assert.InRange(fitted.Low, -30f, 0.1f);
        Assert.InRange(fitted.High, -0.1f, 30f);

        // Lifted 3 m, then Follow the ground (Shape): on the ground again; Ctrl+Z puts it back up, Ctrl+Y down.
        var up = Now(road).Actor.WorldTransform;
        map.ApplyDraggedTransform(Now(road).SelectableId, up with { Translation = up.Translation + new FVector(0f, 0f, 300f) });
        map.SelectedActor = Now(road);
        Assert.True(map.FollowGroundCommand.CanExecute(null));
        map.FollowGroundCommand.Execute(null);
        var followed = Offsets(road);
        Assert.All(followed.Joints, d => Assert.InRange(d, -5f, 5f));
        ctx.Services.Projects.Undo();
        map.RefreshEdits();
        Assert.All(Offsets(road).Joints, d => Assert.InRange(d, 290f, 310f));
        ctx.Services.Projects.Redo();
        map.RefreshEdits();
        Assert.All(Offsets(road).Joints, d => Assert.InRange(d, -5f, 5f));
        var drawn = WorldPieces(road);
        map.SelectedActor = Now(road);
        for (var i = 0; i < 100 && map.ShapeHandles?.Pieces is null; i++)
        {
            await Task.Delay(100);
        }

        Assert.Equal(map.Bends[Now(road).SelectableId], map.ShapeHandles!.Pieces!); // the Shape panel's curve line runs through the drawn pieces

        // Split in two: two welded roads where the one was, each with its joints on the ground.
        map.SelectedActor = Now(road);
        map.SplitShapeCommand.Execute(null);
        var state = project.State;
        var second = map.AllActors.Single(a => a.IsAdded && a.Name != road.Name);
        var (a, b) = (WorldPieces(road), WorldPieces(second));
        output.WriteLine($"split: {a.Count} + {b.Count} pieces, ends {FVector.Distance(a[^1].EndPos, b[0].StartPos):0.00} cm apart, the parts within {Apart(drawn, [.. a, .. b]):0.0} cm of the road");
        Assert.Equal(drawn.Count, a.Count + b.Count);
        Assert.True(FVector.Distance(a[^1].EndPos, b[0].StartPos) < 0.5f);
        Assert.True(Apart(drawn, [.. a, .. b]) < 5f);
        Assert.All(Offsets(road).Joints.Concat(Offsets(second).Joints), d => Assert.InRange(d, -5f, 5f));

        // The export writes each piece where the Map draws it, and its collision lies on the drawn road; the dedicated server's
        // cook (its own paks, as the studio's export opens them) writes the same pieces.
        var meshes = new BendSupport(catalog);
        var info = meshes.Describe(Road)!;
        var options = new ExportOptions { OutputDirectory = ctx.Combine("out"), WritePak = false, BendMeshes = meshes.Describe };
        var client = await new ProjectExporter().ExportAsync(project, catalog, options);
        var server = client;
        if (Environment.GetEnvironmentVariable("SCUM_SERVER_PAKS") is { Length: > 0 } serverPaks && Directory.Exists(serverPaks))
        {
            using var dedicated = AssetCatalog.OpenPaks(serverPaks, new AssetCatalogOptions { AesKey = AesKeyText.FromEnvironmentOrStore() });
            server = await new ProjectExporter().ExportAsync(project, dedicated, options with { OutputDirectory = ctx.Combine("server"), ClientCatalog = catalog }, ProjectSourceRole.Server);
        }
        else
        {
            output.WriteLine("SCUM_SERVER_PAKS not set: the server's cook was not checked.");
        }

        foreach (var w in client.Warnings.Concat(server.Warnings).Where(w => w.Contains(road.Name, StringComparison.Ordinal) || w.Contains(second.Name, StringComparison.Ordinal)))
        {
            output.WriteLine("warning: " + w);
        }

        var mesh = MeshExtractor.ExtractStaticMesh(ctx.Services.Workspace.Catalog!.LoadObject<UStaticMesh>(Road), 0);
        foreach (var item in new[] { road, second })
        {
            var level = ((AddStaticMeshActorOp)state.AddedActors[Now(item).Reference]).Level;
            var view = map.Bends[Now(item).SelectableId];
            var rootWorld = map.Clones.Single(c => c.Id == Now(item).SelectableId).RootWorld;
            var written = Pieces(client.StagingDirectory, [level, .. tiles], item.Name);
            var cooked = Pieces(server.StagingDirectory, [level, .. tiles], item.Name);
            Assert.Equal(view.Count, written.Count);
            Assert.Equal(written.Select(p => p.Name), cooked.Select(p => p.Name));
            for (var i = 0; i < view.Count; i++)
            {
                var (v, w) = (view[i], written[i]);
                Assert.True(FVector.Distance(v.StartPos, w.Spline.StartPos) < 0.1f && FVector.Distance(v.EndPos, w.Spline.EndPos) < 0.1f, $"{w.Name}: {w.Spline.StartPos} .. {w.Spline.EndPos} vs {v.StartPos} .. {v.EndPos}");
                Assert.True(FVector.Distance(v.StartTangent, w.Spline.StartTangent) < 0.1f && FVector.Distance(v.EndTangent, w.Spline.EndTangent) < 0.1f, $"{w.Name} tangents");
                Assert.True(FVector.Distance(w.World.Translation, rootWorld.Translation) < 0.5f && w.World.Rotation.AngularDistance(rootWorld.Rotation) < 1e-3f, $"{w.Name} stands at {w.World}");
                Assert.Equal(w.Spline, cooked[i].Spline);
                Assert.Equal(w.Boxes, cooked[i].Boxes);
                var deck = RailingProbe.Deck(mesh, w.Boxes, w.Spline, info.Bounds).Where(d => float.IsFinite(d.Rise)).ToList();
                output.WriteLine($"{w.Name}: {w.Boxes.Count} boxes, the road's top {deck.Min(d => d.Rise):0.0} .. {deck.Max(d => d.Rise):0.0} cm under the boxes' top at {deck.Count} points");
                Assert.True(deck.Count > 100);
                Assert.All(deck, d => Assert.InRange(d.Rise, -6f, 6f));
            }
        }

        // Only the farm loaded, as when its level is picked in the World tree (no landscape under the road): Fit to ground, and
        // Follow the ground on a second Map that has read no tile yet, read the tiles from the game files on a worker, saying
        // so on the status line; the Map does not wait for it, and the road is laid on the ground once they are in.
        await Unloaded(follow: false);
        using var secondMap = map = new MapPageViewModel(ctx.Services); // the helpers here read this Map from now on
        await map.LoadCompletion;
        await Unloaded(follow: true);

        async Task Unloaded(bool follow)
        {
            await map.LoadLevelsAsync([Farm]);
            await Bendable(); // the road's mesh comes again for the new scene
            for (var i = 0; i < 300 && !map.Bends.ContainsKey(Now(road).SelectableId); i++)
            {
                await Task.Delay(100);
            }

            var high = Now(road).Actor.WorldTransform;
            Assert.Null(map.PreparedScene!.HeightField?.SampleHeight(high.Translation.X, high.Translation.Y));
            map.ApplyDraggedTransform(Now(road).SelectableId, high with { Translation = high.Translation + new FVector(0f, 0f, 300f) });
            await Bendable();
            var command = follow ? map.FollowGroundCommand : map.FitToGroundCommand;
            Assert.True(command.CanExecute(null));
            var waited = Stopwatch.StartNew();
            command.Execute(null);
            output.WriteLine($"no landscape loaded, {(follow ? "Follow the ground" : "Fit to ground")} returned in {waited.ElapsedMilliseconds} ms, status \"{map.LoadStatus}\"");
            Assert.All(Offsets(road).Joints, d => Assert.InRange(d, 290f, 310f)); // nothing laid yet: the Map did not wait
            Assert.Equal(Loc.T("Map.Ground.Reading"), map.LoadStatus);
            for (var i = 0; i < 600 && map.LoadStatus == Loc.T("Map.Ground.Reading"); i++)
            {
                await Task.Delay(100);
            }

            var read = Offsets(road);
            output.WriteLine($"  the tiles read in {waited.ElapsedMilliseconds} ms: joints {Line(read.Joints)} cm off the full detail");
            Assert.All(read.Joints, d => Assert.InRange(d, -0.5f, 0.5f));
        }

        // How far the ground drawn from every 4th sample (LandscapeExtractor.BuildMesh, step 4) lies from the full detail at (x, y).
        float Drawn(float x, float y)
        {
            var s = surfaces.First(c => c.TryGetQuadCoordinates(x, y, out _, out _));
            s.TryGetQuadCoordinates(x, y, out var qx, out var qy);
            var (n, last) = (s.ComponentSizeQuads, (s.ComponentSizeQuads - 1) / 4 * 4);
            var (x0, y0) = (Math.Min((int)MathF.Max(qx, 0f) / 4 * 4, last), Math.Min((int)MathF.Max(qy, 0f) / 4 * 4, last));
            var (x1, y1) = (Math.Min(x0 + 4, n), Math.Min(y0 + 4, n));
            var (fx, fy) = ((qx - x0) / (x1 - x0), (qy - y0) / (y1 - y0));
            var (a, b, c, d) = (s.HeightAt(x0, y0), s.HeightAt(x1, y0), s.HeightAt(x0, y1), s.HeightAt(x1, y1));
            return (fx + fy <= 1f ? a + (fx * (b - a)) + (fy * (c - a)) : d + ((1f - fx) * (c - d)) + ((1f - fy) * (b - d))) - s.SampleHeight(qx, qy);
        }

        (float Climb, float OffPlane) Unevenness(FVector from, FVector along)
        {
            var heights = Enumerable.Range(0, 61).Select(k => Terrain(from.X + (along.X * k * 100f), from.Y + (along.Y * k * 100f))).ToList();
            if (heights.Any(h => h is null) || heights.Zip(heights.Skip(1)).Any(p => MathF.Abs(p.First!.Value - p.Second!.Value) > 40f))
            {
                return (0f, 0f); // off the loaded ground, or a bank steeper than 40 %
            }

            // How far both ends lie on either side of the middle's height, and how far the ground strays from the best straight
            // line through it (least squares).
            var h = heights.Select(v => v!.Value).ToArray();
            var (a, b) = (h[0] - h[30], h[60] - h[30]);
            var slope = Enumerable.Range(0, 61).Sum(k => (k - 30f) * h[k]) / Enumerable.Range(0, 61).Sum(k => (k - 30f) * (k - 30f));
            var mean = h.Average();
            return (a * b < 0f ? MathF.Min(MathF.Abs(a), MathF.Abs(b)) : 0f, Enumerable.Range(0, 61).Max(k => MathF.Abs(h[k] - (mean + (slope * (k - 30f))))));
        }

        (List<float> Joints, float Low, float High, float Under) Offsets(ActorItemViewModel item)
        {
            var pieces = WorldPieces(item);
            var joints = pieces.Select(p => p.StartPos).Append(pieces[^1].EndPos).Select(Off).ToList();
            var along = pieces.SelectMany(p => Enumerable.Range(1, 15).Select(k => SplineMeshDeformer.SplineEvalPos(p.StartPos, p.StartTangent, p.EndPos, p.EndTangent, k / 16f))).Select(Off).ToList();
            return (joints, along.Min(), along.Max(), 100f * along.Count(d => d < -10f) / along.Count);

            float Off(FVector p) => p.Z + bounds.Min.Z - Terrain(p.X, p.Y)!.Value;
        }

        List<SplineMeshParams> WorldPieces(ActorItemViewModel item)
        {
            var id = Now(item).SelectableId;
            var rootWorld = map.Clones.Single(c => c.Id == id).RootWorld;
            return map.Bends[id].Select(p => p with
            {
                StartPos = rootWorld.TransformPosition(p.StartPos),
                EndPos = rootWorld.TransformPosition(p.EndPos),
                StartTangent = rootWorld.TransformVector(p.StartTangent),
                EndTangent = rootWorld.TransformVector(p.EndTangent),
            }).ToList();
        }

        ActorItemViewModel Now(ActorItemViewModel item) => map.AllActors.First(x => x.IsAdded && x.Name == item.Name);

        async Task Bendable()
        {
            map.SelectedActor = Now(road);
            for (var i = 0; i < 300 && !map.CanBend; i++)
            {
                await Task.Delay(100); // the materials are checked on a worker
            }

            Assert.True(map.CanBend, map.BendNote);
        }

        async Task WaitForMesh()
        {
            for (var i = 0; i < 300 && !scene.Meshes.ContainsKey(Road) && !map.ExtraMeshes.Any(m => string.Equals(m.Asset.MeshPath, Road, StringComparison.OrdinalIgnoreCase)); i++)
            {
                await Task.Delay(100);
            }
        }
    }

    private static string Line(IEnumerable<float> values) => string.Join(", ", values.Select(v => v.ToString("0.0")));

    /// <summary>How far (cm) one chain of pieces strays at most from the other, and back.</summary>
    private static float Apart(IReadOnlyList<SplineMeshParams> a, IReadOnlyList<SplineMeshParams> b)
    {
        static List<FVector> Points(IReadOnlyList<SplineMeshParams> pieces) =>
            pieces.SelectMany(p => Enumerable.Range(0, 48).Select(k => SplineMeshDeformer.SplineEvalPos(p.StartPos, p.StartTangent, p.EndPos, p.EndTangent, k / 48f)))
                .Append(pieces[^1].EndPos).ToList();
        static float From(FVector q, List<FVector> line) => Enumerable.Range(0, line.Count - 1).Min(i =>
        {
            var (p0, d) = (line[i], line[i + 1] - line[i]);
            return FVector.Distance(q, p0 + (d * Math.Clamp(FVector.Dot(q - p0, d) / MathF.Max(FVector.Dot(d, d), 1e-6f), 0f, 1f)));
        });
        var (pa, pb) = (Points(a), Points(b));
        return MathF.Max(pb.Max(q => From(q, pa)), pa.Max(q => From(q, pb)));
    }

    private sealed record Piece(string Name, FTransform World, SplineMeshParams Spline, IReadOnlyList<CollisionBox> Boxes);

    /// <summary>The written pieces of <paramref name="actor"/> (its own name first, then _2, _3 ...) in whichever staged level holds them.</summary>
    private static List<Piece> Pieces(string staging, IReadOnlyList<string> levels, string actor)
    {
        using var written = AssetCatalog.OpenLoose(staging);
        foreach (var level in levels.Where(written.PackageExists))
        {
            var document = LevelDocument.Load(new Cue4ParseLevelReader(written), level);
            var actors = document.Actors.Where(a => a.Name == actor || (a.Name.StartsWith(actor + "_", StringComparison.Ordinal) && int.TryParse(a.Name[(actor.Length + 1)..], out _)))
                .OrderBy(a => a.Name == actor ? 1 : int.Parse(a.Name[(actor.Length + 1)..], System.Globalization.CultureInfo.InvariantCulture)).ToList();
            if (actors.Count == 0)
            {
                continue;
            }

            var setups = written.LoadPackage(level).GetExports().OfType<UBodySetup>().ToList();
            return actors.Select(a =>
            {
                var component = a.FindComponent("SplineMeshComponent0")!;
                var setup = setups.Single(s => s.Outer?.Name == "SplineMeshComponent0" && s.Outer.Outer?.Name == a.Name);
                return new Piece(a.Name, a.WorldTransform, component.SplineMesh!, MeshCollision.Boxes(setup));
            }).ToList();
        }

        return [];
    }
}
