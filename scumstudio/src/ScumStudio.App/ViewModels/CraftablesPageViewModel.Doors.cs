using System.Globalization;
using Microsoft.Extensions.Logging;
using ScumStudio.App.Localization;
using ScumStudio.Assets.Catalog;
using ScumStudio.Core.Geometry;
using ScumStudio.Modding.Crafting;

namespace ScumStudio.App.ViewModels;

/// <summary>
/// Doors that open (owner, 2026-10-29: "we can't craft doors that can be opened … I want players to use the doors of a prefab
/// house"): the kind Door clones the game's single wooden door with the craftable's mesh on its leaf (<see cref="CraftKind.Door"/>).
/// </summary>
public sealed partial class CraftablesPageViewModel
{
    /// <summary>Reads the game's door family and how <paramref name="row"/>'s mesh fits its leaf, on a worker (once per row).</summary>
    private async Task ShowDoorAsync(CraftableRowViewModel row, AssetCatalog catalog, CancellationToken cancellationToken)
    {
        if (row.IsItem || row.DoorLoaded)
        {
            return;
        }

        var craftable = row.ToModel();
        var project = _services.Projects.Current?.DirectoryPath;
        try
        {
            var (family, fit) = await Task.Run(() =>
            {
                var door = ElementFamilies.Of(catalog, CraftablesPlanner.DoorElement);
                return (door, door is null ? default : CraftablesPlanner.FitDoorLeaf(catalog, craftable, door.Element, project));
            }, cancellationToken).ConfigureAwait(true);
            if (!cancellationToken.IsCancellationRequested && ReferenceEquals(_services.Workspace.Catalog, catalog))
            {
                row.SetDoor(family, fit.Fit, fit.Mesh, fit.Stock);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _services.Logger.LogWarning("The game's door of {Source} not read: {Message}", row.Source, ex.Message);
        }
    }
}

/// <summary>The door of a craftable: the game's door family, its leaf fit and "placed without a door frame".</summary>
public sealed partial class CraftableRowViewModel
{
    private bool? _freeDoor;
    private bool _freeDoorSet;
    private DoorFit? _doorFit;
    private BoundingBox _doorMesh = BoundingBox.Empty;
    private BoundingBox _doorStock = BoundingBox.Empty;

    /// <summary>The names whose values follow the kind and the door family (a property: <see cref="BuildingNames"/> is built from it in another file).</summary>
    private static string[] DoorNames =>
        [nameof(IsDoor), nameof(ShownElement), nameof(HasShownElement), nameof(ShowsElementCard), nameof(ShownNote), nameof(FreeDoor), nameof(DoorFitText)];

    /// <summary>A door that opens (<see cref="CraftKind.Door"/>).</summary>
    public bool IsDoor => Kind == CraftKind.Door;

    /// <summary>The game's single wooden door family the door is cloned from, with its levels' values (null until read).</summary>
    public ElementEditorViewModel? DoorEditor { get; private set; }

    /// <summary>The family was read (<see cref="SetDoor"/>).</summary>
    internal bool DoorLoaded { get; private set; }

    /// <summary>The element editor's family: the door's for a door, else its own element's.</summary>
    public ElementEditorViewModel? ShownElement => IsDoor ? DoorEditor : Element;

    /// <summary>The element editor's values are shown.</summary>
    public bool HasShownElement => ShowsElementCard && ShownElement is not null;

    /// <summary>The element editor card is shown: a clone of the game's element or a door.</summary>
    public bool ShowsElementCard => IsElement || IsDoor;

    /// <summary>Why the editor shows no values (its source is no element; the game's door could not be read), or null.</summary>
    public string? ShownNote => IsDoor ? (DoorLoaded && DoorEditor is null ? Loc.T("Craftables.Door.NotRead") : null) : ElementNote;

    /// <summary>Placed anywhere without a door frame, its leaf at its mesh's own size (<see cref="Craftable.FreeDoor"/>).</summary>
    public bool FreeDoor
    {
        get => FreeDoorModel == true;
        set
        {
            if (value == FreeDoor)
            {
                return;
            }

            _freeDoorSet = true;
            _freeDoor = value ? true : null;
            OnPropertyChanged(nameof(FreeDoor));
            OnPropertyChanged(nameof(DoorFitText));
            Changed();
        }
    }

    /// <summary>
    /// "Your mesh: 91 × 205 cm, turning on its −X edge. In a frame its leaf is fitted …", the hinge problem, or null until the
    /// sizes are read.
    /// </summary>
    public string? DoorFitText
    {
        get
        {
            if (!DoorLoaded || DoorEditor is null)
            {
                return null;
            }

            if (_doorFit is not { } fit)
            {
                return Loc.T("Craftables.Door.Fit.Unread");
            }

            string Cm(float v) => v.ToString("0", CultureInfo.CurrentCulture);
            string Times(float v) => v.ToString("0.##", CultureInfo.CurrentCulture);
            var (width, height) = (Cm(_doorMesh.Size.X), Cm(_doorMesh.Size.Z));
            if (!fit.Fits)
            {
                return Loc.F("Craftables.Door.Fit.Problem", width, height, Loc.T(fit.Hinge == DoorHinge.AlongY ? "Craftables.Door.Hinge.AlongY" : "Craftables.Door.Hinge.Off"));
            }

            var (opening, high, wide, tall) = (Cm(_doorStock.Max.X), Cm(_doorStock.Size.Z), Times(fit.Scale.X), Times(fit.Scale.Z));
            if (fit.Hinge == DoorHinge.Middle)
            {
                return FreeDoor ? Loc.F("Craftables.Door.FreeFitMiddle", width, height) : Loc.F("Craftables.Door.FitMiddle", width, height, opening, high, wide, tall);
            }

            var edge = fit.Hinge == DoorHinge.MinX ? "−X" : "+X";
            return FreeDoor ? Loc.F("Craftables.Door.FreeFit", width, height, edge) : Loc.F("Craftables.Door.Fit", width, height, edge, opening, high, wide, tall);
        }
    }

    private bool? FreeDoorModel => _freeDoorSet ? _freeDoor : _source.FreeDoor;

    /// <summary>The game's door family and how the mesh (<paramref name="mesh"/>) fits its leaf (<paramref name="stock"/>), or null when unreadable.</summary>
    internal void SetDoor(ElementFamily? family, DoorFit? fit, BoundingBox mesh, BoundingBox stock)
    {
        DoorLoaded = true;
        var quiet = _quiet;
        _quiet = true;
        DoorEditor = family is null ? null : new ElementEditorViewModel(family, _source.Kind == CraftKind.Door ? _source.Element : null, Changed);
        (_doorFit, _doorMesh, _doorStock) = (fit, mesh, stock);
        foreach (var name in DoorNames)
        {
            OnPropertyChanged(name);
        }

        _quiet = quiet;
    }
}
