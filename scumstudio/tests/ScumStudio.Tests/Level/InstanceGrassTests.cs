using ScumStudio.Level.Editing;
using ScumStudio.Level.World;
using TransformValue = ScumStudio.Level.Model.TransformValue;

namespace ScumStudio.Tests.Level;

/// <summary>
/// "Clear grass under it" of one copied or moved instance (Discord, #bug-reports, a user, 2026-10-23: copies of a stack "behave
/// as instance, not as mesh" and had no such option): the journal, undo, the copy's default, delete, page filter and sector reset.
/// </summary>
public sealed class InstanceGrassTests
{
    private const string Tile = "/Game/ConZ_Files/Maps/The_Island/Landscape_A_0_1c";
    private const string Farm = "/Game/ConZ_Files/Maps/The_Island/B_1_Farm";

    [Fact]
    public void AnInstancesSettingIsJournaledUndoneAndGoesWithIt()
    {
        var stock = new InstanceRef(Tile, "InstancedFoliageActor_0", "Rocks", 3);
        var copy = new InstanceRef(Tile, "InstancedFoliageActor_0", "Rocks", 40);
        var made = new AddInstanceOp(copy, TransformValue.At(10, 20, 0)) { ClearGrass = true }; // a copy made with the Settings default
        var state = new EditState();
        Assert.False(state.ClearsGrass(stock)); // a stock instance: off
        state.Apply(made);
        Assert.True(state.ClearsGrass(copy));
        Assert.Equal([copy], state.GrassClearingInstances);

        // Off and back: back to the default leaves no setting; the old value must match (edit out of date otherwise).
        var off = new SetInstanceClearGrassOp(copy, null, false);
        state.Apply(off);
        Assert.False(state.ClearsGrass(copy));
        Assert.Empty(state.GrassClearingInstances);
        Assert.NotNull(state.Validate(new SetInstanceClearGrassOp(copy, null, true)));
        state.Apply(off.Inverse());
        Assert.Null(state.GetClearGrass(copy));
        Assert.True(state.ClearsGrass(copy));

        // The journal keeps both: an old journal's copy without the property reads as off.
        Assert.Equal(made, EditOp.FromJson(made.ToJson()));
        Assert.Equal(off, EditOp.FromJson(off.ToJson()));
        Assert.DoesNotContain("clearGrass", (made with { ClearGrass = null }).ToJson(), StringComparison.OrdinalIgnoreCase);
        Assert.Null(Assert.IsType<AddInstanceOp>(EditOp.FromJson((made with { ClearGrass = null }).ToJson())).ClearGrass);

        // Deleted (taken out of the project) its setting goes with it; undoing that gives it back, and then the switch
        // undoes too (the removal alone brought the copy back as it was made, and the switch's undo was out of date).
        state.Apply(off);
        var removed = EditOpFactory.RemoveAddedInstance(made, state);
        state.Apply(removed);
        Assert.Null(state.GetClearGrass(copy));
        Assert.Equal(removed, EditOp.FromJson(removed.ToJson()));
        Assert.Null(state.Validate(removed.Inverse()));
        state.Apply(removed.Inverse());
        Assert.False(state.ClearsGrass(copy));
        Assert.Null(state.Validate(off.Inverse()));
        state.Apply(off.Inverse());
        Assert.True(state.ClearsGrass(copy));

        // A moved stock instance switched on; a deleted one cannot be.
        state.Apply(new SetInstanceTransformOp(stock, TransformValue.At(0, 0, 0), TransformValue.At(500, 0, 0)));
        state.Apply(new SetInstanceClearGrassOp(stock, null, true));
        Assert.True(state.ClearsGrass(stock));
        state.Apply(new DeleteInstanceOp(stock));
        Assert.NotNull(state.Validate(new SetInstanceClearGrassOp(stock, true, null)));
        state.Apply(new RestoreInstanceOp(stock));

        // One page's mod keeps only its levels' settings.
        var farm = new InstanceRef(Farm, "Stack_ISMA", "Pallets", 7);
        state.Apply(new AddInstanceOp(farm, TransformValue.At(1, 2, 3)) { ClearGrass = true });
        var tileOnly = state.Where(l => string.Equals(l, Tile, StringComparison.OrdinalIgnoreCase), _ => false, holes: false);
        Assert.True(tileOnly.ClearsGrass(stock));
        Assert.False(tileOnly.ClearsGrass(farm));

        // A sector reset takes every setting of the sector back with its copies, and its undo gives them back.
        var plan = state.PlanSectorReset(new MapCell('A', 0));
        Assert.NotNull(plan.Op);
        var before = (state.ClearsGrass(stock), state.ClearsGrass(copy), state.ClearsGrass(farm));
        state.Apply(plan.Op!);
        Assert.Equal((false, false, true), (state.ClearsGrass(stock), state.ClearsGrass(copy), state.ClearsGrass(farm)));
        state.Apply(plan.Op!.Inverse());
        Assert.Equal(before, (state.ClearsGrass(stock), state.ClearsGrass(copy), state.ClearsGrass(farm)));
    }
}
