using CommunityToolkit.Mvvm.ComponentModel;
using ScumStudio.App.Localization;
using ScumStudio.Level.Editing;
using ScumStudio.Level.Export;
using ScumStudio.Level.Model;

namespace ScumStudio.App.ViewModels;

/// <summary>
/// "Clear grass under it" (owner and a Discord user, 2026-10-09: "I placed a bridge and the meadow grass grows through
/// it"): a checkbox for the placed or moved objects of the selection (one actor or instance, or the whole actors and the
/// copied or moved instances of a multi-selection). Every change is a <see cref="SetClearGrassOp"/> (an instance's a
/// <see cref="SetInstanceClearGrassOp"/>); the export does the clearing (see <see cref="GrassClearing"/>). The
/// view draws no landscape grass, so there is none to hide; bushes stay (the export leaves the game's foliage as cooked).
/// </summary>
public sealed partial class MapPageViewModel
{
    private bool _syncingGrass;

    /// <summary>True when the selection has a placed or moved object.</summary>
    [ObservableProperty]
    private bool _hasGrassOption;

    /// <summary>On: the export clears the grass and bushes under the selected objects.</summary>
    [ObservableProperty]
    private bool _clearsGrass;

    /// <summary>
    /// The selected objects the setting applies to: added, moved or bent actors, and added or moved instances (Discord, a
    /// user, 3.6.0: a copied stack "behaves as instance, not as mesh" and had no option).
    /// </summary>
    private (List<ActorItemViewModel> Actors, List<InstanceRef> Instances) GrassTargets()
    {
        if (_services.Projects.Current?.State is not { } state)
        {
            return ([], []);
        }

        var actors = new List<ActorItemViewModel>();
        var instances = new List<InstanceRef>();
        List<(ActorItemViewModel Item, SelectedInstance? Instance)> picked = HasGroup
            ? GroupItems().Select(g => (g.Item, g.Instance)).ToList()
            : SelectedActor is { } selected ? [(selected, SelectedInstanceInfo())] : [];
        foreach (var (item, sel) in picked.Where(p => !p.Item.IsDeleted))
        {
            if (sel?.Instance is not null && RefOf(sel) is var instance && (state.IsAdded(instance) || state.GetInstanceOverride(instance) is not null))
            {
                if (!state.IsDeleted(instance))
                {
                    instances.Add(instance);
                }
            }
            else if ((sel is null || !HasGroup) && (item.IsAdded || state.GetTransformOverride(item.Reference) is not null || state.Bends.ContainsKey(item.Reference)))
            {
                actors.Add(item); // one part or stock instance picked alone: the setting of the object it belongs to
            }
        }

        return (actors.Distinct().ToList(), instances.Distinct(InstanceRef.Comparer).ToList());
    }

    /// <summary>
    /// "Clear grass and spawns under it" for a new instance of <paramref name="component"/> (Ctrl+D, Paste, a prefab): the
    /// Settings default for a part of a building, bridge or stack, as for any copied object; null (off) for a tree, bush or
    /// rock of the foliage, which the game grows grass under and whose box would bare the ground under the whole crown.
    /// </summary>
    private bool? CopyClearsGrass(ActorRecord owner, ComponentRecord component) =>
        _services.Settings.Load().Ui.ClearGrassUnderNewObjects && !FarPlacement.IsFoliage(owner, component) ? true : null;

    /// <summary>Shows the selection's setting (called with the selection's other panels and after every edit).</summary>
    private void RefreshGrassOption()
    {
        _syncingGrass = true;
        try
        {
            var (actors, instances) = GrassTargets();
            var state = _services.Projects.Current?.State;
            HasGrassOption = actors.Count + instances.Count > 0;
            ClearsGrass = state is not null && HasGrassOption && actors.All(t => state.ClearsGrass(t.Reference)) && instances.All(state.ClearsGrass);
        }
        finally
        {
            _syncingGrass = false;
        }
    }

    partial void OnClearsGrassChanged(bool value)
    {
        if (_syncingGrass || _services.Projects.Current?.State is not { } state)
        {
            return;
        }

        // Back to the default leaves no setting behind (on for added objects, off for moved ones; an instance as it was copied).
        var (actors, instances) = GrassTargets();
        var ops = actors.Where(t => state.ClearsGrass(t.Reference) != value)
            .Select(t => (EditOp)new SetClearGrassOp(t.Reference, state.GetClearGrass(t.Reference), value == state.IsAdded(t.Reference) ? null : value))
            .Concat(instances.Where(i => state.ClearsGrass(i) != value).Select(i => (EditOp)new SetInstanceClearGrassOp(i, state.GetClearGrass(i),
                value == (state.AddedInstances.GetValueOrDefault(i)?.ClearGrass == true) ? null : value)))
            .ToList();
        if (ops.Count > 0)
        {
            try
            {
                var entry = _services.Projects.Apply(ops.Count == 1 ? ops[0] : new BatchOp(Loc.T("Map.Grass.Clear"), ops));
                _services.Notifications.Info(Loc.T("Map.Grass.Title"), entry.Op.Describe());
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException)
            {
                _services.Notifications.Error(Loc.T("Map.Grass.Title"), ex.Message);
            }
        }

        RefreshHiddenIds();
    }
}
