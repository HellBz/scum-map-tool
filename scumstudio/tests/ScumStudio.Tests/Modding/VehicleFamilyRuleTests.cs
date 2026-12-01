using ScumStudio.Assets.Catalog;
using ScumStudio.Modding.Cloning;
using ScumStudio.Tests.Formats;
using ScumStudio.Tests.Pak;

namespace ScumStudio.Tests.Modding;

/// <summary>
/// r41 (Discord: "The aircraft clone did not include these": the Duster's weapon mounts and mount slots): a vehicle clone
/// copies every package of the vehicle's folder that its family uses, also when the name does not carry the vehicle's
/// token, and what it uses from another vehicle folder when that is named after it (a bicycle's curves); the rest of
/// other folders stays shared. Synthetic packages shaped like the game's (soft paths and package names in the name table).
/// </summary>
public sealed class VehicleFamilyRuleTests
{
    private const string Duster = "/Game/ConZ_Files/Vehicles/Airplane/Duster/";
    private const string Ris = "/Game/ConZ_Files/Vehicles/ATV/RIS/";
    private const string Shared = "/Game/ConZ_Files/Models/Shared/SM_Shared";
    private const string Bicycle = "/Game/ConZ_Files/Vehicles/Bike/Bicycle/";
    private const string WolfsWagenCurve = "/Game/ConZ_Files/Vehicles/Car/WolfsWagen/Curves/WolfsWagen_CoolantRatioToTemperatureRise";

    [Fact]
    public void APlaneCloneCopiesItsWeaponMountsSeatsAndTiresUnderItsOwnName()
    {
        using var temp = new TempDirectory();
        using var catalog = Catalog(temp, new Dictionary<string, string[]>
        {
            [Duster + "BPC_Kinglet_Duster"] = [Duster + "Attachments/BPC_Kinglet_Duster_Chassis.BPC_Kinglet_Duster_Chassis_C", Duster + "Kinglet_Tires", Shared],
            [Duster + "Attachments/BPC_Kinglet_Duster_Chassis"] =
            [
                Duster + "Attachments/BPC_Kinglet_Weapon_Mount_Left.BPC_Kinglet_Weapon_Mount_Left_C", Duster + "MountSlots/BP_Kinglet_MountSlot_Seat_Driver",
            ],
            [Duster + "Attachments/BPC_Kinglet_Weapon_Mount_Left"] = [Shared + ".SM_Shared"],
            [Duster + "MountSlots/BP_Kinglet_MountSlot_Seat_Driver"] = [],
            [Duster + "Kinglet_Tires"] = [],
            [Duster + "MountSlots/BP_Kinglet_MountSlot_Unused"] = [], // in the folder, used by nothing
            [Shared] = [],
        });

        var copies = CloneFamilyPlanner.PlanVehicle(catalog, Duster + "BPC_Kinglet_Duster", "Sky", new VehicleCloneOptions { IncludePaint = false })
            .Packages.ToDictionary(p => p.Key, p => p.Value);
        Assert.Equal(Duster + "BPC_Sky", copies[Duster + "BPC_Kinglet_Duster"]);
        Assert.Equal(Duster + "Attachments/BPC_Sky_Chassis", copies[Duster + "Attachments/BPC_Kinglet_Duster_Chassis"]);
        Assert.Equal(Duster + "Attachments/BPC_Sky_Weapon_Mount_Left", copies[Duster + "Attachments/BPC_Kinglet_Weapon_Mount_Left"]);
        Assert.Equal(Duster + "MountSlots/BP_Sky_MountSlot_Seat_Driver", copies[Duster + "MountSlots/BP_Kinglet_MountSlot_Seat_Driver"]);
        Assert.Equal(Duster + "Sky_Tires", copies[Duster + "Kinglet_Tires"]);
        Assert.Equal(5, copies.Count); // not the unused seat, not the shared model of another folder

        // Without its attachments the clone keeps the game's chassis, and so the chassis' mounts and seats.
        var lean = CloneFamilyPlanner.PlanVehicle(catalog, Duster + "BPC_Kinglet_Duster", "Sky", new VehicleCloneOptions { IncludePaint = false, IncludeAttachments = false });
        Assert.Equal([Duster + "BPC_Kinglet_Duster", Duster + "Kinglet_Tires"], lean.Packages.Select(p => p.Key).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void AMemberWithoutTheTokenOrItsFirstWordGetsTheNewNameInFront()
    {
        using var temp = new TempDirectory();
        using var catalog = Catalog(temp, new Dictionary<string, string[]>
        {
            [Ris + "BPC_RIS"] = [Ris + "Curves/EngineTorqueCurve.EngineTorqueCurve", WolfsWagenCurve],
            [Ris + "Curves/EngineTorqueCurve"] = [],
            [WolfsWagenCurve] = [],
        });

        var plan = CloneFamilyPlanner.PlanVehicle(catalog, Ris + "BPC_RIS", "Quad", new VehicleCloneOptions { IncludePaint = false });
        Assert.Equal(Ris + "Curves/Quad_EngineTorqueCurve", plan.Packages.Single(p => p.Key.EndsWith("EngineTorqueCurve", StringComparison.Ordinal)).Value);
        Assert.Equal(2, plan.Packages.Count); // not the WolfsWagen's curve: "TemperatureRise" is not named after the RIS
    }

    [Fact]
    public void ABicycleTakesTheCurvesNamedAfterItFromTheBicycleFolderButSharesTheGearbox()
    {
        using var temp = new TempDirectory();
        using var catalog = Catalog(temp, new Dictionary<string, string[]>
        {
            [Bicycle + "CityBike/BPC_CityBike"] = [Bicycle + "Curves/CityBikeTorqueCurve.CityBikeTorqueCurve", Bicycle + "CityBike/Attachments/BPC_CityBike_Chassis.BPC_CityBike_Chassis_C"],
            [Bicycle + "CityBike/Attachments/BPC_CityBike_Chassis"] = [Bicycle + "Attachments/BPC_Bicycle_Gearbox.BPC_Bicycle_Gearbox_C", Bicycle + "Curves/CityBike_RunningGainVsSpeedKmh"],
            [Bicycle + "Curves/CityBikeTorqueCurve"] = [],
            [Bicycle + "Curves/CityBike_RunningGainVsSpeedKmh"] = [],
            [Bicycle + "Curves/MountainBikeTorqueCurve"] = [],
            [Bicycle + "Attachments/BPC_Bicycle_Gearbox"] = [],
        });

        var copies = CloneFamilyPlanner.PlanVehicle(catalog, Bicycle + "CityBike/BPC_CityBike", "Blue", new VehicleCloneOptions { IncludePaint = false })
            .Packages.ToDictionary(p => p.Key, p => p.Value);
        Assert.Equal(Bicycle + "Curves/BlueTorqueCurve", copies[Bicycle + "Curves/CityBikeTorqueCurve"]);
        Assert.Equal(Bicycle + "Curves/Blue_RunningGainVsSpeedKmh", copies[Bicycle + "Curves/CityBike_RunningGainVsSpeedKmh"]);
        Assert.Equal(4, copies.Count); // the bike, its chassis, its two curves: the gearbox both bicycles use stays the game's
    }

    /// <summary>Loose packages whose name tables hold the given references (as the game's soft paths and package names).</summary>
    private static AssetCatalog Catalog(TempDirectory temp, IReadOnlyDictionary<string, string[]> packages)
    {
        foreach (var (package, references) in packages)
        {
            var synthetic = new SyntheticPackage();
            synthetic.Names.AddRange(references);
            var bytes = synthetic.BuildPackage();
            var file = "SCUM/Content/" + package["/Game/".Length..];
            temp.Write(file + ".uasset", bytes.UAsset);
            temp.Write(file + ".uexp", bytes.UExp);
        }

        return AssetCatalog.OpenLoose(temp.Path);
    }
}
