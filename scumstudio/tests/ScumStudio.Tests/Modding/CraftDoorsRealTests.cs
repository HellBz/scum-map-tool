using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Core.i18N;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.UObject;
using ScumStudio.Assets.Catalog;
using ScumStudio.Level.Export;
using ScumStudio.Level.Projects;
using ScumStudio.Modding.Catalog;
using ScumStudio.Modding.Cloning;
using ScumStudio.Modding.Crafting;
using ScumStudio.Modding.Tuning;
using ScumStudio.Pak;
using Xunit.Abstractions;

namespace ScumStudio.Tests.Modding;

/// <summary>
/// r41 on the real game (SCUM 1.3.4, <c>SCUM_PAKS</c>, and <c>SCUM_SERVER_PAKS</c> for the server role; Discord #general
/// 2026-10-29): a handrail built on the chair's element with 200 health instead of 20; a door that opens made from a house's
/// door mesh (the game's single wooden door with that mesh on its leaf); the old cabin's door, which said "overlapping" when
/// snapped into the cabin. Every export is read back from its pak with the game's reader (CUE4Parse).
/// </summary>
public sealed class CraftDoorsRealTests(ITestOutputHelper output)
{
    private const string Elements = "/Game/ConZ_Files/BaseBuilding/BaseElements/";
    private const string NewWalls = Elements + "NewWalls/";
    private const string Doors = "/Game/ConZ_Files/BaseBuilding/Doors/";
    private const string Placeables = "/Game/ConZ_Files/Items/Crafting/Recipes/Placeables/";
    private const string Chair = Elements + "BP_Chair_Improvised_Wood";
    private const string CabinDoor = Elements + "BP_Base_CabinDoor";
    private const string HouseDoor = "/Game/ConZ_Files/Models/Buildings/Abandoned_City/Buildings/Palace_Energetik/Objects/BP_Door_100x210_01"; // leaf along +X
    private const string StadiumDoor = "/Game/ConZ_Files/Models/Buildings/Abandoned_City/Buildings/Pripyat_Stadium/Props/BP_PS_Door_01"; // leaf along -X
    private const string SchoolDoor = "/Game/ConZ_Files/Models/Buildings/Abandoned_School/BP_DoorNarrow_door"; // leaf along Y

    private static AssetCatalog Open(string folder) => AssetCatalog.OpenPaks(folder, new AssetCatalogOptions { AesKey = AesKeyText.FromEnvironmentOrStore() });

    /// <summary>The client catalog, then the server's when <c>SCUM_SERVER_PAKS</c> is set.</summary>
    private async Task BothRolesAsync(Func<AssetCatalog, ProjectSourceRole, Task> check)
    {
        using (var client = Open(RealPaks.Folder!))
        {
            await check(client, ProjectSourceRole.Client);
        }

        if (Environment.GetEnvironmentVariable("SCUM_SERVER_PAKS") is { Length: > 0 } server && Directory.Exists(server))
        {
            using var dedicated = Open(server);
            await check(dedicated, ProjectSourceRole.Server);
        }
        else
        {
            output.WriteLine("SCUM_SERVER_PAKS not set: the server role was not checked.");
        }
    }

    /// <summary>
    /// A handrail built on the chair's element (owner's promise: "yup ill add this"): Health 200 reaches its element in both roles,
    /// the repair per use stays the game's 1000 × 100 ÷ the repair cost (not scaled with the health), a station's health its
    /// workbench element, and the game's chair and workbench are not in the pak.
    /// </summary>
    [PaksFact]
    public async Task AHandrailGets200HealthInItsOwnElementInBothRoles()
    {
        await BothRolesAsync(async (catalog, role) =>
        {
            Assert.Equal(20f, CraftablesPlanner.GameHealth(catalog, CraftKind.Furniture));
            Assert.Equal(2000f, CraftablesPlanner.GameHealth(catalog, CraftKind.Station));
            var handrail = PackageFiles(catalog).FirstOrDefault(p => PackageMap.Leaf(p).Contains("Handrail", StringComparison.OrdinalIgnoreCase)
                && catalog.GetExports(p).Any(e => e.ClassName == "StaticMesh")) ?? CraftablesPlanner.MeshOf(catalog, Chair)!;
            output.WriteLine($"{role}: handrail mesh {handrail}");
            var rail = new Craftable
            {
                Name = "Handrail", Token = "SS_Handrail_Test", Source = handrail, Mesh = handrail, Kind = CraftKind.Furniture, SizeMeters = 1.5f,
                Ingredients = [new("CI_Plank", 2)], Health = 200, RepairCostPercent = 200, Exported = false,
            };
            var forge = rail with { Name = "Forge", Token = "SS_Forge_Test", Kind = CraftKind.Station, Health = 5000, RepairCostPercent = null };
            using var temp = new ScumStudio.Tests.Level.LevelTempDirectory();
            var result = await ExportAsync(catalog, temp.Combine("out"), role, rail, forge);

            var element = Load(result, Elements + "BP_SS_Handrail_Test.Default__BP_SS_Handrail_Test_C");
            Assert.Equal(200f, element.GetOrDefault<float>("_healthPoints"));
            Assert.Equal(500f, element.GetOrDefault<FStructFallback>("_repairableParams").GetOrDefault<float>("HealthRepairedPerUse")); // 1000 × 100 ÷ 200
            Assert.Equal("Handrail", element.GetOrDefault<FText>("_name").Text);
            var station = Load(result, Elements + "BP_SS_Forge_Test.Default__BP_SS_Forge_Test_C");
            Assert.Equal(5000f, station.GetOrDefault<float>("_healthPoints"));

            // Only new packages: the game's chair and workbench keep their 20 and 2000.
            Assert.All(result.Assets, a => Assert.False(catalog.PackageExists(a.PackagePath), a.PackagePath));
            Assert.Equal("20", Stored(catalog, Chair)["_healthPoints"].Value);
        });
    }

    /// <summary>
    /// A door that opens, from the door mesh of a house (owner: "I want doors from prefab houses craftable"): the game's single
    /// wooden door is cloned with its three upgrades and each level's door Blueprint; the leaf of every door Blueprint shows the
    /// house's mesh, fitted to the frame's opening (its hinge on the game's hinge axis, the size of the game's leaf), and everything
    /// else of the door is the game's: native RegularDoorStatic, BaseDoor, two locks, the wooden door's sounds, the recipe chain.
    /// Placed without a frame, every level can be placed without snapping and the leaf keeps its own size. A house door hinged on
    /// its other edge gets its hinge on the far jamb; a mesh with its pivot in its middle keeps its size, with a warning.
    /// </summary>
    [PaksFact]
    public async Task AHouseDoorBecomesTheGamesWoodenDoorWithItsLeafInBothRoles()
    {
        await BothRolesAsync(async (catalog, role) =>
        {
            var mesh = CraftablesPlanner.StaticMeshImports(catalog, HouseDoor).Single(m => PackageMap.Leaf(m) == "SM_Door_100x210_01");
            var door = Describe(catalog, mesh) with { Name = "House Door", Token = "SS_House_Door_Test", Kind = CraftKind.Door, Exported = false };
            var family = ElementFamilies.Of(catalog, CraftablesPlanner.DoorElement)!;
            Assert.Equal(["BP_Base_BasicDoor_Single", "BP_Base_Door_Upgr1_Single", "BP_Base_Door_Upgr2_Single", "BP_Base_Door_Upgr3_Single"], family.Levels.Select(l => PackageMap.Leaf(l.Element)));
            var stockHealth = family.Levels.Select(l => Stored(catalog, l.Element)["_healthPoints"].Value).ToList();
            Assert.Equal(["100", "200", "400", "800"], stockHealth);

            using var temp = new ScumStudio.Tests.Level.LevelTempDirectory();
            var result = await ExportAsync(catalog, temp.Combine("framed"), role, door);
            using var pak = AssetCatalog.OpenPaks(result.PakPath!);
            Assert.All(result.Assets, a => Assert.False(catalog.PackageExists(a.PackagePath), a.PackagePath)); // nothing of the game is replaced
            for (var n = 0; n < family.Levels.Count; n++)
            {
                var suffix = n == 0 ? string.Empty : $"_L{n}";
                var elementPath = NewWalls + "BP_SS_House_Door_Test" + suffix;
                var doorPath = Doors + "BP_SS_House_Door_Test_Door" + suffix;
                var recipePath = Placeables + "CR_SS_House_Door_Test" + (n == 0 ? string.Empty : $"_Up{n}");
                foreach (var path in new[] { elementPath, doorPath, recipePath })
                {
                    Assert.Contains(result.Assets, a => string.Equals(a.PackagePath, path, StringComparison.OrdinalIgnoreCase));
                }

                // The element: the clone's door Blueprint, the house's mesh for its ghost, the game's health, a door frame needed.
                var element = Load(result, $"{elementPath}.Default__{PackageMap.Leaf(elementPath)}_C");
                Assert.Equal($"{doorPath}.{PackageMap.Leaf(doorPath)}_C", PathOf(element.GetOrDefault<FPackageIndex>("_doorClass")));
                Assert.Equal($"{mesh}.{PackageMap.Leaf(mesh)}", PathOf(element.GetOrDefault<FPackageIndex>("StaticMesh")));
                Assert.True(element.GetOrDefault<bool>("_isDoor"));
                Assert.Equal(float.Parse(stockHealth[n], System.Globalization.CultureInfo.InvariantCulture), element.GetOrDefault<float>("_healthPoints"));
                Assert.False(element.GetOrDefault<bool>("_canBePlacedWithoutSnapping", true));
                Assert.Equal(n == 0 ? "House Door" : $"House Door ({n + 1})", element.GetOrDefault<FText>("_name").Text);

                // The door Blueprint: the game's door logic (native class, type, locks, sounds), the house's leaf, fitted.
                Assert.Equal("RegularDoorStatic", CraftablesPlanner.NativeClassOf(pak, doorPath));
                var cdo = Load(result, $"{doorPath}.Default__{PackageMap.Leaf(doorPath)}_C");
                Assert.Equal("EDoorType::BaseDoor", cdo.GetOrDefault<FName>("_doorType").Text);
                Assert.True(cdo.GetOrDefault<bool>("CanOpenOnBothSides"));
                Assert.Equal("/Game/WwiseAudio/Event/DefaultWorkUnit/SFX/Inter_Door_Wood_Open.Inter_Door_Wood_Open", PathOf(cdo.GetOrDefault<FPackageIndex>("_openingSoundCue")));
                var stockDoor = ElementFamilies.DoorClassOf(catalog, family.Levels[n].Element)!;
                Assert.Equal(TunableReader.Read(ModdableAssets.ReadPackage(catalog, stockDoor)).Where(t => t.Export.StartsWith("Default__", StringComparison.Ordinal)).Select(t => t.Path + "=" + t.Value),
                    TunableReader.Read(ModdableAssets.ReadPackage(pak, doorPath)).Where(t => t.Export.StartsWith("Default__", StringComparison.Ordinal)).Select(t => t.Path + "=" + t.Value)); // its class defaults as the game's
                var leaf = Leaf(pak, doorPath);
                Assert.Equal($"{mesh}.{PackageMap.Leaf(mesh)}", PathOf(leaf.GetOrDefault<FPackageIndex>("StaticMesh")));
                var (fit, own, stock, problem) = CraftablesPlanner.FitDoorLeaf(catalog, door, family.Levels[n].Element, null);
                Assert.Null(problem);
                Assert.Equal(DoorHinge.MinX, fit!.Hinge);
                var scale = leaf.GetOrDefault<FVector>("RelativeScale3D");
                var location = leaf.GetOrDefault<FVector>("RelativeLocation");
                Assert.Equal((fit.Scale.X, fit.Scale.Y, fit.Scale.Z), (scale.X, scale.Y, scale.Z));
                Assert.Equal((fit.Location.X, fit.Location.Y, fit.Location.Z), (location.X, location.Y, location.Z));
                Assert.Equal(stock.Max.X, own.Max.X * scale.X, 0.5f); // the far edge where the game's leaf ends
                Assert.Equal(stock.Size.Z, own.Size.Z * scale.Z, 0.5f);
                output.WriteLine($"{role} level {n}: leaf x{scale.X} x{scale.Y} x{scale.Z} at {location.X}, {location.Y}, {location.Z} (house door {own.Size.X:0} x {own.Size.Z:0} cm, game leaf {stock.Max.X:0} x {stock.Size.Z:0} cm)");

                // The recipe chain: each recipe makes its level, each level upgrades with the next recipe; a door's placement
                // (no mesh-against-mesh check, floating check off), as the game's door recipe.
                var recipe = Load(result, $"{recipePath}.{PackageMap.Leaf(recipePath)}");
                Assert.Equal($"{elementPath}.{PackageMap.Leaf(elementPath)}_C", recipe.GetOrDefault<FSoftObjectPath>("Product").AssetPathName.Text);
                Assert.False(recipe.TryGetValue(out byte _, "BoxOverlapFlags"));
                if (n + 1 < family.Levels.Count)
                {
                    var next = Placeables + $"CR_SS_House_Door_Test_Up{n + 1}";
                    Assert.Equal($"{next}.{PackageMap.Leaf(next)}", PathOf(element.GetOrDefault<FPackageIndex>("_upgradeRecipe")));
                }
            }

            Assert.Equal("House Door", Load(result, Placeables + "CR_SS_House_Door_Test.CR_SS_House_Door_Test").GetOrDefault<FText>("Caption").Text);
            Assert.Contains(result.Warnings, w => w.Contains("House Door", StringComparison.Ordinal) && w.Contains("fitted", StringComparison.Ordinal));

            // Placed without a door frame: every level may be placed without snapping, the leaf keeps the mesh's size and pivot.
            var free = await ExportAsync(catalog, temp.Combine("free"), role, door with { FreeDoor = true });
            using var freePak = AssetCatalog.OpenPaks(free.PakPath!);
            for (var n = 0; n < family.Levels.Count; n++)
            {
                var suffix = n == 0 ? string.Empty : $"_L{n}";
                Assert.True(Load(free, $"{NewWalls}BP_SS_House_Door_Test{suffix}.Default__BP_SS_House_Door_Test{suffix}_C").GetOrDefault<bool>("_canBePlacedWithoutSnapping"));
                var freeLeaf = Leaf(freePak, Doors + "BP_SS_House_Door_Test_Door" + suffix);
                Assert.False(freeLeaf.TryGetValue(out FVector _, "RelativeScale3D"));
                Assert.Equal($"{mesh}.{PackageMap.Leaf(mesh)}", PathOf(freeLeaf.GetOrDefault<FPackageIndex>("StaticMesh")));
            }

            // A house door hinged on its +X edge (the stadium's): its hinge goes to the far jamb. A mesh with its pivot in its
            // middle, as every imported model has (the import puts it at the bottom centre; the chair's mesh stands in for one
            // here: no engine on the test PC), fills the opening and turns about its middle. One with its width along Y (the
            // school's door) keeps its own size, with a warning.
            var stadiumMesh = CraftablesPlanner.StaticMeshImports(catalog, StadiumDoor).Single(m => PackageMap.Leaf(m) == "SM_PS_Door_01");
            var stadium = Describe(catalog, stadiumMesh) with { Name = "Stadium Door", Token = "SS_Stadium_Door_Test", Kind = CraftKind.Door, Exported = false };
            var flipped = CraftablesPlanner.FitDoorLeaf(catalog, stadium, CraftablesPlanner.DoorElement, null);
            Assert.Equal(DoorHinge.MaxX, flipped.Fit!.Hinge);
            Assert.Equal(flipped.Stock.Max.X, flipped.Fit.Location.X, 0.1f);
            var chairMesh = CraftablesPlanner.MeshOf(catalog, Chair)!;
            var pivot = Describe(catalog, chairMesh) with { Name = "Pivot Door", Token = "SS_Pivot_Door_Test", Kind = CraftKind.Door, Element = null, Use = null, Exported = false }; // the chair's mesh, not its element
            var middle = CraftablesPlanner.FitDoorLeaf(catalog, pivot, CraftablesPlanner.DoorElement, null);
            Assert.Equal(DoorHinge.Middle, middle.Fit!.Hinge);
            var schoolMesh = CraftablesPlanner.StaticMeshImports(catalog, SchoolDoor).Single(m => PackageMap.Leaf(m) == "SM_DoorNarrow_01");
            var odd = Describe(catalog, schoolMesh) with { Name = "Odd Door", Token = "SS_Odd_Door_Test", Kind = CraftKind.Door, Exported = false };
            Assert.Equal(DoorHinge.AlongY, CraftablesPlanner.FitDoorLeaf(catalog, odd, CraftablesPlanner.DoorElement, null).Fit!.Hinge);
            output.WriteLine($"{role}: stadium door hinge {flipped.Fit.Hinge} at {flipped.Fit.Location.X}; chair mesh as a leaf ({middle.Mesh.Min.X:0.#} .. {middle.Mesh.Max.X:0.#} cm): {middle.Fit.Hinge} x{middle.Fit.Scale.X} at {middle.Fit.Location.X}");
            var others = await ExportAsync(catalog, temp.Combine("others"), role, stadium, pivot, odd);
            using var othersPak = AssetCatalog.OpenPaks(others.PakPath!);
            var stadiumLeaf = Leaf(othersPak, Doors + "BP_SS_Stadium_Door_Test_Door");
            Assert.Equal(flipped.Fit.Location.X, stadiumLeaf.GetOrDefault<FVector>("RelativeLocation").X, 0.1f);
            for (var n = 0; n < family.Levels.Count; n++)
            {
                var suffix = n == 0 ? string.Empty : $"_L{n}";
                var leaf = Leaf(othersPak, Doors + "BP_SS_Pivot_Door_Test_Door" + suffix);
                var (fit, own, stock, _) = CraftablesPlanner.FitDoorLeaf(catalog, pivot, family.Levels[n].Element, null);
                var (scale, at) = (leaf.GetOrDefault<FVector>("RelativeScale3D"), leaf.GetOrDefault<FVector>("RelativeLocation"));
                Assert.Equal((fit!.Scale.X, fit.Scale.Z), (scale.X, scale.Z));
                Assert.Equal(0f, at.X + (scale.X * own.Min.X), 0.5f); // its edges on the game's opening, its pivot between them
                Assert.Equal(stock.Max.X, at.X + (scale.X * own.Max.X), 0.5f);
                Assert.Equal(stock.Min.Z, at.Z + (scale.Z * own.Min.Z), 0.5f);
                Assert.False(Leaf(othersPak, Doors + "BP_SS_Odd_Door_Test_Door" + suffix).TryGetValue(out FVector _, "RelativeScale3D"));
            }

            Assert.Contains(others.Warnings, w => w.Contains("Pivot Door", StringComparison.Ordinal) && w.Contains("pivot door", StringComparison.Ordinal));
            Assert.Contains(others.Warnings, w => w.Contains("Odd Door", StringComparison.Ordinal) && w.Contains("not fitted", StringComparison.Ordinal) && !w.Contains("3D tool", StringComparison.Ordinal));
        });
    }

    /// <summary>
    /// The old base cabin's door (in-app report, 3.5.0: "will not snap into place saying it's overlapping"): the game ships no
    /// recipe for <c>BP_Base_CabinDoor</c>, and 3.5.0 built it with a copy of the Large Log Shed's, which checks mesh against mesh
    /// (BoxOverlapFlags 2): snapped into the cabin's door socket, the door's mesh meets the cabin's. Every one of the game's door
    /// recipes leaves that check at the class default; the cabin's door is now built with a copy of the game's door recipe,
    /// in both roles. The cabin itself keeps the shed's.
    /// </summary>
    [PaksFact]
    public async Task TheCabinsDoorIsBuiltWithTheGamesDoorRecipe()
    {
        await BothRolesAsync(async (catalog, role) =>
        {
            var family = ElementFamilies.Of(catalog, CabinDoor)!;
            Assert.True(family.BorrowsRecipe);
            Assert.True(family.BorrowsDoorRecipe);
            Assert.Equal(PackageMap.Normalize(CraftablesPlanner.DoorRecipe), family.Recipe);
            Assert.Equal(PackageMap.Normalize(CraftablesPlanner.LargeBuildingRecipe), ElementFamilies.Of(catalog, Elements + "BP_Base_Cabin")!.Recipe);
            var shed = TunableReader.Read(ModdableAssets.ReadPackage(catalog, PackageMap.Normalize(CraftablesPlanner.LargeBuildingRecipe))).Where(t => t.Export == "CR_Large_Log_Shed").ToDictionary(t => t.Path, t => t.Value);
            var gameDoor = TunableReader.Read(ModdableAssets.ReadPackage(catalog, PackageMap.Normalize(CraftablesPlanner.DoorRecipe))).Where(t => t.Export == "CR_Door_Single").ToDictionary(t => t.Path, t => t.Value);
            Assert.Equal("2", shed["BoxOverlapFlags"]); // what 3.5.0 gave the cabin's door
            Assert.False(gameDoor.ContainsKey("BoxOverlapFlags"));
            Assert.Equal("true", gameDoor["IgnoreFloatingCheckWhilePlacing"]);

            // The cabin's door socket and the door's snap marker are the same type (32): it snaps into the cabin's opening.
            Assert.Contains(Stored(catalog, Elements + "BP_Base_Cabin").Where(t => t.Key.EndsWith(".InSocketTypes", StringComparison.Ordinal)), t => t.Value.Value == "32");
            Assert.Equal("32", Stored(catalog, CabinDoor)["_elementSnapMarkers[0].OutSocketTypes"].Value);

            var craftable = Describe(catalog, CabinDoor) with { Name = "Cabin Door", Token = "SS_Cabin_Door_Test", Exported = false };
            Assert.Equal(CraftKind.Element, craftable.Kind);
            Assert.False(CraftablesPlanner.UsesLargeBuildingRecipe(catalog, craftable));
            using var temp = new ScumStudio.Tests.Level.LevelTempDirectory();
            var result = await ExportAsync(catalog, temp.Combine("out"), role, craftable);
            var recipe = Load(result, Placeables + "CR_SS_Cabin_Door_Test.CR_SS_Cabin_Door_Test");
            Assert.Equal(Elements + "BP_SS_Cabin_Door_Test.BP_SS_Cabin_Door_Test_C", recipe.GetOrDefault<FSoftObjectPath>("Product").AssetPathName.Text);
            Assert.False(recipe.TryGetValue(out byte _, "BoxOverlapFlags")); // the class default, as every door recipe of the game
            Assert.True(recipe.GetOrDefault<bool>("IgnoreFloatingCheckWhilePlacing"));
            Assert.False(recipe.TryGetValue(out float _, "GroundOffsetWhilePlacing")); // the shed's 50 is gone
            Assert.False(recipe.TryGetValue(out FVector _, "CollisionMeshScale")); // no drawn-in check: a door is small
            Assert.Equal("Cabin Door", recipe.GetOrDefault<FText>("Caption").Text);
            var element = Load(result, Elements + "BP_SS_Cabin_Door_Test.Default__BP_SS_Cabin_Door_Test_C");
            Assert.Equal(Doors + "BP_CabinDoor.BP_CabinDoor_C", PathOf(element.GetOrDefault<FPackageIndex>("_doorClass"))); // the game's cabin door opens it
            Assert.Equal(2000f, element.GetOrDefault<float>("_healthPoints"));
            Assert.DoesNotContain(result.Warnings, w => w.Contains("drawn in", StringComparison.Ordinal));
        });
    }

    private static IEnumerable<string> PackageFiles(AssetCatalog catalog) =>
        catalog.PackageFiles.Select(f => AssetPaths.ToPackagePath(f, catalog.ProjectName)).Distinct(StringComparer.OrdinalIgnoreCase);

    private static Craftable Describe(AssetCatalog catalog, string path) => ScumStudio.App.ViewModels.CraftablesPageViewModel.Describe(catalog, path)!;

    private static Dictionary<string, Tunable> Stored(AssetCatalog catalog, string element)
    {
        var cdo = $"Default__{PackageMap.Leaf(element)}_C";
        return TunableReader.Read(ModdableAssets.ReadPackage(catalog, element)).Where(t => t.Export == cdo).ToDictionary(t => t.Path, StringComparer.Ordinal);
    }

    private static async Task<ExportResult> ExportAsync(AssetCatalog catalog, string dir, ProjectSourceRole role, params Craftable[] craftables)
    {
        var result = await CraftablesExporter.ExportAsync(new CraftablesFile { Items = craftables }, "MyMapMod", catalog, new ExportOptions { OutputDirectory = dir, WritePak = true }, role);
        Assert.NotNull(result);
        Assert.True(File.Exists(result!.PakPath), result.PakPath);
        return result;
    }

    /// <summary>An object of the exported pak, read with the game's reader (CUE4Parse) from the pak itself.</summary>
    private static UObject Load(ExportResult result, string objectPath)
    {
        using var pak = AssetCatalog.OpenPaks(result.PakPath!);
        return pak.LoadObject<UObject>(objectPath);
    }

    /// <summary>The leaf component (<c>Door Mesh</c>) of a door Blueprint in <paramref name="pak"/>.</summary>
    private static UObject Leaf(AssetCatalog pak, string door) =>
        pak.LoadPackage(door).GetExports().Single(e => e.Name == CraftablesPlanner.DoorLeafComponent);

    private static string? PathOf(FPackageIndex index) => index.ResolvedObject?.GetPathName();
}
