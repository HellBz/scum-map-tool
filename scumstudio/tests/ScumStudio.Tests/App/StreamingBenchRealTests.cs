using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;
using ScumStudio.App.ViewModels;
using ScumStudio.Core.Abstractions;
using ScumStudio.Core.Mathematics;
using ScumStudio.Core.Settings;
using ScumStudio.Level.World;
using ScumStudio.Pak;
using ScumStudio.Rendering;
using ScumStudio.Rendering.Cameras;
using ScumStudio.Rendering.Context;
using ScumStudio.Rendering.Gl;
using ScumStudio.Rendering.Resources;
using ScumStudio.Rendering.Targets;
using ScumStudio.Tests.Rendering;
using ScumStudio.Viewport;
using Xunit.Abstractions;

namespace ScumStudio.Tests.App;

/// <summary>
/// BENCHMARK (owner: "it stutters while I fly over the map"). Whole-island mode on the real game files and OpenGL: the
/// levels around the start load first (the cold first view, timed on its own), then the camera flies from the B_4 outpost
/// north into A_4 and west towards A_3 (30 m over the ground, a fixed speed in real time; r41: other routes, see Bench*),
/// the map page streams the levels around it as the app does (<see cref="MapPageViewModel.UpdateWorldCamera"/> twice a
/// second, the load's continuations run on the frame thread like Avalonia's UI thread) and every frame is drawn offscreen
/// the way <c>LevelViewport</c> draws it (island backdrop, then the levels). Prints p50/p95/max frame time, every frame over
/// 50 ms and each streaming step (levels in/out, read and prepare on the worker, show/upload/apply/first draw on the frame
/// thread, GC pause); asserts only that the flight streamed. Real game files only (<c>SCUM_PAKS</c>); keeps its data folder
/// (the island terrain cache) in the temp folder between runs. Run it with the app's collector:
/// <c>DOTNET_gcServer=1 DOTNET_GCDynamicAdaptationMode=1</c>.
/// </summary>
[Collection(GlCollection.Name)]
public sealed class StreamingBenchRealTests(ITestOutputHelper output)
{
    private const float SpeedCmPerSecond = 8_000f; // 80 m/s: the drone flying fast
    private const float HeightCm = 3_000f;
    private const int Width = 1280;
    private const int Height = 720;
    private static readonly ScumStudio.Rendering.SceneGraph.Scene EmptyScene = new();

    [GlFact]
    public void FlyingFromB4IntoA4AndA3IsTimed() => Fly("forest", debug: false);

    /// <summary>
    /// D03 (AMD cards crash as areas load, "most at POIs with mechs and military stuff"): the same flight into the A_4
    /// airfield on a debug context, drawn as the Map draws (4 samples, sun shadows, a pick now and then), with the driver's
    /// debug output at every severity: the real game's meshes and textures streaming in and out must leave no error,
    /// undefined behaviour or portability message.
    /// </summary>
    [GlFact]
    public void FlyingIntoTheAirfieldOnADebugContextLeavesTheDriverNothingToReport() => Fly("forest", debug: true);

    /// <summary>
    /// The release benchmark (r41), only with <c>SCUMSTUDIO_BENCH=1</c>; run one route per test run (Release build) so the
    /// peak memory is the route's own: the inland forest from the B_4 outpost to A_3 at Ultra (the owner's stutter of
    /// 2026-10-12), across the town of Samobor (D_4) and across the D_0 TV base with its mechs at the default Balanced.
    /// Each ends with a BENCH line to compare between builds.
    /// </summary>
    [GlFact]
    public void BenchInlandForestAtUltra() => Bench("forest", RenderQuality.Ultra);

    [GlFact]
    public void BenchAcrossSamobor() => Bench("town", RenderQuality.Balanced);

    [GlFact]
    public void BenchOverTheD0TvBase() => Bench("tvbase", RenderQuality.Balanced);

    private void Bench(string route, RenderQuality quality)
    {
        if (Environment.GetEnvironmentVariable("SCUMSTUDIO_BENCH") == "1")
        {
            Fly(route, debug: false, quality);
        }
    }

    /// <summary>
    /// The flight's turning points (Z: the lowest the camera flies): the forest route, or west to east across the middle of
    /// the box around a place's levels (the town: Samobor's D_4_Samobor* levels; the TV base: the TV_Base levels of cell
    /// D_0), from 1.5 km before it to 1.5 km after it, so the place streams in on the way.
    /// </summary>
    private static FVector[] PathOf(string route, WorldIndex world)
    {
        var place = route switch
        {
            "town" => world.Packages.Where(p => p.Name.StartsWith("D_4_Samobor", StringComparison.OrdinalIgnoreCase)),
            "tvbase" => world.InCell(new MapCell('D', 0)).Where(p => p.Name.Contains("TV_Base", StringComparison.OrdinalIgnoreCase)),
            _ => null,
        };
        if (place is not null)
        {
            var tiles = place.Where(p => p.IsContentLevel && p.Tile is { BoundsValid: true }).Select(p => p.Tile!).ToList();
            Assert.True(tiles.Count > 0, $"no levels with bounds for the {route} route");
            var (min, max) = (tiles.Select(t => t.BoundsMin).Aggregate(FVector.Min), tiles.Select(t => t.BoundsMax).Aggregate(FVector.Max));
            var y = (min.Y + max.Y) * 0.5f;
            return [new(min.X - 150_000f, y, min.Z), new(max.X + 150_000f, y, min.Z)]; // no lower than the place (the D_0 base stands on a mountain the backdrop's heights miss)
        }

        // From the middle of the B_4 outpost to the middle of A_4, then west to the A_3/A_4 border.
        var outpost = world.Packages.Single(p => p.PackagePath.EndsWith("/B_4_Outpost", StringComparison.OrdinalIgnoreCase)).Tile!;
        return [((outpost.BoundsMin + outpost.BoundsMax) * 0.5f) with { Z = 0f }, new(466_800f, -447_600f, 0f), new(314_400f, -447_600f, 0f)];
    }

    private void Fly(string route, bool debug, RenderQuality quality = RenderQuality.Balanced)
    {
        if (Environment.GetEnvironmentVariable("SCUM_PAKS") is not { Length: > 0 } paks || !Directory.Exists(paks))
        {
            return; // needs the real game files
        }

        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                FrameThread.Run(() => FlyAsync(paks, route, debug, quality));
            }
            catch (Exception ex)
            {
                error = ex;
            }
        }, 16 << 20);
        thread.Start();
        thread.Join();
        if (error is not null)
        {
            ExceptionDispatchInfo.Throw(error);
        }
    }

    private async Task FlyAsync(string paks, string route, bool debug, RenderQuality quality)
    {
        if (Environment.GetEnvironmentVariable("SCUMSTUDIO_BENCH_SLL") == "1")
        {
            System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.SustainedLowLatency;
        }

        var root = Path.Combine(Path.GetTempPath(), "scumstudio-streambench");
        using var services = ScumStudio.App.Services.AppServices.Create(new ScumStudio.App.Services.AppServicesOptions
        {
            DataDirectory = Path.Combine(root, "data"), // kept: the island terrain cache makes the next run start in seconds
            Dispatcher = new ScumStudio.App.Services.InlineUiDispatcher(),
            LogToFile = false,
            LogToConsole = false,
            ToastLifetime = null,
            LocatorFactory = logger => new ScumStudio.Core.Games.GameLocator(new ScumStudio.Core.Games.GameLocatorOptions { SteamRoots = [Path.Combine(root, "no-steam")], ServerSearchRoots = [] }, logger),
            KeyFinder = _ => Task.FromResult<string?>(null),
            ProjectsFolder = Path.Combine(root, "projects"),
        });
        services.Keys.Set(AesKeyText.FromEnvironmentOrStore()!);
        services.UpdateSettings(s => s with { GamePaksFolder = paks, Ui = s.Ui with { RenderQuality = Enum.TryParse<RenderQuality>(Environment.GetEnvironmentVariable("SCUMSTUDIO_BENCH_QUALITY"), out var q) ? q : quality } });
        await services.Workspace.ConnectAsync(ProgressSink.Null);
        using var map = new MapPageViewModel(services);
        await map.LoadCompletion;
        var world = map.World!;
        await map.OpenWholeIslandAsync();
        var farClock = Stopwatch.StartNew();
        if (map.FarModelsLoading is { } far)
        {
            await far; // the game's far models join the island once, before the flight (their load is not a streaming step)
        }

        var backdropScene = map.WorldBackdrop ?? throw new InvalidOperationException("no island backdrop");
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"island backdrop: {backdropScene.Placements.Count:N0} placements (far models waited {farClock.Elapsed.TotalSeconds:0.0} s), render distance {map.RenderDistance} sectors of {map.SectorSizeCm / 100f:0} m"));

        var path = PathOf(route, world);
        var start = path[0];
        if (debug)
        {
            path = [.. path, path[1], start]; // and back: what streamed out must leave the GPU (D03: "every 2 minutes")
        }

        var legs = Enumerable.Range(0, path.Length - 1).Select(i => FVector.Distance(path[i] with { Z = 0f }, path[i + 1] with { Z = 0f })).ToArray();
        var length = legs.Sum();
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"route {route}: {string.Join(" -> ", path.Select(p => $"({p.X:0}, {p.Y:0})"))}; flight {length / 100f:0} m at {SpeedCmPerSecond / 100f:0} m/s, quality {map.RenderQuality} (radius {map.Quality.StreamRadiusCm / 100f:0} m), {Width}x{Height}, server GC {System.Runtime.GCSettings.IsServerGC} (DATAS {Environment.GetEnvironmentVariable("DOTNET_GCDynamicAdaptationMode") ?? "-"}), viewport: {ViewportReplica.Mode}"));

        using var context = OffscreenGlContext.Create(Width, Height, debug);
        using var capture = debug ? GlDebugOutput.Capture(context.Gl) : null;
        using var renderer = new SceneRenderer(context);
        using var target = renderer.CreateTarget(Width, Height, samples: debug ? 4 : 1); // the Map's anti-aliased target
        var preset = map.Quality;
        renderer.Settings = renderer.Settings with
        {
            ShowGrid = true, ObjectDrawDistance = preset.ObjectDistanceCm, LodBias = preset.LodBias, CullPixelSize = preset.CullPixels, Shadows = debug,
        };
        var detailSettings = renderer.Settings;
        var backdropSettings = FrameBudget.Backdrop(detailSettings, map.RenderDistance, map.SectorSizeCm); // as LevelViewport draws the island
        using var view = new ViewportReplica(renderer);
        view.ShowBackdrop(backdropScene);
        var camera = new FlyCamera();
        camera.SetClipRange(10f, 3_000_000f);
        camera.Position = UeToGl.Point(start with { Z = MathF.Max(backdropScene.HeightField?.SampleHeight(start.X, start.Y) ?? 0f, start.Z) + HeightCm });
        renderer.Render(target, view.Backdrop!.Scene, camera); // the driver compiles its shaders on the first frame: not part of the flight
        context.Gl.Finish();

        // The levels around the start load before the flight, as a user waits for them after opening the Map: the cold
        // first view, timed on its own, and a flight whose steps are the streaming that follows (comparable between builds).
        var firstView = Stopwatch.StartNew();
        var (firstPause, firstAllocated) = (GC.GetTotalPauseDuration(), GC.GetTotalAllocatedBytes());
        map.UpdateWorldCamera(UeToGl.ToUePoint(camera.Position));
        PreparedLevelScene? shown = null;
        var (loadedAt, firstUpload) = (TimeSpan.Zero, string.Empty);
        while (map.IsLoadingLevel || (map.PreparedScene is { } ready && !ReferenceEquals(ready, shown)))
        {
            Assert.True(firstView.Elapsed < TimeSpan.FromMinutes(10), "the levels around the start never showed");
            FrameThread.RunPending();
            loadedAt = map.IsLoadingLevel ? firstView.Elapsed : loadedAt;
            if (!map.IsLoadingLevel && map.PreparedScene is { } scene && view.Frame(scene, map) is { } upload)
            {
                (shown, firstUpload) = (scene, upload.Detail);
            }

            renderer.Settings = backdropSettings; // the view keeps drawing meanwhile (the staging goes a few ms a frame)
            renderer.Render(target, view.Backdrop!.Scene, camera);
            renderer.Settings = detailSettings;
            context.Gl.Finish();
        }

        var firstLoad = shown is null ? null : map.LastLoadTimings;
        var firstLine = string.Create(CultureInfo.InvariantCulture,
            $"first view {firstView.Elapsed.TotalSeconds:0.0} s ({shown?.Documents.Count ?? 0} levels: read {firstLoad?.ReadMs ?? 0:0} prepare {firstLoad?.PrepareMs ?? 0:0} ms, loaded at {loadedAt.TotalSeconds:0.0} s, {(GC.GetTotalAllocatedBytes() - firstAllocated) >> 20} MB allocated, GC pause {(GC.GetTotalPauseDuration() - firstPause).TotalMilliseconds:0} ms)");
        output.WriteLine(firstLine + $"; upload: {firstUpload}");

        var frames = new List<double>();
        var motion = new FrameClock(); // r37: the step LevelViewport moves the camera by (Smooth camera), against the raw interval
        var (rawSteps, smoothSteps) = (new List<double>(), new List<double>());
        var slow = new List<string>();
        var gpu = new List<(int Meshes, long MeshBytes, int Textures, long TextureBytes)>(); // alive after each streaming step (debug run)
        var steps = new List<string>();
        var clock = Stopwatch.StartNew();
        var flown = 0f;
        var nextCheck = 0.0;
        var loads = new List<MapPageViewModel.LoadTimings>(); // every load the page finished, shown or overtaken by the next
        var bakes = new List<double>(); // and the ground bake of its new tiles (ms)
        var rebuilds = new List<BatchRebuild>(); // every batch rebuild a frame did (the staged uploads change the scene for frames after a step)
        var loadLines = new List<string>();
        var (seenLoad, loadStart) = (map.LastLoadTimings, -1.0);
        var gcPause = GC.GetTotalPauseDuration();
        var gen2 = GC.CollectionCount(2);
        var allocatedBefore = GC.GetTotalAllocatedBytes();
        var (flightPause, flightAllocated, flightGen) = (gcPause, allocatedBefore, (GC.CollectionCount(0), GC.CollectionCount(1), gen2));
        var shownLevels = (shown?.Documents.Select(d => d.PackagePath) ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (debug && shown is not null)
        {
            gpu.Add((GpuMesh.Live.Count, GpuMesh.Live.Bytes, GpuTexture.Live.Count, GpuTexture.Live.Bytes)); // where it sets off
        }

        while (true)
        {
            var frameStart = clock.Elapsed.TotalSeconds;
            var cameraStep = motion.Step(frameStart);
            if (motion.LastInterval > 0)
            {
                rawSteps.Add(motion.LastInterval);
                smoothSteps.Add(cameraStep);
            }

            var at = PointAt(path, legs, flown);
            var ahead = PointAt(path, legs, MathF.Min(length, flown + 1_000f)) - at;
            var ground = MathF.Max(backdropScene.HeightField?.SampleHeight(at.X, at.Y) ?? 0f, at.Z);
            camera.Position = UeToGl.Point(at with { Z = ground + HeightCm });
            camera.Yaw = MathF.Atan2(ahead.Y, ahead.X) * (180f / MathF.PI);
            camera.Pitch = -15f;

            // The map page's half-second timer, then the dispatcher's queued jobs (a finished load shows its scene here).
            var ui = Stopwatch.StartNew();
            if (frameStart >= nextCheck)
            {
                nextCheck = frameStart + 0.5;
                map.UpdateWorldCamera(UeToGl.ToUePoint(camera.Position));
            }

            FrameThread.RunPending();
            var uiMs = ui.Elapsed.TotalMilliseconds;
            if (!ReferenceEquals(map.LastLoadTimings, seenLoad) && map.LastLoadTimings is { } finished)
            {
                loads.Add(finished);
                bakes.Add(map.PreparedScene?.TerrainBakeTime.TotalMilliseconds ?? 0);
                loadLines.Add(string.Create(CultureInfo.InvariantCulture,
                    $"{loadStart,5:0.0}-{frameStart,5:0.0}s {map.PreparedScene?.Documents.Count,3} levels: read {finished.ReadMs,5:0} ms ({finished.ReadMb,5} MB), prepare {finished.PrepareMs,5:0} ms ({finished.PrepareMb,5} MB; ground bake {bakes[^1],5:0} ms), show {finished.ShowMs,3:0} ms"));
                seenLoad = finished;
            }

            loadStart = map.IsLoadingLevel ? (loadStart < 0 ? frameStart : loadStart) : -1.0;

            // LevelViewport.OnOpenGlRender: a new scene is uploaded and the page's state applied, then the frame is drawn.
            string? step = null;
            if (map.PreparedScene is { } prepared && view.Frame(prepared, map) is { } upload)
            {
                var levels = prepared.Documents.Select(d => d.PackagePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var cameIn = levels.Count(l => !shownLevels.Contains(l));
                var wentOut = shownLevels.Count(l => !levels.Contains(l));
                shown = prepared;
                shownLevels = levels;
                var load = map.LastLoadTimings;
                step = string.Create(CultureInfo.InvariantCulture,
                    $"+{cameIn,2} -{wentOut,2} = {levels.Count,3} levels {prepared.Placements.Count,7:N0} placements | worker: read {load?.ReadMs,6:0} prepare {load?.PrepareMs,6:0} ms, allocating {load?.ReadMb}+{load?.PrepareMb} MB | frame thread: show {load?.ShowMs,5:0} upload {upload.UploadMs,5:0} ({upload.Detail}) apply {upload.ApplyMs,5:0}");
                var allocated = GC.GetTotalAllocatedBytes();
                step += string.Create(CultureInfo.InvariantCulture, $" | {(allocated - allocatedBefore) >> 20} MB allocated since the last step |");
                if (debug)
                {
                    var (meshCount, meshBytes) = GpuMesh.Live;
                    var (textureCount, textureBytes) = GpuTexture.Live;
                    gpu.Add((meshCount, meshBytes, textureCount, textureBytes));
                    step += string.Create(CultureInfo.InvariantCulture, $" GPU: {meshCount} meshes {meshBytes >> 20} MB, {textureCount} textures {textureBytes >> 20} MB, {FreeVideoMemoryMb(context.Gl)} MB free |");
                }

                allocatedBefore = allocated;
            }

            var rebuildBefore = renderer.LastRebuild;
            var draw = Stopwatch.StartNew();
            renderer.Settings = backdropSettings;
            renderer.Render(target, view.Backdrop!.Scene, camera);
            renderer.Settings = detailSettings;
            var stats = renderer.Render(target, view.Level?.Scene ?? EmptyScene, camera, clear: false);
            if (debug && frames.Count % 30 == 0 && view.Level is { } pickable)
            {
                _ = renderer.Pick(target, pickable.Scene, camera, Width / 2, Height / 2, radius: 4); // a click on the Map
            }

            var drawCpuMs = draw.Elapsed.TotalMilliseconds;
            if (!ReferenceEquals(renderer.LastRebuild, rebuildBefore) && renderer.LastRebuild is { } rebuilt)
            {
                rebuilds.Add(rebuilt);
            }

            context.Gl.Finish();
            var drawMs = draw.Elapsed.TotalMilliseconds;
            var frameMs = (clock.Elapsed.TotalSeconds - frameStart) * 1000.0;
            var pause = GC.GetTotalPauseDuration();
            var pauseMs = (pause - gcPause).TotalMilliseconds;
            gcPause = pause;
            var collections = GC.CollectionCount(2) - gen2;
            gen2 += collections;
            frames.Add(frameMs);
            if (step is not null)
            {
                steps.Add(string.Create(CultureInfo.InvariantCulture, $"{frameStart,5:0.0}s {step} first draw {drawMs,5:0} (cpu {drawCpuMs:0}){Rebuild(ReferenceEquals(renderer.LastRebuild, rebuildBefore) ? null : renderer.LastRebuild)} | frame {frameMs,5:0} ms (gc pause {pauseMs:0} ms)"));
            }

            if (frameMs > 50.0)
            {
                slow.Add(string.Create(CultureInfo.InvariantCulture,
                    $"{frameStart,5:0.0}s frame {frameMs,5:0} ms: ui {uiMs,5:0} draw {drawMs,5:0} gc pause {pauseMs,4:0} ms ({collections} gen2; last GC: {LastGc()}) {stats.Instances:N0} drawn{(step is null ? string.Empty : " [streaming step]")}"));
            }

            if (flown >= length && !map.IsLoadingLevel && ReferenceEquals(map.PreparedScene, shown))
            {
                break;
            }

            flown = MathF.Min(length, (float)(clock.Elapsed.TotalSeconds * SpeedCmPerSecond));
        }

        var (flightMb, flightPauseMs) = ((GC.GetTotalAllocatedBytes() - flightAllocated) >> 20, (GC.GetTotalPauseDuration() - flightPause).TotalMilliseconds);
        var sorted = frames.Order().ToList();
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{frames.Count} frames in {clock.Elapsed.TotalSeconds:0.0} s: p50 {Percentile(sorted, 0.50):0.0} ms, p95 {Percentile(sorted, 0.95):0.0} ms, p99 {Percentile(sorted, 0.99):0.0} ms, worst {sorted[^1]:0} ms; {frames.Count(f => f > 50.0)} frames over 50 ms, {frames.Count(f => f > 100.0)} over 100 ms; {steps.Count} streaming steps"));
        long peakMb;
        using (var process = Process.GetCurrentProcess())
        {
            peakMb = process.PeakWorkingSet64 >> 20;
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"peak working set {peakMb} MB, GC pauses {GC.GetTotalPauseDuration().TotalMilliseconds:0} ms in all, {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)} collections (gen0/1/2)"));
        }

        // One line per run to compare builds: frames, the worker's streaming steps, what the flight made the collector do.
        var worst = loads.DefaultIfEmpty(new MapPageViewModel.LoadTimings(0, 0, 0, 0, 0)).ToList();
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"BENCH {route} {map.RenderQuality}: {firstLine} | {frames.Count} frames p50 {Percentile(sorted, 0.50):0.0} p95 {Percentile(sorted, 0.95):0.0} p99 {Percentile(sorted, 0.99):0.0} worst {sorted[^1]:0} ms, {frames.Count(f => f > 50.0)} over 50 ms | {loads.Count} steps: read {loads.Sum(l => l.ReadMs):0} ms (worst {worst.Max(l => l.ReadMs):0}), prepare {loads.Sum(l => l.PrepareMs):0} ms (worst {worst.Max(l => l.PrepareMs):0}; ground bake {bakes.Sum():0} ms, worst {bakes.DefaultIfEmpty(0).Max():0}), show {loads.Sum(l => l.ShowMs):0} ms, {loads.Sum(l => l.ReadMb + l.PrepareMb)} MB allocated (worst step {worst.Max(l => l.ReadMb + l.PrepareMb)}) | frame thread: {rebuilds.Count} batch builds {rebuilds.Sum(r => r.BuildMs):0} ms (worst {rebuilds.Select(r => r.BuildMs).DefaultIfEmpty(0).Max():0}), sent in {rebuilds.Sum(r => r.UploadMs):0} ms | flight {flightMb} MB allocated, GC pause {flightPauseMs:0} ms, gen0/1/2 {GC.CollectionCount(0) - flightGen.Item1}/{GC.CollectionCount(1) - flightGen.Item2}/{GC.CollectionCount(2) - flightGen.Item3} | peak working set {peakMb} MB"));

        var frameMean = frames.Average();
        var frameSpread = Math.Sqrt(frames.Sum(f => (f - frameMean) * (f - frameMean)) / frames.Count);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"frame time {frameMean:0.0} ms, standard deviation {frameSpread:0.0} ms; camera step per frame (r37 Smooth camera): raw interval spread {Spread(rawSteps):P1}, FrameClock {Spread(smoothSteps):P1}"));
        Assert.True(Spread(smoothSteps) <= Spread(rawSteps), "the smoothed camera steps vary more than the frame times");
        output.WriteLine("Loads (start-end in flight time):");
        loadLines.ForEach(output.WriteLine);
        output.WriteLine("Streaming steps:");
        steps.ForEach(output.WriteLine);
        output.WriteLine("Frames over 50 ms:");
        slow.ForEach(output.WriteLine);
        Assert.True(steps.Count >= (route == "forest" ? 3 : 1), $"{steps.Count} streaming steps"); // a place is crossed in a load or two
        if (capture is not null)
        {
            var messages = capture.Messages;
            output.WriteLine($"Driver messages: {messages.Count}, problems: {capture.Problems.Count} ({renderer.Info})");
            foreach (var group in messages.GroupBy(m => (m.Type, m.Severity, m.Id)).OrderByDescending(g => g.First().IsProblem))
            {
                output.WriteLine($"{group.Count(),6}x {group.First()}");
            }

            Assert.True(capture.Problems.Count == 0, string.Join(Environment.NewLine, capture.Problems.Distinct().Take(20)));

            // Back where it started: what streamed out went from the GPU too (a leak would grow step after step).
            var (first, last, most) = (gpu[0], gpu[^1], gpu.Max(g => g.TextureBytes + g.MeshBytes));
            output.WriteLine($"GPU at the first step {first}, at the last {last}, most {most >> 20} MB");
            Assert.True(last.TextureBytes + last.MeshBytes <= (first.TextureBytes + first.MeshBytes) * 5 / 4,
                $"back at the start the GPU holds {(last.TextureBytes + last.MeshBytes) >> 20} MB, {(first.TextureBytes + first.MeshBytes) >> 20} MB when it set off");
        }
    }

    private static string Rebuild(BatchRebuild? rebuild) => rebuild is null
        ? string.Empty
        : string.Create(CultureInfo.InvariantCulture, $" ({(rebuild.Partial ? "partial" : "full")} batch build {rebuild.BuildMs:0} ms, sent {rebuild.Batches} batches / {rebuild.Instances:N0} instances in {rebuild.UploadMs:0} ms)");

    private static string LastGc()
    {
        var info = GC.GetGCMemoryInfo(GCKind.Any);
        return string.Create(CultureInfo.InvariantCulture,
            $"gen{info.Generation}{(info.Compacted ? " compacting" : string.Empty)}{(info.Concurrent ? " background" : string.Empty)} pause {(info.PauseDurations.Length > 0 ? info.PauseDurations[0].TotalMilliseconds : 0):0} ms, promoted {info.PromotedBytes >> 20} MB, heap {info.HeapSizeBytes >> 20} MB");
    }

    /// <summary>NVX_gpu_memory_info's free video memory in MB, or -1 on a driver without it.</summary>
    private static long FreeVideoMemoryMb(Silk.NET.OpenGL.GL gl) =>
        GlInfo.HasExtension(gl, "GL_NVX_gpu_memory_info") ? gl.GetInteger((Silk.NET.OpenGL.GetPName)0x9049) / 1024 : -1; // CURRENT_AVAILABLE_VIDMEM_NVX, KB

    /// <summary>Standard deviation over mean (0 for fewer than two values).</summary>
    private static double Spread(List<double> values)
    {
        if (values.Count < 2)
        {
            return 0;
        }

        var mean = values.Average();
        return Math.Sqrt(values.Sum(v => (v - mean) * (v - mean)) / values.Count) / mean;
    }

    private static double Percentile(List<double> sorted, double p) => sorted[Math.Clamp((int)Math.Ceiling(p * sorted.Count) - 1, 0, sorted.Count - 1)];

    private static FVector PointAt(FVector[] path, float[] legs, float distance)
    {
        for (var i = 0; i < legs.Length; i++)
        {
            if (distance <= legs[i] || i == legs.Length - 1)
            {
                var t = legs[i] <= 0f ? 1f : Math.Clamp(distance / legs[i], 0f, 1f);
                return path[i] + ((path[i + 1] - path[i]) * t) with { Z = 0f };
            }

            distance -= legs[i];
        }

        return path[^1];
    }

    /// <summary>
    /// The part of <c>LevelViewport.OnOpenGlRender</c> that takes a new scene from the page and applies the page's state to
    /// it: the scene's new meshes and textures staged a few milliseconds a frame, then <see cref="LevelScene.Update"/>; with
    /// <c>SCUMSTUDIO_BENCH_FULL=1</c> the way it was before (the old scene thrown away, the new one uploaded whole at once).
    /// </summary>
    private sealed class ViewportReplica(SceneRenderer renderer) : IDisposable
    {
        private const double StageBudgetMs = 4.0; // LevelViewport.StageBudgetMovingMs: the camera always moves here
        private static readonly bool Full = Environment.GetEnvironmentVariable("SCUMSTUDIO_BENCH_FULL") == "1";
        private readonly GpuMeshCache _cache = new();
        private PreparedLevelScene? _shown;
        private double _stagedMs;
        private int _stagedFrames;

        public LevelScene? Level { get; private set; }

        public LevelScene? Backdrop { get; private set; }

        public static string Mode => Full ? "full re-upload (old)" : "staged + incremental (new)";

        public void ShowBackdrop(PreparedLevelScene island) => Backdrop = LevelSceneUploader.Upload(renderer, island);

        /// <summary>One frame's scene work: null while nothing new is shown, else what showing <paramref name="pending"/> cost.</summary>
        public (double UploadMs, string Detail, double ApplyMs)? Frame(PreparedLevelScene? pending, MapPageViewModel map)
        {
            if (pending is null || ReferenceEquals(pending, _shown))
            {
                return null;
            }

            var clock = Stopwatch.StartNew();
            if (!Full && !(_cache.Stage(renderer, pending, StageBudgetMs) && (Level?.Prebuild(pending) ?? true)))
            {
                _stagedMs += clock.Elapsed.TotalMilliseconds;
                _stagedFrames++;
                return null;
            }

            var staged = string.Create(CultureInfo.InvariantCulture, $"staged {_stagedMs:0} ms over {_stagedFrames} frames, ");
            (_stagedMs, _stagedFrames) = (0, 0);
            clock.Restart();
            if (Full || Level is null)
            {
                Level?.Dispose();
                Level = LevelSceneUploader.Upload(renderer, pending, cache: _cache);
            }
            else
            {
                Level.Update(pending);
            }

            _cache.Trim(renderer);
            _shown = pending;
            var prepared = pending;
            var uploadMs = clock.Elapsed.TotalMilliseconds;
            clock.Restart();
            var level = Level;
            foreach (var (id, pins) in map.PinOverrides)
            {
                level.ReplacePins(id, pins);
            }

            if (map.SelectedInstanceKey is { } instance && instance.SelectableId == map.SelectedActorId)
            {
                level.SelectInstance(instance);
            }
            else
            {
                level.SetSelection(map.SelectedActorId == 0 ? [] : [map.SelectedActorId]);
            }

            level.HighlightAlso(map.KindSelectionIds, map.KindSelectionInstances);
            foreach (var extra in map.ExtraMeshes)
            {
                level.AddMesh(extra);
            }

            foreach (var clone in map.Clones)
            {
                level.AddClone(clone.Id, clone.SourceId, clone.RootWorld, clone.Name, clone.MeshPath, clone.Placements);
            }

            foreach (var (id, rootWorld) in map.ActorTransforms)
            {
                level.SetActorTransform(id, rootWorld);
            }

            level.SetInstanceTransforms(map.InstanceTransforms);
            var hidden = map.HiddenActorIds;
            var hiddenInstances = map.HiddenInstanceKeys;
            var hiddenPins = map.HiddenPinKinds;
            foreach (var node in level.Scene.Nodes)
            {
                var visible = node.SelectableId == 0 || !hidden.Contains(node.SelectableId);
                if (visible && hiddenInstances.Count > 0 && node.Tag is ScenePlacement { InstanceKey: { } key })
                {
                    visible = !hiddenInstances.Contains(key);
                }

                if (visible && hiddenPins.Count > 0 && node.Tag is ScenePlacement pin && SpawnMarkers.KindOfMesh(pin.MeshPath) is { } kind)
                {
                    visible = !hiddenPins.Contains(kind);
                }

                node.Visible = visible;
            }

            // The tiles and far models of the levels drawn in detail are hidden in the backdrop (LevelScene.HideTerrainOf).
            Backdrop!.HideTerrainOf(prepared);

            var t = level.UploadTimings!;
            var detail = staged + string.Create(CultureInfo.InvariantCulture, $"textures {t.TexturesMs:0} meshes {t.MeshesMs:0} ({t.MeshesUploaded} new) nodes {t.NodesMs:0} terrain {t.TerrainMs:0}");
            return (uploadMs, detail, clock.Elapsed.TotalMilliseconds);
        }

        public void Dispose()
        {
            Level?.Dispose();
            Backdrop?.Dispose();
        }
    }

    /// <summary>
    /// A one-thread synchronization context, like Avalonia's UI thread: continuations posted to it run when the frame loop
    /// calls <see cref="RunPending"/> (once a frame), on the thread that draws.
    /// </summary>
    private sealed class FrameThread : SynchronizationContext
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = [];

        [ThreadStatic]
        private static FrameThread? _current;

        public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));

        public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException();

        /// <summary>Runs <paramref name="body"/> on this thread with the context installed, pumping until it completes.</summary>
        public static void Run(Func<Task> body)
        {
            var context = _current = new FrameThread();
            SetSynchronizationContext(context);
            var task = body();
            while (!task.IsCompleted)
            {
                if (context._queue.TryTake(out var item, 20))
                {
                    item.Callback(item.State);
                }
            }

            task.GetAwaiter().GetResult();
        }

        /// <summary>Runs every job queued so far.</summary>
        public static void RunPending()
        {
            var queue = _current!._queue;
            for (var n = queue.Count; n > 0 && queue.TryTake(out var item); n--)
            {
                item.Callback(item.State);
            }
        }
    }
}
