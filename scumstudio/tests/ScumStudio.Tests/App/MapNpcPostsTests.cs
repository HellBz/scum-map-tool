using System.Numerics;
using ScumStudio.App.Services;
using ScumStudio.App.ViewModels;
using ScumStudio.Assets.Textures;
using ScumStudio.Core.Abstractions;
using ScumStudio.Core.Mathematics;
using ScumStudio.Level.Editing;
using ScumStudio.Level.Spawns;
using ScumStudio.Tests.Assets;
using ScumStudio.Tests.Level;
using ScumStudio.Viewport;
using TransformValue = ScumStudio.Level.Model.TransformValue;

namespace ScumStudio.Tests.App;

/// <summary>
/// r41, a user: "I duplicated the robot, made NPCs and put them on the towers, but they don't appear." Groups of NPC posts
/// moved on the Map (synthetic loose game files with the island data, no GL). The Map holds a group the project added as a
/// place of the island data, not as an added object; every way it moves one (a drag, a multi-selection dragged, Fit to
/// ground) takes the NPC area along in the same undo step, and two groups sharing one area grow it in turn.
/// </summary>
public sealed class MapNpcPostsTests
{
    private static readonly ActorRef Zone = new(SpawnPlaces.StaticDataPath, SpawnPlaces.ActorName(SpawnPlaceKind.Zone, 0));

    // Two groups of two posts 40 m up sharing one NPC area (their posts and 25 m), as "every robot of this place" writes them.
    private static readonly AddSpawnPlaceOp A = Group("NewNpcGroup_0001", new FVector(-500f, -500f, 4000f));
    private static readonly AddSpawnPlaceOp B = Group("NewNpcGroup_0002", new FVector(300f, -500f, 4000f));
    private static readonly SubZone Area = new(new FVector(-3000f, -3000f, 1500f), new FVector(2800f, 2500f, 6500f), SyntheticStaticData.Village);

    [Fact]
    public async Task ADraggedGroupTakesItsNpcAreaAlong()
    {
        using var ctx = AppTestContext.Create();
        using var map = await OpenAsync(ctx);
        var project = ctx.Services.Projects.Current!;
        var a = Item(map, A);
        Assert.False(a.IsAdded); // a place of the island data on the map
        map.SelectedActor = a;
        var root = map.SelectedRootWorld!.Value;
        map.ApplyDraggedTransform(a.SelectableId, root with { Translation = root.Translation + new FVector(10000f, 0f, 0f) });

        Assert.Empty(Errors(ctx));
        var step = Assert.IsType<BatchOp>(Assert.Single(project.Journal.Applied.Skip(1)).Op);
        Assert.Equal(3, step.Ops.Count); // the move, the area out, the grown area in
        AreaHoldsEveryPost(project.State);
        ctx.Services.Projects.Undo();
        Assert.Equal([(Zone, Area)], project.State.SubZones);
        Assert.Equal(A.Transform, project.State.GetAddedTransform(A.Created));
    }

    [Fact]
    public async Task GroupsDraggedTogetherGrowTheirSharedAreaInOneStep()
    {
        using var ctx = AppTestContext.Create();
        using var map = await OpenAsync(ctx);
        var project = ctx.Services.Projects.Current!;
        map.SelectedActor = Item(map, A);
        map.ToggleGroup(Item(map, B).SelectableId, null);
        var root = map.SelectedRootWorld!.Value;
        map.ApplyDraggedTransform(Item(map, A).SelectableId, root with { Translation = root.Translation + new FVector(0f, 10000f, 0f) });

        // One step, both moves: A's grows the area, B's posts then stand in it (made against the state before the drag, B's
        // edit of the area was out of date and the whole drag was refused).
        Assert.Empty(Errors(ctx));
        var step = Assert.IsType<BatchOp>(Assert.Single(project.Journal.Applied.Skip(1)).Op);
        Assert.Equal([A.NewName, B.NewName], step.Ops.Select(o => ((SetTransformOp)(o is BatchOp b ? b.Ops[0] : o)).Target.Actor));
        Assert.All(new[] { A, B }, g => Assert.Equal(g.Transform.Location.Y + 10000f, project.State.GetAddedTransform(g.Created)!.Value.Location.Y, 0.5f));
        AreaHoldsEveryPost(project.State);
        ctx.Services.Projects.Undo();
        Assert.Equal([(Zone, Area)], project.State.SubZones);
    }

    [Fact]
    public async Task GroupsSetOnTheGroundTogetherGrowTheirSharedAreaInOneStep()
    {
        using var ctx = AppTestContext.Create();
        using var map = await OpenAsync(ctx);
        var project = ctx.Services.Projects.Current!;

        // Flat ground 40 cm high under both groups (2000 x 2000 cm): their posts come down 39.6 m, out of the area's box.
        map.WorldBackdrop = new PreparedLevelScene([], [], new Dictionary<string, PreparedMeshAsset>(), new Dictionary<string, TextureImage>(), [], [], [], TimeSpan.Zero)
        {
            HeightField = new TerrainHeightField([(LandscapeExtractorTests.Ramp(20, 100f, new Vector2(-1000f, -1000f), (_, _) => 40f), null)]),
        };
        map.SelectedActor = Item(map, A);
        map.ToggleGroup(Item(map, B).SelectableId, null);
        map.FitToGroundCommand.Execute(null);

        Assert.Empty(Errors(ctx));
        var step = Assert.IsType<BatchOp>(Assert.Single(project.Journal.Applied.Skip(1)).Op);
        Assert.Equal(2, step.Ops.Count);
        Assert.All(new[] { A, B }, g => Assert.Equal(40f, project.State.GetAddedTransform(g.Created)!.Value.Location.Z, 0.5f));
        AreaHoldsEveryPost(project.State);
        ctx.Services.Projects.Undo();
        Assert.Equal([(Zone, Area)], project.State.SubZones);
    }

    private static AddSpawnPlaceOp Group(string name, FVector at) =>
        new(name, SpawnPlaceKind.CharacterGroup, NpcGuards.PostType, new TransformValue(at, FRotator.Zero, FVector.One), Points: [FVector.Zero, new FVector(0f, 500f, 0f)]);

    private static ActorItemViewModel Item(MapPageViewModel map, AddSpawnPlaceOp group) => map.AllActors.Single(a => a.Name == group.NewName);

    private static IEnumerable<string> Errors(AppTestContext ctx) => ctx.Services.Notifications.Toasts.Where(t => t.Severity == ToastSeverity.Error).Select(t => t.Message);

    /// <summary>Every post of both groups, where the project has them now, inside the project's one NPC area.</summary>
    private static void AreaHoldsEveryPost(EditState state)
    {
        var (zone, area) = Assert.Single(state.SubZones);
        Assert.Equal(Zone, zone);
        Assert.All(new[] { A, B }.SelectMany(g => g.PostsAt(state.GetAddedTransform(g.Created)!.Value)), p => Assert.True(area.Contains(p), $"{p} not in {area}"));
    }

    private static async Task<MapPageViewModel> OpenAsync(AppTestContext ctx)
    {
        var game = ctx.Combine("game");
        SyntheticSpawnerLevel.WriteContent(game);
        SyntheticStaticData.WriteContent(game);
        var map = new MapPageViewModel(ctx.Services);
        await ctx.Services.Workspace.OpenLooseAsync(game, ProgressSink.Null);
        await map.LoadCompletion;
        await ctx.Services.Projects.CreateAsync(ctx.Combine("projects"), "Posts");
        ctx.Services.Projects.Apply(new BatchOp("Robots out, NPC area in", [A, B, new AddSubZoneOp(Zone, Area)]));
        await map.LoadLevelsAsync([SyntheticSpawnerLevel.LevelPath]); // the project's new places come in with the island data's
        map.ShowSpawns = true;
        return map;
    }
}
