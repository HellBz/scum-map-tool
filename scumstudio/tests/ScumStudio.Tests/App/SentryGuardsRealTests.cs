using CUE4Parse.UE4.Objects.UObject;
using ScumStudio.App.ViewModels;
using ScumStudio.Assets.Catalog;
using ScumStudio.Core.Abstractions;
using ScumStudio.Core.Mathematics;
using ScumStudio.Formats.Packages;
using ScumStudio.Formats.Properties;
using ScumStudio.Level.Editing;
using ScumStudio.Level.Export;
using ScumStudio.Level.Projects;
using ScumStudio.Level.Spawns;
using ScumStudio.Modding.Tuning;
using ScumStudio.Pak;
using Xunit.Abstractions;

namespace ScumStudio.Tests.App;

/// <summary>
/// Discord, a user: "when creating patrols at points of interest, the robots can be replaced with NPCs", then (r39) "When
/// replacing robots with NPCs, NPCs do not appear in the game", then (r41, with 3.6.0) "I duplicated the robot, made NPCs and
/// put them on the towers, but they don't appear". On the real barracks (D_0_Military_Barracks), both flows: the Map's
/// "Robot out, NPC area in" on SentrySpawner_0, and on a duplicate of it moved onto a tower. The export (client, and the
/// server role; this PC's server cook may be another game build, then the export says so and writes no stock-zone edit into
/// it) has the robot (or its copy) gone from the level and from its guarded zone manager's list, a group of posts on the
/// robot's route in the island's spawn data, and the NPC area as a sub-zone of the base's own threat zone (the way the
/// island's NPC-only areas are written) whose own settings spawn only the guard encounter (BP_Guard_Lvl_3/4/5), one at a
/// time; with "this whole place" on, the base's zone itself takes those settings. Undo takes it all back. Real game files
/// only (<c>SCUM_PAKS</c>, key from this PC's store). Whether the game spawns the guards there is not something a file shows.
/// </summary>
public sealed class SentryGuardsRealTests(ITestOutputHelper output)
{
    private const string Barracks = "/Game/ConZ_Files/Maps/The_Island/D_0_Military_Barracks";

    // The barracks' own threat zone settings; the zone's number in the island data changes with game builds (222 in October 2026, 232 in November).
    private const string BaseSettings = "MTZ_POI_Military_Base";

    [Fact]
    public async Task ASentryBecomesNpcGuardPostsInItsOwnGuardZoneAndIsExported()
    {
        if (Environment.GetEnvironmentVariable("SCUM_PAKS") is not { Length: > 0 } paks || !Directory.Exists(paks))
        {
            return; // not asked for
        }

        using var ctx = AppTestContext.Create();
        var (map, project, catalog) = await OpenAsync(ctx, paks);

        // The panel shows on a sentry spawner and reads the game's NPC encounters in the background.
        var sentry = map.AllActors.Single(a => a.Name == "SentrySpawner_0");
        map.SelectedActor = sentry;
        var type = await GuardTypeAsync(map);
        map.GuardPosts = 3;
        var world = sentry.Actor.WorldTransform;
        var posts = NpcGuards.Posts([world.Translation, .. sentry.Actor.PatrolPoints.Select(world.TransformPosition)], 3);

        await map.ReplaceSentriesCommand.ExecuteAsync(null);

        var batch = Assert.IsType<BatchOp>(Assert.Single(project.Journal.Applied).Op);
        Assert.Equal(sentry.Reference, Assert.Single(batch.Ops.OfType<DeleteActorOp>()).Target);
        var copy = Assert.Single(batch.Ops.OfType<CloneAssetOp>());
        Assert.Equal(ZoneCopies.Kind, copy.Kind);
        Assert.Empty(batch.Ops.OfType<SetSpawnChoiceOp>()); // "this whole place" was off
        Assert.True(project.State.IsDeleted(sentry.Reference));
        var baseZone = BaseZoneOf(batch, catalog, posts);

        using var server = OpenServer();
        await ExportAndReadBackAsync(ctx, project, catalog, catalog, ProjectSourceRole.Client, "SentrySpawner_0", 7, posts, baseZone, copy.NewPrimary, placeNpcs: false);
        await ExportAndReadBackAsync(ctx, project, catalog, server ?? catalog, ProjectSourceRole.Server, "SentrySpawner_0", 7, posts, baseZone, copy.NewPrimary, placeNpcs: false);

        // One undo step takes it all back.
        ctx.Services.Projects.Undo();
        Assert.False(project.State.IsDeleted(sentry.Reference));
        Assert.DoesNotContain(project.State.AddedActors.Keys, a => SpawnPlaces.IsStaticData(a.Level));
        Assert.Empty(project.State.AssetClones);
        Assert.Empty(project.State.SubZones);
        Assert.True(project.State.IsEmpty);

        // The whole place: the barracks' eight robots in one step, one guard zone over all their posts.
        map.SelectedActor = map.AllActors.Single(a => a.Name == "SentrySpawner_0");
        map.GuardsWholePlace = true;
        Assert.True(map.HasGuardsOption);
        Assert.Contains("8", map.GuardTargetsText, StringComparison.Ordinal);
        await map.ReplaceSentriesCommand.ExecuteAsync(null);
        var all = Assert.IsType<BatchOp>(project.Journal.Applied[^1].Op);
        Assert.Equal(8, all.Ops.OfType<DeleteActorOp>().Count());
        Assert.Equal(8, all.Ops.OfType<AddSpawnPlaceOp>().Count(a => a.Kind == SpawnPlaceKind.CharacterGroup));
        Assert.DoesNotContain(all.Ops.OfType<AddSpawnPlaceOp>(), a => a.Kind == SpawnPlaceKind.Zone);
        var whole = Assert.Single(all.Ops.OfType<AddSubZoneOp>());
        Assert.Equal(SpawnPlaces.ActorName(SpawnPlaceKind.Zone, baseZone), whole.Zone.Actor);
        Assert.All(all.Ops.OfType<AddSpawnPlaceOp>().Where(a => a.Kind == SpawnPlaceKind.CharacterGroup).SelectMany(a => a.PostsAt(a.Transform)),
            p => Assert.True(whole.SubZone.Contains(p), $"{p} not in {whole.SubZone}"));

        // r41 review: the eight groups dragged north together on the Map (a multi-selection; the new places come in with the
        // island data on the next load), each out of the area: it grows with each of them in turn, in one step (made against the
        // state before the drag, the second group's area edit failed the whole move).
        var groups = all.Ops.OfType<AddSpawnPlaceOp>().Where(a => a.Kind == SpawnPlaceKind.CharacterGroup).ToList();
        await map.LoadLevelsAsync([Barracks]);
        ActorItemViewModel Now(AddSpawnPlaceOp group) => map.AllActors.Single(a => a.Name == group.NewName);
        map.SelectedActor = Now(groups[0]);
        foreach (var group in groups.Skip(1))
        {
            map.ToggleGroup(Now(group).SelectableId, null);
        }

        var lead = Now(groups[0]).Actor.WorldTransform;
        map.ApplyDraggedTransform(Now(groups[0]).SelectableId, lead with { Translation = lead.Translation + new FVector(0f, whole.SubZone.Max.Y - whole.SubZone.Min.Y + 1000f, 0f) });
        var drag = Assert.IsType<BatchOp>(project.Journal.Applied[^1].Op);
        Assert.Equal(8, drag.Ops.Count(o => (o is BatchOp b ? b.Ops[0] : o) is SetTransformOp t && groups.Any(g => g.NewName == t.Target.Actor)));
        var (zone, grown) = Assert.Single(project.State.SubZones);
        Assert.Equal(whole.Zone, zone);
        Assert.All(groups.SelectMany(g => g.PostsAt(project.State.GetAddedTransform(new ActorRef(SpawnPlaces.StaticDataPath, g.NewName))!.Value)),
            p => Assert.True(grown.Contains(p), $"{p} not in {grown}"));
        ctx.Services.Projects.Undo();
        Assert.Equal([(whole.Zone, whole.SubZone)], project.State.SubZones);
    }

    /// <summary>
    /// r41, a user: "I duplicated the robot, made NPCs and put them on the towers, but they don't appear." Ctrl+D on
    /// SentrySpawner_0, the copy moved 50 m east and 12 m up (a tower), "this whole place: these NPCs instead of zombies" on:
    /// the copy goes (never written into the level; the stock robot stays, its manager lists all eight), its posts stand on
    /// the moved route, the NPC area is a sub-zone of the base's zone, and the base's zone itself now uses the area's settings.
    /// Then the posts are dragged 60 m north and 12 m up, out of the area: the exported area holds them where they were dragged.
    /// </summary>
    [Fact]
    public async Task ACopiedSentryOnATowerBecomesAnNpcAreaAndThePlaceSpawnsOnlyThoseNpcs()
    {
        if (Environment.GetEnvironmentVariable("SCUM_PAKS") is not { Length: > 0 } paks || !Directory.Exists(paks))
        {
            return; // not asked for
        }

        using var ctx = AppTestContext.Create();
        var (map, project, catalog) = await OpenAsync(ctx, paks);
        var sentry = map.AllActors.Single(a => a.Name == "SentrySpawner_0");
        map.SelectedActor = sentry;
        map.DuplicateSelectedCommand.Execute(null);
        var copied = Assert.IsType<DuplicateActorOp>(Assert.Single(project.Journal.Applied).Op);
        var copy = map.AllActors.Single(a => a.IsAdded && ActorRef.Comparer.Equals(a.Reference, copied.GetPrimaryTarget()));
        Assert.Equal("SentrySpawner2", copy.ClassName);
        var tower = copied.Transform with { Location = copied.Transform.Location + new FVector(5000f, 0f, 1200f) };
        ctx.Services.Projects.Apply(new SetTransformOp(copy.Reference, copied.Transform, tower));
        var world = tower.ToTransform();
        var posts = NpcGuards.Posts([world.Translation, .. sentry.Actor.PatrolPoints.Select(world.TransformPosition)], 3);

        // The panel shows on the copy and replaces only it.
        map.SelectedActor = null;
        map.SelectedActor = copy;
        Assert.True(map.HasGuardsOption);
        Assert.StartsWith("Replaces 1 ", map.GuardTargetsText, StringComparison.Ordinal);
        await GuardTypeAsync(map);
        map.GuardPosts = 3;
        map.GuardsPlaceNpcs = true;
        await map.ReplaceSentriesCommand.ExecuteAsync(null);

        var batch = Assert.IsType<BatchOp>(project.Journal.Applied[^1].Op);
        Assert.Equal(copy.Reference, Assert.Single(batch.Ops.OfType<DeleteActorOp>()).Target);
        var settings = Assert.Single(batch.Ops.OfType<CloneAssetOp>());
        var area = Assert.Single(batch.Ops.OfType<AddSubZoneOp>());
        var choice = Assert.Single(batch.Ops.OfType<SetSpawnChoiceOp>());
        Assert.Equal((area.Zone, SpawnChoices.ZoneData, null, settings.NewPrimary), (choice.Target, choice.Property, choice.Old, choice.New));
        Assert.True(project.State.IsDeleted(copy.Reference));
        Assert.False(project.State.IsDeleted(sentry.Reference));
        var baseZone = BaseZoneOf(batch, catalog, posts);

        // The posts dragged on the Map onto another tower, 60 m north and 12 m up, out of the area: it follows them in the same
        // step (the new places come in with the island data on the next load).
        var group = Assert.Single(batch.Ops.OfType<AddSpawnPlaceOp>(), a => a.Kind == SpawnPlaceKind.CharacterGroup);
        var groupRef = new ActorRef(SpawnPlaces.StaticDataPath, group.NewName);
        var dragged = group.Transform with { Location = group.Transform.Location + new FVector(0f, 6000f, 1200f) };
        var moved = group.PostsAt(dragged);
        Assert.Contains(moved, p => !area.SubZone.Contains(p));
        await map.LoadLevelsAsync([Barracks]);
        var onMap = map.AllActors.Single(a => a.Name == group.NewName);
        map.SelectedActor = onMap;
        map.ApplyDraggedTransform(onMap.SelectableId, dragged.ToTransform());
        var follow = Assert.IsType<BatchOp>(project.Journal.Applied[^1].Op);
        Assert.Equal(3, follow.Ops.Count); // the move, the area out, the grown area in

        using var server = OpenServer();
        await ExportAndReadBackAsync(ctx, project, catalog, catalog, ProjectSourceRole.Client, copy.Name, 8, moved, baseZone, settings.NewPrimary, placeNpcs: true);
        await ExportAndReadBackAsync(ctx, project, catalog, server ?? catalog, ProjectSourceRole.Server, copy.Name, 8, moved, baseZone, settings.NewPrimary, placeNpcs: true);

        // Undo: the drag first (the area as the replacement wrote it), then the replacement (the moved copy as it was).
        ctx.Services.Projects.Undo();
        Assert.Equal([(area.Zone, area.SubZone)], project.State.SubZones);
        Assert.Equal(group.Transform, project.State.GetAddedTransform(groupRef));
        ctx.Services.Projects.Undo();
        Assert.False(project.State.IsDeleted(copy.Reference));
        Assert.Equal(tower, project.State.GetAddedTransform(copy.Reference));
        Assert.Empty(project.State.SubZones);
        Assert.Empty(project.State.AssetClones);
        Assert.Null(project.State.GetSpawnChoice(area.Zone, SpawnChoices.ZoneData));
    }

    private static async Task<(MapPageViewModel Map, Project Project, AssetCatalog Catalog)> OpenAsync(AppTestContext ctx, string paks)
    {
        ctx.Services.Keys.Set(AesKeyText.FromEnvironmentOrStore()!);
        ctx.Services.UpdateSettings(s => s with { GamePaksFolder = paks });
        await ctx.Services.Workspace.ConnectAsync(ProgressSink.Null);
        var map = new MapPageViewModel(ctx.Services);
        await map.LoadCompletion;
        await ctx.Services.Projects.CreateAsync(ctx.Combine("projects"), "Guards");
        await map.LoadLevelsAsync([Barracks]);
        map.ShowSpawns = true;
        return (map, ctx.Services.Projects.Current!, ctx.Services.Workspace.Catalog!);
    }

    /// <summary>Waits for the NPC kinds and chooses the barracks' guard encounter.</summary>
    private static async Task<NpcGuardType> GuardTypeAsync(MapPageViewModel map)
    {
        Assert.True(map.HasGuardsOption);
        for (var waited = 0; map.IsLoadingGuardTypes && waited < 1800; waited++)
        {
            await Task.Delay(100);
        }

        var type = Assert.Single(map.GuardTypes, t => t.Name == "MTZ_POI_Military_Base_NPC_Encounter");
        Assert.Equal(["BP_Guard_Lvl_3", "BP_Guard_Lvl_4", "BP_Guard_Lvl_5"], type.Characters.Order(StringComparer.Ordinal));
        Assert.EndsWith("/" + BaseSettings, type.ZonePackage, StringComparison.Ordinal);
        map.SelectedGuardType = type;
        return type;
    }

    /// <summary>The stock zone the plan put the area into: the barracks' own (its settings), holding every post.</summary>
    private int BaseZoneOf(BatchOp batch, AssetCatalog catalog, IReadOnlyList<FVector> posts)
    {
        Assert.DoesNotContain(batch.Ops.OfType<AddSpawnPlaceOp>(), a => a.Kind == SpawnPlaceKind.Zone);
        var area = Assert.Single(batch.Ops.OfType<AddSubZoneOp>());
        var index = Assert.IsType<(SpawnPlaceKind Kind, int Index)>(SpawnPlaces.ParseName(area.Zone.Actor)).Index;
        var zone = SpawnPlaces.ReadFrom(catalog).Single(p => p is { Kind: SpawnPlaceKind.Zone } && p.Index == index);
        output.WriteLine($"The area goes into {area.Zone.Actor} ({zone.Group}, {zone.SizeX / 100f:0} x {zone.SizeY / 100f:0} m): {area.SubZone}");
        Assert.Equal(BaseSettings, zone.Group);
        Assert.All(posts, p => Assert.True(SpawnChoices.Inside(zone, p) && area.SubZone.Contains(p), $"{p} not in {area.Zone.Actor} / {area.SubZone}"));
        return index;
    }

    /// <summary>
    /// Exports <paramref name="role"/> from <paramref name="cook"/> (the server's own files when this PC has them, as the
    /// app's export does; else the client's) and reads the staging back: the robot
    /// <paramref name="robot"/> gone from the level and its manager listing <paramref name="others"/>, the posts, the area as
    /// one more sub-zone of zone <paramref name="baseZone"/> on the settings copy <paramref name="settings"/> (and, with
    /// <paramref name="placeNpcs"/>, the zone itself on it), the copy's rows. The edits name the stock zone by its number in
    /// the client's lists; a server cook of another build (this PC's, since the November 2026 game update) gets the robot's
    /// removal and the new places only, and the export says so (audit F281).
    /// </summary>
    private async Task ExportAndReadBackAsync(AppTestContext ctx, Project project, AssetCatalog client, AssetCatalog cook, ProjectSourceRole role, string robot, int others,
        IReadOnlyList<FVector> posts, int baseZone, string settings, bool placeNpcs)
    {
        var exporter = new ProjectExporter();
        if (role == ProjectSourceRole.Server)
        {
            // The client's lists first, as the app's export reads them (the server's are checked against them).
            await exporter.ExportAsync(project.State, "Guards", client, new ExportOptions { OutputDirectory = ctx.Combine("out-first" + robot), WritePak = false }, ProjectSourceRole.Client);
        }

        var result = await exporter.ExportAsync(project.State, "Guards", cook,
            new ExportOptions { OutputDirectory = ctx.Combine("out-" + role + robot), WritePak = false, ClientCatalog = role == ProjectSourceRole.Server ? client : null }, role);
        var otherBuild = result.Warnings.FirstOrDefault(w => w.Contains("does not hold the same lists", StringComparison.Ordinal));
        output.WriteLine($"{role}: {(otherBuild is null ? "same lists as the client" : otherBuild)}");
        Assert.DoesNotContain(result.Warnings, w => w != otherBuild && (w.Contains("NewNpcGroup", StringComparison.Ordinal) || w.Contains("NewThreatZone", StringComparison.Ordinal)
            || w.Contains("Sentry", StringComparison.Ordinal) || w.Contains("ThreatZone_", StringComparison.Ordinal) || w.Contains("sub-zone", StringComparison.OrdinalIgnoreCase) || w.Contains("island data", StringComparison.Ordinal)));
        using var written = AssetCatalog.OpenLoose(result.StagingDirectory);

        // The robot is gone: a stock one out of the level's actors, its export an inert Object (no class code runs, nothing
        // spawns), its guarded zone manager listing the barracks' others; a removed copy leaves the level as the game has it
        // (not written at all).
        if (others < 8)
        {
            var cooked = Load(written, Barracks);
            Assert.DoesNotContain(LevelPackageEditor.ReadActorList(cooked), a => a.Name == robot);
            Assert.Equal("Object", cooked.GetExportClassName(cooked.Exports.ToList().FindIndex(e => cooked.ResolveName(e.ObjectName) == robot)));
            Assert.True(written.TryLoadPackage(Barracks, out var level));
            var manager = level.GetExports().Single(e => e.Name == "BP_GuardedZoneManager_2");
            Assert.True(manager.TryGetValue(out FPackageIndex[] listed, "_sentrySpawners"));
            Assert.Equal(others, listed.Length);
            Assert.DoesNotContain(listed, l => l.Name == robot);
        }
        else
        {
            Assert.False(written.TryGetPackageFile(Barracks, out _), "a removed copy is no edit of the level");
        }

        // The island's spawn data: one more group, on the route's three posts; no new zone.
        var stockData = ScumStudio.Modding.Catalog.ModdableAssets.ReadPackage(cook, SpawnPlaces.StaticDataPath);
        var stock = SpawnPlaces.Read(stockData);
        var data = Load(written, SpawnPlaces.StaticDataPath);
        var places = SpawnPlaces.Read(data);
        Assert.Equal(stock.Count(p => p.Kind == SpawnPlaceKind.CharacterGroup) + 1, places.Count(p => p.Kind == SpawnPlaceKind.CharacterGroup));
        Assert.Equal(stock.Count(p => p.Kind == SpawnPlaceKind.Zone), places.Count(p => p.Kind == SpawnPlaceKind.Zone));
        Assert.Equal(stock.Count(p => p.Kind == SpawnPlaceKind.Character), places.Count(p => p.Kind == SpawnPlaceKind.Character));
        var group = places.Last(p => p.Kind == SpawnPlaceKind.CharacterGroup);
        Assert.Equal(NpcGuards.PostType, group.Group);
        Assert.Equal(posts.Count, group.Points.Count);
        Assert.All(posts.Zip(group.Points), pair => Assert.True(FVector.Distance(pair.First, pair.Second) < 1f, $"{pair.First} / {pair.Second}"));
        Assert.True(RoundTripVerifier.Verify(data).IsLayoutIdentical, "the island data does not rebuild byte for byte");

        // The area's own settings: the zombie encounter weighs 0, the guard encounter keeps its 35, one encounter at a time.
        Assert.True(written.TryGetPackageFile(settings, out _), settings);
        var rows = SpawnChoices.ForZone(written, settings).First(l => l.Level == 0).Entries;
        Assert.Equal([("MTZ_POI_Military_Base_Character_Encounter", 0f), ("MTZ_POI_Military_Base_NPC_Encounter", 35f)], rows.Select(r => (r.Name, r.Weight)));
        Assert.Equal("true", Assert.Single(TunableReader.Read(Load(written, settings)), v => v.Path == "SingleEncounterPerZone").Value);

        var leaf = settings[(settings.LastIndexOf('/') + 1)..];
        var zones = (ArrayValue)data.ReadProperties(SpawnPlaces.StaticDataExport(data)).Find("StaticZoneDescriptions")!.Value;
        var zone = places.Single(p => p is { Kind: SpawnPlaceKind.Zone } && p.Index == baseZone);
        if (otherBuild is not null)
        {
            // Another build's lists: nothing of the stock zone was touched, and the export said so.
            Assert.Contains("no sub-zone of a stock zone were written", otherBuild, StringComparison.Ordinal);
            var before = stock.Single(p => p is { Kind: SpawnPlaceKind.Zone } && p.Index == baseZone);
            Assert.Equal((before.Group, before.SubZones.Count), (zone.Group, zone.SubZones.Count));
            return;
        }

        // The NPC area: one more sub-zone of the base's zone, laid out as the island's NPC-only ones
        // (HTZ_Military_TV_Bunker_NPC): one box, the same box around it, its own settings, priority 1, the class-loading switch off.
        var stockSubs = stock.Single(p => p is { Kind: SpawnPlaceKind.Zone } && p.Index == baseZone).SubZones;
        Assert.Equal(stockSubs.Count + 1, zone.SubZones.Count);
        Assert.Equal(leaf, zone.SubZones[^1].Setting);
        var sub = (StructValue)((ArrayValue)((StructValue)zones.Items[baseZone]).Find("_subZoneData")!.Value).Items[^1];
        Assert.Equal(["BoxDataArray", "SubZoneBox", "ShouldInstantlyLoadAllNecessaryClasses", "EncounterZoneData", "SubZonePriority"], sub.Properties.Select(p => p.Name));
        var box = Assert.IsType<BoxValue>(Assert.IsType<StructValue>(Assert.Single(Assert.IsType<ArrayValue>(sub.Find("BoxDataArray")!.Value).Items)).Find("AreaBox")!.Value);
        var around = Assert.IsType<BoxValue>(sub.Find("SubZoneBox")!.Value);
        Assert.Equal((box.Min.ToVector3(), box.Max.ToVector3(), (byte)1), (around.Min.ToVector3(), around.Max.ToVector3(), around.IsValid));
        Assert.All(posts, p => Assert.True(p.X >= box.Min.X && p.X <= box.Max.X && p.Y >= box.Min.Y && p.Y <= box.Max.Y && p.Z >= box.Min.Z && p.Z <= box.Max.Z, $"{p} not in {box}"));
        Assert.Equal(NpcGuards.SubZonePriority, Assert.IsType<IntValue>(sub.Find("SubZonePriority")!.Value).Value);
        Assert.False(sub.Find("ShouldInstantlyLoadAllNecessaryClasses")!.BoolValue);
        Assert.Equal(settings + "." + leaf, data.GetFullPath(Assert.IsType<ObjectValue>(sub.Find("EncounterZoneData")!.Value).Index));

        // "This whole place": the base's zone itself on the copy; else as the game has it.
        Assert.Equal(placeNpcs ? leaf : BaseSettings, zone.Group);
    }

    /// <summary>The server cook's own files when this PC has them (<c>SCUM_SERVER_PAKS</c>), else null (the client's serve as the server role).</summary>
    private static AssetCatalog? OpenServer() =>
        Environment.GetEnvironmentVariable("SCUM_SERVER_PAKS") is { Length: > 0 } server && Directory.Exists(server)
            ? AssetCatalog.OpenPaks(server, new AssetCatalogOptions { AesKey = AesKeyText.FromEnvironmentOrStore() })
            : null;

    private static CookedPackage Load(AssetCatalog catalog, string path)
    {
        Assert.True(catalog.TryGetPackageFile(path, out var file), path);
        return CookedPackage.Parse(file.Read(), catalog.Provider.Files[file.Path[..file.Path.LastIndexOf('.')] + ".uexp"].Read(), null, path);
    }
}
