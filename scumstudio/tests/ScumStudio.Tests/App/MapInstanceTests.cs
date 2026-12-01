using ScumStudio.App.ViewModels;
using ScumStudio.Core.Abstractions;
using ScumStudio.Core.Mathematics;
using ScumStudio.Level.Editing;
using ScumStudio.Tests.Level;
using ScumStudio.Viewport;

namespace ScumStudio.Tests.App;

/// <summary>
/// One tree/rock/plank is one ISM instance: picking it must select, move and delete that instance alone (owner report:
/// "I pick one tree and it selects all the trees", and dragging moved the whole InstancedFoliageActor).
/// </summary>
public sealed class MapInstanceTests
{
    [Fact]
    public async Task OneInstanceIsMovedAndDeletedAlone()
    {
        using var ctx = AppTestContext.Create();
        var game = ctx.Combine("game");
        SyntheticLevels.WriteContent(game, withBlueprintPackage: true);
        using var map = new MapPageViewModel(ctx.Services);
        await ctx.Services.Workspace.OpenLooseAsync(game, ProgressSink.Null);
        await map.LoadCompletion;
        await ctx.Services.Projects.CreateAsync(ctx.Combine("projects"), "Instances");
        await map.LoadLevelsAsync([SyntheticLevels.LevelPath]);

        var rocks = map.AllActors.Single(a => a.Name == "Rocks_Actor");
        var key = InstanceKey.Of(rocks.SelectableId, "Rocks", 1);
        map.SelectedInstanceKey = key; // the viewport sets the instance first, then the actor id
        map.SelectedActorId = rocks.SelectableId;
        Assert.True(map.HasSelectedInstance, string.Join(";", rocks.Actor.InstanceTransforms.Select(i => i.ComponentName + "#" + i.InstanceIndex)) + " sel=" + map.SelectedActor?.Name + " key=" + map.SelectedInstanceKey);
        Assert.Contains(map.ActorProperties, r => r.Name == "Instance" && r.Value.StartsWith("#1 of Rocks", StringComparison.Ordinal));

        var world = map.SelectedRootWorld!.Value;
        map.ApplyDraggedTransform(rocks.SelectableId, world with { Translation = new FVector(world.Translation.X + 300f, world.Translation.Y, world.Translation.Z) });
        var move = Assert.IsType<SetInstanceTransformOp>(Assert.Single(ctx.Services.Projects.Current!.Journal.Applied).Op);
        Assert.Equal(1, move.Target.Index);
        Assert.Equal(world.Translation.X + 300f, map.InstanceTransforms[key].Translation.X, 0.5f);
        Assert.Empty(map.ActorTransforms); // the actor holding the instances did not move

        map.DeleteSelectedCommand.Execute(null);
        Assert.IsType<DeleteInstanceOp>(ctx.Services.Projects.Current!.Journal.Applied[^1].Op);
        Assert.Contains(key, map.HiddenInstanceKeys);
        Assert.DoesNotContain(rocks.SelectableId, map.HiddenActorIds);
        Assert.DoesNotContain(InstanceKey.Of(rocks.SelectableId, "Rocks", 0), map.HiddenInstanceKeys);
    }

    /// <summary>
    /// Hektor (Discord): a copied tree could not be chopped (it was a plain mesh actor). Duplicate and Paste of an instance
    /// add a new instance to its own component, which is drawn, selected, moved and taken out again like the stored ones.
    /// </summary>
    [Fact]
    public async Task ADuplicatedInstanceIsANewInstanceOfItsComponent()
    {
        using var ctx = AppTestContext.Create();
        var game = ctx.Combine("game");
        SyntheticLevels.WriteContent(game, withBlueprintPackage: true);
        using var map = new MapPageViewModel(ctx.Services);
        await ctx.Services.Workspace.OpenLooseAsync(game, ProgressSink.Null);
        await map.LoadCompletion;
        await ctx.Services.Projects.CreateAsync(ctx.Combine("projects"), "Copies");
        await map.LoadLevelsAsync([SyntheticLevels.LevelPath]);
        var journal = ctx.Services.Projects.Current!.Journal;

        var rocks = map.AllActors.Single(a => a.Name == "Rocks_Actor");
        map.SelectedInstanceKey = InstanceKey.Of(rocks.SelectableId, "Rocks", 1);
        map.SelectedActorId = rocks.SelectableId;
        var source = map.SelectedRootWorld!.Value;

        map.DuplicateSelectedCommand.Execute(null);
        var add = Assert.IsType<AddInstanceOp>(Assert.Single(journal.Applied).Op);
        Assert.Equal(2, add.Target.Index); // behind the two stored rocks
        var copy = InstanceKey.Of(rocks.SelectableId, "Rocks", 2);
        Assert.Equal(copy, map.SelectedInstanceKey);
        Assert.True(map.HasSelectedInstance);
        Assert.Equal(source.Translation.X, map.InstanceTransforms[copy].Translation.X, 0.5f); // in place, held for two seconds
        Assert.True(map.SelectionHoldUntil > DateTime.UtcNow);
        Assert.Contains(map.ActorProperties, r => r.Name == "Instance" && r.Value.StartsWith("#2 of Rocks", StringComparison.Ordinal));
        Assert.DoesNotContain(map.AllActors, a => a.IsAdded); // no mesh actor

        // The copy moves on its own index.
        var world = map.SelectedRootWorld!.Value;
        map.ApplyDraggedTransform(rocks.SelectableId, world with { Translation = world.Translation + new FVector(0f, 300f, 0f) });
        var move = Assert.IsType<SetInstanceTransformOp>(journal.Applied[^1].Op);
        Assert.Equal(2, move.Target.Index);
        Assert.Equal(world.Translation.Y + 300f, map.InstanceTransforms[copy].Translation.Y, 0.5f);

        // Delete takes the copy out of the project again.
        map.DeleteSelectedCommand.Execute(null);
        Assert.IsType<RemoveAddedInstanceOp>(journal.Applied[^1].Op);
        Assert.DoesNotContain(copy, map.InstanceTransforms.Keys);
        Assert.Empty(ctx.Services.Projects.Current!.State.AddedInstances);

        // Copy + Paste into the same level: a new instance where the camera aims.
        map.SelectedInstanceKey = InstanceKey.Of(rocks.SelectableId, "Rocks", 0);
        map.SelectedActorId = rocks.SelectableId;
        map.CopySelectedCommand.Execute(null);
        map.AimPointProvider = () => new FVector(1000f, 2000f, 100f);
        map.PasteCommand.Execute(null);
        var pasted = Assert.IsType<AddInstanceOp>(journal.Applied[^1].Op);
        Assert.Equal(2, pasted.Target.Index);
        Assert.Equal(1000f, map.InstanceTransforms[copy].Translation.X, 0.5f);
        Assert.Equal(2000f, map.InstanceTransforms[copy].Translation.Y, 0.5f);
    }

    /// <summary>
    /// Discord (#bug-reports, a user, 2026-10-23, 3.6.0): "now it behaves as instance, not as mesh (if I add mesh from assets,
    /// it has the option)". A copy of one instance (Ctrl+D, Paste into its level) and a moved one show "Clear grass and spawns
    /// under it": a copy as the Settings switch says, a moved one off; each change is one undo step.
    /// </summary>
    [Fact]
    public async Task ACopiedOrMovedInstanceHasTheGrassOption()
    {
        using var ctx = AppTestContext.Create();
        var game = ctx.Combine("game");
        SyntheticLevels.WriteContent(game, withBlueprintPackage: true);
        using var map = new MapPageViewModel(ctx.Services);
        await ctx.Services.Workspace.OpenLooseAsync(game, ProgressSink.Null);
        await map.LoadCompletion;
        await ctx.Services.Projects.CreateAsync(ctx.Combine("projects"), "Grass");
        await map.LoadLevelsAsync([SyntheticLevels.LevelPath]);
        var rocks = map.AllActors.Single(a => a.Name == "Rocks_Actor");
        map.SelectedInstanceKey = InstanceKey.Of(rocks.SelectableId, "Rocks", 1);
        map.SelectedActorId = rocks.SelectableId;
        Assert.False(map.HasGrassOption); // a stock rock where the level has it

        map.DuplicateSelectedCommand.Execute(null);
        Assert.Equal(InstanceKey.Of(rocks.SelectableId, "Rocks", 2), map.SelectedInstanceKey);
        Assert.True(map.HasGrassOption);
        Assert.True(map.ClearsGrass);
        var state = () => ctx.Services.Projects.Current!.State;
        var copy = new InstanceRef(SyntheticLevels.LevelPath, "Rocks_Actor", "Rocks", 2);
        Assert.True(Assert.IsType<AddInstanceOp>(ctx.Services.Projects.Current!.Journal.Applied[^1].Op).ClearGrass); // one step: the copy with its setting

        // Switched off: one step; undo and redo follow it.
        var steps = ctx.Services.Projects.History.Count;
        map.ClearsGrass = false;
        Assert.False(state().ClearsGrass(copy));
        Assert.Equal(steps + 1, ctx.Services.Projects.History.Count);
        ctx.Services.Projects.Undo();
        Assert.True(state().ClearsGrass(copy));
        Assert.True(map.ClearsGrass);
        ctx.Services.Projects.Redo();
        Assert.False(map.ClearsGrass);
        map.ClearsGrass = true; // back to how it was copied: no setting left
        Assert.Null(state().GetClearGrass(copy));

        // A stock rock moved: the option, off until switched on (like a moved object).
        map.SelectedInstanceKey = InstanceKey.Of(rocks.SelectableId, "Rocks", 0);
        map.SelectedActorId = rocks.SelectableId;
        var world = map.SelectedRootWorld!.Value;
        map.ApplyDraggedTransform(rocks.SelectableId, world with { Translation = world.Translation + new FVector(500f, 0f, 0f) });
        Assert.True(map.HasGrassOption);
        Assert.False(map.ClearsGrass);
        map.ClearsGrass = true;
        Assert.True(state().ClearsGrass(new InstanceRef(SyntheticLevels.LevelPath, "Rocks_Actor", "Rocks", 0)));

        // Both rocks picked: one switch for the two, one step.
        map.ToggleGroup(rocks.SelectableId, InstanceKey.Of(rocks.SelectableId, "Rocks", 2));
        Assert.True(map.HasGroup);
        Assert.True(map.HasGrassOption);
        Assert.True(map.ClearsGrass);
        map.ClearsGrass = false;
        Assert.False(state().ClearsGrass(copy));
        Assert.False(state().ClearsGrass(new InstanceRef(SyntheticLevels.LevelPath, "Rocks_Actor", "Rocks", 0)));
        map.ClearMultiCommand.Execute(null);

        // With the Settings switch off a copy lets the grass show, and still has the option; Paste into its level alike.
        ctx.Services.UpdateSettings(s => s with { Ui = s.Ui with { ClearGrassUnderNewObjects = false } });
        map.SelectedInstanceKey = InstanceKey.Of(rocks.SelectableId, "Rocks", 1);
        map.SelectedActorId = rocks.SelectableId;
        map.CopySelectedCommand.Execute(null);
        map.AimPointProvider = () => new FVector(1000f, 2000f, 100f);
        map.PasteCommand.Execute(null);
        var pasted = Assert.IsType<AddInstanceOp>(ctx.Services.Projects.Current!.Journal.Applied[^1].Op);
        Assert.Null(pasted.ClearGrass);
        Assert.True(map.HasGrassOption);
        Assert.False(map.ClearsGrass);
    }

    /// <summary>
    /// Ctrl+Z after deleting a copy gives it back as it was: where it was moved to and with its grass switch as set. The
    /// delete takes the copy out of the project with its later edits; its undo used to add it back where it was copied and
    /// with the copy's default, and the next Ctrl+Z (the grass switch) was then refused as out of date.
    /// </summary>
    [Fact]
    public async Task UndoingTheDeleteOfACopyGivesBackItsMoveAndItsGrassSwitch()
    {
        using var ctx = AppTestContext.Create();
        var game = ctx.Combine("game");
        SyntheticLevels.WriteContent(game, withBlueprintPackage: true);
        using var map = new MapPageViewModel(ctx.Services);
        await ctx.Services.Workspace.OpenLooseAsync(game, ProgressSink.Null);
        await map.LoadCompletion;
        var projects = ctx.Services.Projects;
        await projects.CreateAsync(ctx.Combine("projects"), "Undo");
        await map.LoadLevelsAsync([SyntheticLevels.LevelPath]);
        var rocks = map.AllActors.Single(a => a.Name == "Rocks_Actor");
        var copy = new InstanceRef(SyntheticLevels.LevelPath, "Rocks_Actor", "Rocks", 2);
        var copyKey = InstanceKey.Of(rocks.SelectableId, "Rocks", 2);
        map.SelectedInstanceKey = InstanceKey.Of(rocks.SelectableId, "Rocks", 1);
        map.SelectedActorId = rocks.SelectableId;

        map.DuplicateSelectedCommand.Execute(null);
        var copied = map.InstanceTransforms[copyKey].Translation.Y;
        var world = map.SelectedRootWorld!.Value;
        map.ApplyDraggedTransform(rocks.SelectableId, world with { Translation = world.Translation + new FVector(0f, 300f, 0f) });
        map.ClearsGrass = false;
        map.DeleteSelectedCommand.Execute(null);
        var removed = Assert.IsType<RemoveAddedInstanceOp>(projects.Current!.Journal.Applied[^1].Op);
        Assert.Equal(removed, EditOp.FromJson(removed.ToJson())); // what its undo gives back is kept in the journal
        var state = projects.Current.State;
        Assert.Empty(state.AddedInstances);

        projects.Undo(); // the delete: back where it was moved to, the grass left to grow
        Assert.Equal(copied + 300f, map.InstanceTransforms[copyKey].Translation.Y, 0.5f);
        Assert.False(state.ClearsGrass(copy));
        projects.Undo(); // the grass switch
        Assert.True(state.ClearsGrass(copy));
        projects.Undo(); // the move
        Assert.Equal(copied, map.InstanceTransforms[copyKey].Translation.Y, 0.5f);
        projects.Undo(); // the copy
        Assert.Empty(state.AddedInstances);

        for (var i = 0; i < 4; i++)
        {
            projects.Redo();
        }

        Assert.Empty(state.AddedInstances);
        Assert.Null(state.GetClearGrass(copy));
        Assert.Null(state.GetInstanceOverride(copy));

        // A multi-selection's delete (and Replace) takes a copy out the same way, and one Ctrl+Z gives it back as it was.
        projects.Undo();
        map.SelectedInstanceKey = copyKey;
        map.SelectedActorId = rocks.SelectableId;
        map.ToggleGroup(rocks.SelectableId, InstanceKey.Of(rocks.SelectableId, "Rocks", 0));
        await map.DeleteKindSelectionAsync(alone: true);
        Assert.Empty(state.AddedInstances);
        projects.Undo();
        Assert.Equal(copied + 300f, map.InstanceTransforms[copyKey].Translation.Y, 0.5f);
        Assert.False(state.ClearsGrass(copy));
    }

    /// <summary>
    /// Igor (Discord): "picking the hangar selects everything in it; let me edit what is fixed to the main model". In part
    /// mode one part of a Blueprint (the lamp's bulb) is selected, moved and deleted alone; the lamp stays where it is.
    /// </summary>
    [Fact]
    public async Task OnePartOfABlueprintIsMovedAndDeletedAlone()
    {
        using var ctx = AppTestContext.Create();
        var game = ctx.Combine("game");
        SyntheticLevels.WriteContent(game, withBlueprintPackage: true);
        using var map = new MapPageViewModel(ctx.Services);
        await ctx.Services.Workspace.OpenLooseAsync(game, ProgressSink.Null);
        await map.LoadCompletion;
        await ctx.Services.Projects.CreateAsync(ctx.Combine("projects"), "Parts");
        await map.LoadLevelsAsync([SyntheticLevels.LevelPath]);

        var lamp = map.AllActors.Single(a => a.Name == "BP_Lamp_C_1");
        var key = InstanceKey.Of(lamp.SelectableId, "Bulb", InstanceKey.Part);
        map.PickParts = true;
        map.SelectedInstanceKey = key;
        map.SelectedActorId = lamp.SelectableId;
        Assert.True(map.HasSelectedInstance);
        Assert.Contains(map.ActorProperties, r => r.Name == "Part" && r.Value.StartsWith("Bulb of BP_Lamp", StringComparison.Ordinal));

        var world = map.SelectedRootWorld!.Value;
        map.ApplyDraggedTransform(lamp.SelectableId, world with { Translation = new FVector(world.Translation.X + 120f, world.Translation.Y, world.Translation.Z) });
        var move = Assert.IsType<SetTransformOp>(Assert.Single(ctx.Services.Projects.Current!.Journal.Applied).Op);
        Assert.Equal("Bulb", move.Component);
        Assert.Equal(world.Translation.X + 120f, map.InstanceTransforms[key].Translation.X, 0.5f);
        Assert.Empty(map.ActorTransforms); // the lamp itself did not move

        // The bulb is the lamp's only part: deleting it takes the lamp whole (its light would otherwise burn on in the air).
        map.DeleteSelectedCommand.Execute(null);
        var lampGone = Assert.IsType<DeleteActorOp>(ctx.Services.Projects.Current!.Journal.Applied[^1].Op);
        Assert.Equal(lamp.Reference, lampGone.Target);
        Assert.Contains(lamp.SelectableId, map.HiddenActorIds);

        // One part of several (the house's door) goes alone: scaled to nothing, the house stays.
        var house = map.AllActors.Single(a => a.Name == "StaticMeshActor_1");
        var door = InstanceKey.Of(house.SelectableId, "Door", InstanceKey.Part);
        map.SelectedInstanceKey = door;
        map.SelectedActorId = house.SelectableId;
        Assert.True(map.HasSelectedInstance);
        map.DeleteSelectedCommand.Execute(null);
        var delete = Assert.IsType<SetTransformOp>(ctx.Services.Projects.Current!.Journal.Applied[^1].Op);
        Assert.Equal("Door", delete.Component);
        Assert.Equal(new FVector(0, 0, 0), delete.New.Scale); // gone: drawn as nothing, exported without its mesh
        Assert.DoesNotContain(house.SelectableId, map.HiddenActorIds);
    }

    /// <summary>Owner: "I select several with Ctrl and Delete removes only the last one" (the Delete button took the selected object alone).</summary>
    [Fact]
    public async Task TheDeleteButtonRemovesTheWholeCtrlClickSelection()
    {
        using var ctx = AppTestContext.Create();
        var game = ctx.Combine("game");
        SyntheticLevels.WriteContent(game, withBlueprintPackage: true);
        using var map = new MapPageViewModel(ctx.Services);
        await ctx.Services.Workspace.OpenLooseAsync(game, ProgressSink.Null);
        await map.LoadCompletion;
        await ctx.Services.Projects.CreateAsync(ctx.Combine("projects"), "Group delete");
        await map.LoadLevelsAsync([SyntheticLevels.LevelPath]);

        var rocks = map.AllActors.Single(a => a.Name == "Rocks_Actor");
        map.SelectedInstanceKey = InstanceKey.Of(rocks.SelectableId, "Rocks", 0);
        map.SelectedActorId = rocks.SelectableId;
        map.ToggleGroup(rocks.SelectableId, InstanceKey.Of(rocks.SelectableId, "Rocks", 1)); // Ctrl+click a second rock
        Assert.True(map.HasGroup);

        // Both rocks are all the actor draws: it goes whole (one actor delete, no instance left to collapse).
        map.DeleteSelectedCommand.Execute(null);
        Assert.Contains(rocks.SelectableId, map.HiddenActorIds);
        Assert.Empty(ctx.Services.Projects.Current!.State.DeletedInstances);
        Assert.Equal(rocks.Reference, Assert.IsType<DeleteActorOp>(ctx.Services.Projects.Current.Journal.Applied[^1].Op).Target);
        Assert.False(map.HasGroup);
    }

    /// <summary>
    /// Owner (0.2.7): the brush picked a boathouse and one of its parts; deleting the part after the actor failed half
    /// way and broke the project. The actor now goes once, with every part, in one valid step.
    /// </summary>
    [Fact]
    public async Task DeletingAnActorTogetherWithOneOfItsPartsIsOneValidStep()
    {
        using var ctx = AppTestContext.Create();
        var game = ctx.Combine("game");
        SyntheticLevels.WriteContent(game, withBlueprintPackage: true);
        using var map = new MapPageViewModel(ctx.Services);
        await ctx.Services.Workspace.OpenLooseAsync(game, ProgressSink.Null);
        await map.LoadCompletion;
        await ctx.Services.Projects.CreateAsync(ctx.Combine("projects"), "Actor and part");
        await map.LoadLevelsAsync([SyntheticLevels.LevelPath]);

        var rocks = map.AllActors.Single(a => a.Name == "Rocks_Actor");
        map.SelectedActorId = rocks.SelectableId; // the whole actor first
        map.ToggleGroup(rocks.SelectableId, InstanceKey.Of(rocks.SelectableId, "Rocks", 1)); // then one of its parts
        map.DeleteSelectedCommand.Execute(null);

        var project = ctx.Services.Projects.Current!;
        Assert.True(project.State.IsDeleted(rocks.Reference));
        Assert.Empty(project.State.DeletedInstances);
        Assert.Single(project.Journal.Applied);
    }

    /// <summary>Owner: hold the mouse and a circle selects everything under it; Ctrl+click keeps one; Delete removes the rest.</summary>
    [Fact]
    public async Task TheBrushSelectsWhatIsInsideTheCircleAndCtrlClickKeepsOne()
    {
        using var ctx = AppTestContext.Create();
        var game = ctx.Combine("game");
        SyntheticLevels.WriteContent(game, withBlueprintPackage: true);
        using var map = new MapPageViewModel(ctx.Services);
        await ctx.Services.Workspace.OpenLooseAsync(game, ProgressSink.Null);
        await map.LoadCompletion;
        await ctx.Services.Projects.CreateAsync(ctx.Combine("projects"), "Brush");
        await map.LoadLevelsAsync([SyntheticLevels.LevelPath]);

        var rocks = map.AllActors.Single(a => a.Name == "Rocks_Actor");
        var rock0 = InstanceKey.Of(rocks.SelectableId, "Rocks", 0);
        var rock1 = InstanceKey.Of(rocks.SelectableId, "Rocks", 1);
        map.BrushSelect = true;
        map.BrushRadius = 3; // 3 m around the rocks: the house (10 m away) and the lamp stay out
        map.BrushAt(new FVector(50f, 0f, 100f));
        Assert.Equal([rock0, rock1], map.KindSelectionInstances.OrderBy(k => k.InstanceIndex));
        Assert.Empty(map.KindSelectionIds);

        map.BrushSelect = false; // the selection stays
        map.ToggleGroup(rocks.SelectableId, rock0); // Ctrl+click: keep this one
        map.DeleteSelectedCommand.Execute(null);
        Assert.Contains(rock1, map.HiddenInstanceKeys);
        Assert.DoesNotContain(rock0, map.HiddenInstanceKeys);
    }

    [Fact]
    public async Task CtrlASelectsEveryInstanceOfTheKindAndDeleteRemovesThemAll()
    {
        using var ctx = AppTestContext.Create();
        var game = ctx.Combine("game");
        SyntheticLevels.WriteContent(game, withBlueprintPackage: true);
        using var map = new MapPageViewModel(ctx.Services);
        await ctx.Services.Workspace.OpenLooseAsync(game, ProgressSink.Null);
        await map.LoadCompletion;
        await ctx.Services.Projects.CreateAsync(ctx.Combine("projects"), "Kind");
        await map.LoadLevelsAsync([SyntheticLevels.LevelPath]);

        var rocks = map.AllActors.Single(a => a.Name == "Rocks_Actor");
        map.SelectedInstanceKey = InstanceKey.Of(rocks.SelectableId, "Rocks", 1);
        map.SelectedActorId = rocks.SelectableId;
        map.SelectAllOfKind(wholeMap: false);

        Assert.True(map.HasKindSelection);
        Assert.Equal(rocks.Actor.InstanceTransforms.Count, map.KindSelectionInstances.Count);
        await map.DeleteKindSelectionAsync();

        var op = Assert.IsType<DeleteAllOfKindOp>(Assert.Single(ctx.Services.Projects.Current!.Journal.Applied).Op);
        Assert.Equal(rocks.Actor.InstanceTransforms.Count, op.Instances.Count);
        Assert.False(map.HasKindSelection);
        Assert.All(rocks.Actor.InstanceTransforms, i => Assert.Contains(InstanceKey.Of(rocks.SelectableId, i.ComponentName, i.InstanceIndex), map.HiddenInstanceKeys));
    }

    [Fact]
    public async Task AnObjectPathCopiedFromAssetsIsAddedInFrontOfTheCamera()
    {
        using var ctx = AppTestContext.Create();
        var game = ctx.Combine("game");
        SyntheticLevels.WriteContent(game, withBlueprintPackage: true);
        using var map = new MapPageViewModel(ctx.Services);
        await ctx.Services.Workspace.OpenLooseAsync(game, ProgressSink.Null);
        await map.LoadCompletion;
        await ctx.Services.Projects.CreateAsync(ctx.Combine("projects"), "Add");
        await map.LoadLevelsAsync([SyntheticLevels.LevelPath]);
        map.AimPointProvider = () => new FVector(100f, 200f, 300f);

        map.AddObjectText = "  " + SyntheticLevels.RockPackage + "  ";
        map.AddObjectFromTextCommand.Execute(null);

        var add = Assert.IsType<AddStaticMeshActorOp>(Assert.Single(ctx.Services.Projects.Current!.Journal.Applied).Op);
        Assert.Equal(SyntheticLevels.RockPackage + ".SM_Rock", add.StaticMesh);
        Assert.Equal(new FVector(100f, 200f, 300f), add.Transform.Location);
        Assert.Empty(map.AddObjectText);
    }

    /// <summary>Owner placed the C_3 church's far-view model as a church: blurred, merged with a car, no collision. Refused.</summary>
    [Fact]
    public async Task AFarViewModelIsNotPlaced()
    {
        using var ctx = AppTestContext.Create();
        var game = ctx.Combine("game");
        SyntheticLevels.WriteContent(game, withBlueprintPackage: true);
        using var map = new MapPageViewModel(ctx.Services);
        await ctx.Services.Workspace.OpenLooseAsync(game, ProgressSink.Null);
        await map.LoadCompletion;
        await ctx.Services.Projects.CreateAsync(ctx.Combine("projects"), "Far");
        await map.LoadLevelsAsync([SyntheticLevels.LevelPath]);

        Assert.False(map.AddMeshActor("/Game/ConZ_Files/Landscape/Distant_Models/C_3/C_3_Church/SM_C_3_Church_Distant_LOD_01.SM_C_3_Church_Distant_LOD_01"));
        Assert.Empty(ctx.Services.Projects.Current!.Journal.Applied);
        Assert.True(map.AddMeshActor(SyntheticLevels.RockPackage + ".SM_Rock")); // a real object still goes in
    }
}
