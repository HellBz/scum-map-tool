using System.Globalization;
using System.Numerics;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using ScumStudio.Assets.Catalog;
using ScumStudio.Assets.Meshes;
using ScumStudio.Core.Geometry;
using ScumStudio.Modding.Cloning;
using ScumStudio.Modding.Tuning;

namespace ScumStudio.Modding.Crafting;

/// <summary>Which edge of a door leaf mesh its pivot is on: the game turns a leaf about its mesh's pivot.</summary>
public enum DoorHinge
{
    /// <summary>On its -X edge, the leaf running along +X: the game's own base door leaves.</summary>
    MinX,

    /// <summary>On its +X edge, the leaf running along -X (the stadium's and the hangar's house doors).</summary>
    MaxX,

    /// <summary>
    /// In its middle: it turns about its middle like a pivot door. Every imported model's is (the import puts its pivot at the
    /// bottom centre, <c>UeCook</c>).
    /// </summary>
    Middle,

    /// <summary>Neither on an X edge nor in its middle: it would turn about another point.</summary>
    Off,

    /// <summary>Its width runs along Y (the school's house doors): it would stand across the opening.</summary>
    AlongY,
}

/// <summary>
/// A leaf mesh fitted into the place of a stock door leaf: the door Blueprint's leaf component (<c>Door Mesh</c>) gets
/// <paramref name="Scale"/> and <paramref name="Location"/> (cm, the pivot's place); only a <see cref="Fits"/> one is written.
/// </summary>
public sealed record DoorFit(Vector3 Scale, Vector3 Location, DoorHinge Hinge)
{
    /// <summary>The pivot is on a vertical edge across the opening or in its middle: the leaf turns on its hinge, or like a pivot door.</summary>
    public bool Fits => Hinge is DoorHinge.MinX or DoorHinge.MaxX or DoorHinge.Middle;
}

/// <summary>
/// <see cref="CraftKind.Door"/> craftables (owner, 2026-10-29: "we can't craft doors that can be opened … I want doors from
/// prefab houses craftable"): the game's single wooden door is cloned with its whole family (<see cref="DoorElement"/>), and
/// so is each level's door Blueprint (<c>_doorClass</c>, native <c>RegularDoorStatic</c>: the actor the element spawns, which
/// opens, closes, takes locks and plays the sounds). Its leaf is one component, <c>Door Mesh</c>, the native <c>Mesh</c>
/// the game turns between <c>_closedRotation</c> and <c>_openRotation</c> about its pivot; the clone's leaf shows the
/// craftable's mesh, the game's door logic stays. The game's base doors are two elements: a frame (built first, part of a
/// wall) and the door that snaps into its door socket (<c>OutSocketTypes</c> 32); the craftable replaces the door, not the
/// frame. Snapped into a frame, the leaf is fitted to the opening the way the game's own house doors place theirs
/// (<c>BP_Door_01</c>: <c>RelativeLocation</c> and <c>RelativeScale3D</c> on its <c>Door Mesh</c>); placed freely
/// (<see cref="Craftable.FreeDoor"/>) it keeps its mesh's own size and pivot.
/// </summary>
public static partial class CraftablesPlanner
{
    /// <summary>The leaf component of a door Blueprint (the native <c>Mesh</c> of <c>ADoor</c>).</summary>
    public const string DoorLeafComponent = "Door Mesh";

    /// <summary>How far from an X edge or the middle (share of its width) the pivot may be and still count as there (the game's leaves: 3-5 % from the edge).</summary>
    public const float HingeTolerance = 0.15f;

    /// <summary>
    /// How a leaf with bounds <paramref name="mesh"/> fills the place of a stock leaf with bounds <paramref name="stock"/> (both
    /// in their mesh's own space, the pivot being the hinge): the width is scaled to the stock leaf's reach from its hinge and
    /// the height to its height with the bottom on its bottom; the thickness keeps its size, centred on the stock leaf's. A leaf
    /// along +X keeps the game's hinge axis; one along -X gets its hinge on the far side of the opening; one with its pivot in
    /// its middle (an imported model) fills the same opening with its pivot in the opening's middle.
    /// </summary>
    public static DoorFit FitDoorLeaf(BoundingBox stock, BoundingBox mesh)
    {
        var size = mesh.Size;
        if (mesh.IsEmpty || stock.IsEmpty || !float.IsFinite(size.X + size.Y + size.Z) || size.X < 1 || size.Z < 1 || stock.Max.X < 1 || stock.Size.Z < 1)
        {
            return new DoorFit(Vector3.One, Vector3.Zero, DoorHinge.Off);
        }

        if (size.Y > size.X)
        {
            return new DoorFit(Vector3.One, Vector3.Zero, DoorHinge.AlongY);
        }

        var hinge = MathF.Abs(mesh.Min.X) <= MathF.Abs(mesh.Max.X) ? DoorHinge.MinX : DoorHinge.MaxX;
        var reach = hinge == DoorHinge.MinX ? mesh.Max.X : -mesh.Min.X; // from the pivot to the far edge
        var high = stock.Size.Z / size.Z;
        var (y, z) = (stock.Center.Y - mesh.Center.Y, stock.Min.Z - high * mesh.Min.Z);
        if (MathF.Min(MathF.Abs(mesh.Min.X), MathF.Abs(mesh.Max.X)) <= HingeTolerance * size.X && reach >= 1)
        {
            return new DoorFit(Round(new Vector3(stock.Max.X / reach, 1, high), 3), Round(new Vector3(hinge == DoorHinge.MinX ? 0 : stock.Max.X, y, z), 1), hinge);
        }

        if (MathF.Abs(mesh.Center.X) > HingeTolerance * size.X)
        {
            return new DoorFit(Vector3.One, Vector3.Zero, DoorHinge.Off);
        }

        var wide = stock.Max.X / size.X;
        return new DoorFit(Round(new Vector3(wide, 1, high), 3), Round(new Vector3(stock.Max.X / 2 - wide * mesh.Center.X, y, z), 1), DoorHinge.Middle);
    }

    /// <summary>
    /// How <paramref name="craftable"/>'s mesh fits the leaf of the game's door element <paramref name="element"/> (a level of
    /// its door family), or null with the reason one of the two cannot be read. <paramref name="projectDirectory"/> is where an
    /// imported model's files are.
    /// </summary>
    public static (DoorFit? Fit, BoundingBox Mesh, BoundingBox Stock, string? Problem) FitDoorLeaf(AssetCatalog catalog, Craftable craftable, string element, string? projectDirectory)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(craftable);
        var (mesh, why) = MeshBounds(catalog, craftable, projectDirectory);
        if (mesh is not { } own)
        {
            return (null, BoundingBox.Empty, BoundingBox.Empty, why);
        }

        var leaf = ElementFamilies.DoorClassOf(catalog, PackageMap.Normalize(element)) is { } door ? StaticMeshImports(catalog, door).FirstOrDefault() : null;
        if (leaf is null || ReadBounds(catalog, leaf) is not { } stock)
        {
            return (null, own, BoundingBox.Empty, $"the game's door leaf of {PackageMap.Leaf(element)} could not be read");
        }

        return (FitDoorLeaf(stock, own), own, stock, null);
    }

    /// <summary>"its pivot is neither …": why a leaf of <paramref name="hinge"/> is not fitted, or null when it is.</summary>
    public static string? HingeProblem(DoorHinge hinge) => hinge switch
    {
        DoorHinge.Off => "its pivot is neither on its left or right edge nor in its middle, so it would turn about another point",
        DoorHinge.AlongY => "its width runs along Y, so it would stand across the opening",
        _ => null,
    };

    /// <summary>
    /// Each level's door Blueprint (<c>_doorClass</c>) cloned as <c>BP_&lt;Token&gt;_Door</c> (<c>_Door_L&lt;n&gt;</c> for an
    /// upgrade), its leaf mesh redirected to <paramref name="mesh"/> unless the craftable keeps the game's look.
    /// </summary>
    private static void AddDoorClasses(AssetCatalog catalog, ElementFamily family, string token, string mesh, bool ownLook, Action<string, string> add, List<KeyValuePair<string, string>> redirects)
    {
        for (var n = 0; n < family.Levels.Count; n++)
        {
            var level = family.Levels[n].Element;
            if (ElementFamilies.DoorClassOf(catalog, level) is not { } door || NativeClassOf(catalog, door) != "RegularDoorStatic")
            {
                throw new ArgumentException($"{PackageMap.Leaf(level)} turns no single door leaf (RegularDoorStatic); a door is made on the game's single doors only");
            }

            add(door, n == 0 ? $"BP_{token}_Door" : $"BP_{token}_Door_L{n.ToString(CultureInfo.InvariantCulture)}");
            if (!ownLook)
            {
                foreach (var leaf in StaticMeshImports(catalog, door).Where(l => !redirects.Any(r => string.Equals(r.Key, l, StringComparison.OrdinalIgnoreCase))))
                {
                    redirects.Add(new(leaf, mesh));
                }
            }
        }
    }

    /// <summary>
    /// A door's own edits: placed freely, every level's <c>_canBePlacedWithoutSnapping</c> true and the leaf at its mesh's own
    /// size; snapped into a frame, each level's leaf fitted to the game's leaf there (<see cref="FitDoorLeaf(BoundingBox, BoundingBox)"/>).
    /// A leaf that does not turn on a hinge is a warning and keeps its own size.
    /// </summary>
    private static void AddDoorEdits(AssetCatalog catalog, Craftable craftable, ElementFamily family, PackageMap map, Action<string, string, string, string> edit, List<string> warnings,
        string? projectDirectory)
    {
        var mesh = GamePath(PackageMap.Normalize(craftable.Mesh));
        if (craftable.FreeDoor == true)
        {
            foreach (var level in family.Levels)
            {
                edit(map.Map(level.Element)!, $"Default__{PackageMap.Leaf(level.Element)}_C", "_canBePlacedWithoutSnapping", "true");
            }

            warnings.Add($"{craftable.Name}: placed without a door frame, its door leaf keeps its mesh's own size and pivot; check in game that it stands in your building's opening.");
            return;
        }

        if (family.Levels.Any(l => StaticMeshImports(catalog, l.Element).Contains(mesh, StringComparer.OrdinalIgnoreCase)))
        {
            return; // the game's own leaf in the game's frame
        }

        DoorFit? first = null;
        foreach (var level in family.Levels)
        {
            var (fit, _, _, problem) = FitDoorLeaf(catalog, craftable, level.Element, projectDirectory);
            if (fit is not { Fits: true })
            {
                // Not "set the pivot in a 3D tool": the import puts every model's pivot at its bottom centre (UeCook).
                warnings.Add($"{craftable.Name}: its door leaf is not fitted to the door frame's opening ({problem ?? HingeProblem(fit!.Hinge)}); it keeps its mesh's own size."
                    + (problem is null ? " Pick a mesh whose pivot is on its hinge edge or in its middle, with its width along X." : string.Empty));
                return;
            }

            var door = map.Map(ElementFamilies.DoorClassOf(catalog, level.Element)!)!;
            var component = map.RemapObject(DoorLeafComponent);
            edit(door, component, "RelativeScale3D", TunableValue.Format(fit.Scale.X, fit.Scale.Y, fit.Scale.Z));
            edit(door, component, "RelativeLocation", TunableValue.Format(fit.Location.X, fit.Location.Y, fit.Location.Z));
            first ??= fit;
        }

        string Text(float v) => v.ToString("0.##", CultureInfo.InvariantCulture);
        var turning = first!.Hinge switch
        {
            DoorHinge.MinX => "turning on its -X edge",
            DoorHinge.MaxX => "turning on its +X edge",
            _ => "turning about its middle like a pivot door: its pivot is there, as every imported model's is",
        };
        warnings.Add($"{craftable.Name}: its door leaf is fitted to the door frame's opening (x{Text(first.Scale.X)} wide, x{Text(first.Scale.Z)} high, {turning}); while placing, the ghost shows the mesh at its own size. Check in game how it opens and where a lock sits on it.");
    }

    /// <summary>
    /// The bounds of the craftable's mesh (a model imported from a 3D file is read from its own folder in
    /// <paramref name="projectDirectory"/>), or null with why it cannot be read.
    /// </summary>
    private static (BoundingBox? Bounds, string? Why) MeshBounds(AssetCatalog catalog, Craftable craftable, string? projectDirectory)
    {
        AssetCatalog? own = null;
        try
        {
            if (craftable.Imported is { } imported)
            {
                if (ImportedMeshFolder(projectDirectory, imported) is not { } folder)
                {
                    return (null, $"its imported model's files are not in the project's {imported} folder");
                }

                own = AssetCatalog.OpenLoose(folder);
            }

            return (own ?? catalog).LoadFirstExport<UStaticMesh>(PackageMap.Normalize(craftable.Mesh)) is { } loaded
                ? (MeshExtractor.DescribeStaticMesh(loaded).Bounds, null)
                : (null, $"its mesh {PackageMap.Leaf(craftable.Mesh)} could not be read");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return (null, $"its mesh {PackageMap.Leaf(craftable.Mesh)} could not be read: {ex.GetType().Name}");
        }
        finally
        {
            own?.Dispose();
        }
    }

    private static BoundingBox? ReadBounds(AssetCatalog catalog, string mesh)
    {
        try
        {
            return catalog.LoadFirstExport<UStaticMesh>(PackageMap.Normalize(mesh)) is { } loaded ? MeshExtractor.DescribeStaticMesh(loaded).Bounds : null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null; // an unreadable leaf: nothing to fit to
        }
    }

    private static Vector3 Round(Vector3 v, int digits) => new(MathF.Round(v.X, digits), MathF.Round(v.Y, digits), MathF.Round(v.Z, digits));
}
