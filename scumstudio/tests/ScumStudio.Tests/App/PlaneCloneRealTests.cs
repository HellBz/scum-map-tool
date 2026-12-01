using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using ScumStudio.App.Localization;
using ScumStudio.App.Services;
using ScumStudio.App.ViewModels;
using ScumStudio.Assets.Catalog;
using ScumStudio.Assets.Meshes;
using ScumStudio.Core.Abstractions;
using ScumStudio.Formats.AssetRegistry;
using ScumStudio.Formats.Packages;
using ScumStudio.Formats.Properties;
using ScumStudio.Level.Editing;
using ScumStudio.Level.Export;
using ScumStudio.Level.Projects;
using ScumStudio.Modding.Catalog;
using ScumStudio.Modding.Cloning;
using ScumStudio.Modding.Tuning;
using ScumStudio.Pak;
using ScumStudio.Tests.Modding;
using Xunit.Abstractions;

namespace ScumStudio.Tests.App;

/// <summary>
/// Discord #bug-reports (r41): "The aircraft clone did not include these": the Kinglet Duster's
/// <c>Attachments/BPC_Kinglet_Weapon_Mount_Left</c>, <c>_Right</c> and <c>MountSlots</c>. The Duster cloned on the Vehicles page
/// now gets its own weapon mounts and seats (<c>BPC_SkyDuster_Weapon_Mount_Left</c>, <c>BP_SkyDuster_MountSlot_Seat_Driver</c> …),
/// listed among its parts; exported for the game and for a dedicated server, each pak read back: the clone's chassis and its
/// spawn preset point at the clone's mounts and seats where the Duster's point at its own, every package the clone's
/// packages refer to is in the game or in the pak, the pak's registry lists the clone (its spawn command) and its mounts,
/// and Check my install finds nothing to fix with both paks installed. What only the game can show: firing from the mounts.
/// Real game files (<c>SCUM_PAKS</c>; <c>SCUM_SERVER_PAKS</c> for the server's cook).
/// </summary>
[Collection(LanguageCollection.Name)] // the parts' labels in English
public sealed class PlaneCloneRealTests(ITestOutputHelper output)
{
    private const string Duster = "/Game/ConZ_Files/Vehicles/Airplane/Duster/";
    private const string Preset = "/Game/ConZ_Files/Vehicles/SpawningPresets/ManualSpawn/SkyDusterManualSpawnPreset";
    private const string Model = "/Game/ConZ_Files/Models/Vehicles2/Plane_01/SK_Kinglet";
    private const string Name = "PlaneClone";

    /// <summary>The Duster's packages the report names, and their copies.</summary>
    private static readonly (string Stock, string Copy)[] Reported =
    [
        (Duster + "Attachments/BPC_Kinglet_Weapon_Mount_Left", Duster + "Attachments/BPC_SkyDuster_Weapon_Mount_Left"),
        (Duster + "Attachments/BPC_Kinglet_Weapon_Mount_Right", Duster + "Attachments/BPC_SkyDuster_Weapon_Mount_Right"),
        (Duster + "MountSlots/BP_Kinglet_MountSlot_Seat_Driver", Duster + "MountSlots/BP_SkyDuster_MountSlot_Seat_Driver"),
        (Duster + "MountSlots/BP_Kinglet_MountSlot_Seat_Passenger", Duster + "MountSlots/BP_SkyDuster_MountSlot_Seat_Passenger"),
    ];

    [PaksFact]
    public async Task AClonedDusterHasItsOwnWeaponMountsAndSeatsInBothCooks()
    {
        var key = AesKeyText.FromEnvironmentOrStore()!;
        using var ctx = AppTestContext.Create();
        ctx.Services.Keys.Set(key);
        ctx.Services.UpdateSettings(s => s with { GamePaksFolder = RealPaks.Folder });
        await ctx.Services.Workspace.ConnectAsync(ProgressSink.Null);
        var project = await ctx.Services.Projects.CreateAsync(ctx.Combine("projects"), Name);
        using var page = new VehiclesPageViewModel(ctx.Services);
        await page.LoadCompletion;
        var game = ctx.Services.Workspace.Catalog!;

        Assert.True(await page.SelectAsync("BPC_Kinglet_Duster"));
        page.CloneName = "-"; // not a name: the box says what a clone copies
        Assert.Equal("Copies BPC_Kinglet_Duster under a new name with what it uses from its folder (entity setup, item container, anim/physics assets, curves, "
            + "attachments, seats) and spawn presets. Models and textures of other folders stay shared, except the painted ones.", page.ClonePreview);
        page.CloneName = "SkyDuster";
        await page.CreateCloneAsync();
        Assert.DoesNotContain(ctx.Services.Notifications.Toasts, t => t.IsError);
        Assert.Equal(("BPC_SkyDuster", "#SpawnVehicle BPC_SkyDuster"), (page.SelectedItem!.Name, page.SpawnCommandText));
        var clone = Assert.Single(project.State.AssetClones);
        var copies = clone.Packages.ToDictionary(p => p.Old, p => p.New, StringComparer.OrdinalIgnoreCase);
        output.WriteLine(string.Join('\n', clone.Packages.Where(p => p.Old.StartsWith(Duster, StringComparison.Ordinal)).Select(p => $"{p.Old} -> {p.New}")));
        Assert.All(Reported, r => Assert.Equal(r.Copy, copies.GetValueOrDefault(r.Stock)));

        // The page lists the mounts among the clone's parts, and the 3D view picks a mount as the clone's own part; it hangs on
        // the bone s_Weapon_Left of SK_Kinglet_Skeleton (no socket), so the studio does not move it, and says so.
        Assert.Contains(page.Parts, p => p.PackagePath == Reported[0].Copy && p.Label == "Part: Weapon Mount Left");
        Assert.Contains(page.Parts, p => p.PackagePath == Reported[1].Copy && p.Label == "Part: Weapon Mount Right");
        Assert.Equal((Loc.T("Studio.Parts.BoneNote"), false), await PickMountAsync(page));
        Assert.Equal("Weapon Mount Left", page.StudioPartName);

        var exports = ctx.Combine("out");
        var options = new ExportOptions { OutputDirectory = exports, ProjectDirectory = project.DirectoryPath, LeaveOutEconomy = true };
        var exporter = new ProjectExporter();
        var client = await exporter.ExportAsync(project, game, options, ProjectSourceRole.Client);
        Assert.True(client.Validation is { Passed: true }, string.Join('\n', client.Validation?.Problems ?? ["not checked"]));
        Assert.DoesNotContain(client.Warnings, w => w.Contains("SkyDuster", StringComparison.Ordinal));
        ReadBack(client, game, clone.Packages.Select(p => (p.Old, p.New)).ToList(), "client");

        var installed = new List<(string Pak, string Sig, bool Server)> { (client.PakPath!, client.SigPath!, false) };
        string? serverMods = null;
        if (Environment.GetEnvironmentVariable("SCUM_SERVER_PAKS") is { Length: > 0 } serverPaks && Directory.Exists(serverPaks))
        {
            using var server = AssetCatalog.OpenPaks(serverPaks, new AssetCatalogOptions { AesKey = key, PakFileFilter = OwnPaks.Filter(OwnPaks.ProjectNames(Name)) });
            var serverResult = await exporter.ExportAsync(project, server,
                options with { ClientCatalog = game, ServerEventStubs = () => ServerEventStubs.FromServerPaks(serverPaks, key) }, ProjectSourceRole.Server);
            Assert.True(serverResult.Validation is { Passed: true }, string.Join('\n', serverResult.Validation?.Problems ?? ["not checked"]));
            ReadBack(serverResult, server, clone.Packages.Select(p => (p.Old, p.New)).ToList(), "server");
            installed.Add((serverResult.PakPath!, serverResult.SigPath!, true));
            serverMods = Directory.CreateDirectory(ctx.Combine("SCUMServer", "SCUM", "Content", "Paks", "~mods")).Parent!.FullName;
        }
        else
        {
            output.WriteLine("SCUM_SERVER_PAKS not set: the server cook is not built.");
        }

        // Check my install with the client pak in the game's ~mods and the server pak in the server's: nothing to fix.
        var gameMods = Directory.CreateDirectory(ctx.Combine("SCUM", "Content", "Paks", "~mods")).Parent!.FullName;
        foreach (var (pak, sig, onServer) in installed)
        {
            foreach (var file in new[] { pak, sig })
            {
                File.Copy(file, Path.Combine(onServer ? serverMods! : gameMods, "~mods", Path.GetFileName(file)));
            }
        }

        var input = new InstallCheckInput { ModNames = OwnPaks.ProjectNames(Name), GamePaks = gameMods, ServerPaks = serverMods, ExportFolder = exports, HasRegistry = p => InstallCheck.HasRegistry(p, key) };
        var findings = InstallCheck.Check(input);
        findings.ToList().ForEach(f => output.WriteLine($"{f.Side} {f.Severity}: {InstallCheckService.Describe(f, input)}"));
        Assert.DoesNotContain(findings, f => f.Severity is InstallSeverity.Problem or InstallSeverity.Warning);
        Assert.Contains(findings, f => f.Side == InstallSide.Game && f.Issue == InstallIssue.Installed);
        Assert.True(serverMods is null || findings.Any(f => f.Side == InstallSide.Server && f.Issue == InstallIssue.Installed));
    }

    /// <summary>
    /// A Duster cloned by 3.6.0 keeps its recorded packages: its weapon mounts and seats stay the game's (nothing in them
    /// points back at the Duster, so it still builds). Its parts do not list the mounts, and its mount picked in the 3D view
    /// says it is the game's and how to get one's own (3.6.0 said "Clone the vehicle first" on a clone).
    /// </summary>
    [PaksFact]
    public async Task AnOlderDusterCloneSaysItsWeaponMountsAreTheGames()
    {
        using var ctx = AppTestContext.Create();
        ctx.Services.Keys.Set(AesKeyText.FromEnvironmentOrStore()!);
        ctx.Services.UpdateSettings(s => s with { GamePaksFolder = RealPaks.Folder });
        await ctx.Services.Workspace.ConnectAsync(ProgressSink.Null);
        await ctx.Services.Projects.CreateAsync(ctx.Combine("projects"), Name);
        var game = ctx.Services.Workspace.Catalog!;
        var plan = CloneFamilyPlanner.PlanVehicle(game, Duster + "BPC_Kinglet_Duster", "OldDuster");
        var as360 = plan.Packages.Where(p => !p.Key.StartsWith(Duster, StringComparison.Ordinal) || p.Key.Contains("Kinglet_Duster", StringComparison.Ordinal)
            || p.Key.Contains("KingletDuster", StringComparison.Ordinal)).Select(p => new PackagePair(p.Key, p.Value)).ToList();
        Assert.Equal(plan.Packages.Count - 8, as360.Count); // the mounts, the seats, the tyres and the fuel curves
        ctx.Services.Projects.Apply(new CloneAssetOp("vehicle", plan.Template, plan.NewPrimary, as360));
        Assert.Null(ScumStudio.Modding.AssetModBuilder.WhyNotBuilt(game, plan with { Packages = [.. as360.Select(p => new KeyValuePair<string, string>(p.Old, p.New))] }));

        using var page = new VehiclesPageViewModel(ctx.Services);
        await page.LoadCompletion;
        Assert.True(await page.SelectAsync("BPC_OldDuster"));
        Assert.DoesNotContain(page.Parts, p => p.PackagePath.Contains("Weapon_Mount", StringComparison.Ordinal));
        Assert.Equal((Loc.T("Studio.Parts.SharedPart"), false), await PickMountAsync(page));
    }

    /// <summary>Picks the left weapon mount in the 3D view of the selected clone: the panel's note and whether it can be changed.</summary>
    private static async Task<(string Note, bool CanEdit)> PickMountAsync(VehiclesPageViewModel page)
    {
        await page.PreviewCompletion;
        await page.StudioPartsCompletion;
        page.StudioTab = StudioTab.Parts;
        var mount = page.Preview!.Parts.ToList().FindIndex(p => p.Attachment == Reported[0].Stock);
        Assert.True(mount >= 0, "the Duster's 3D view has its left weapon mount");
        page.OnStudioPick(mount);
        return (page.StudioPartNote, page.CanEditPart);
    }

    /// <summary>The exported pak of <paramref name="result"/>, read back with the cook's own game files.</summary>
    private void ReadBack(ExportResult result, AssetCatalog game, IReadOnlyList<(string Old, string New)> plan, string cook)
    {
        var (packages, registry) = ModuleExport.ReadPak(result.PakPath!, game.ProjectName);
        using var pak = AssetCatalog.OpenPaks(result.PakPath!);
        var copies = plan.Select(p => p.New).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.All(copies, c => Assert.Contains(c, packages));

        // Every package the clone's packages refer to is in the game or in the mod; none is the Duster's own.
        foreach (var copy in copies)
        {
            foreach (var reference in VehicleCloneFamilyRealTests.References(ModdableAssets.ReadPackage(pak, copy)).Where(r => !copies.Contains(r)))
            {
                Assert.False(reference.StartsWith(Duster, StringComparison.OrdinalIgnoreCase), $"{cook}: {copy} points at the Duster's {reference}");
                Assert.True(game.PackageExists(reference), $"{cook}: {copy} refers to {reference}, in neither the game nor the mod");
            }
        }

        // The chassis: the weapon slots take the clone's mounts, the seats are the clone's (the Duster's take its own).
        var chassis = ModdableAssets.ReadPackage(pak, Duster + "Attachments/BPC_SkyDuster_Chassis");
        var slots = SlotClasses(chassis);
        Assert.Equal(SlotClasses(ModdableAssets.ReadPackage(game, Duster + "Attachments/BPC_Kinglet_Duster_Chassis")).Select(Copied(plan)), slots);
        Assert.Contains(Class(Reported[0].Copy), slots);
        Assert.Contains(Class(Reported[1].Copy), slots);
        var seats = SeatClasses(chassis);
        Assert.Equal([Class(Reported[2].Copy), Class(Reported[3].Copy)], seats);

        // The mounts hang on bones (ParentSocket s_Weapon_Left/Right) of the model the clone spawns with: its copy of SK_Kinglet.
        var model = plan.Single(p => string.Equals(p.Old, Model, StringComparison.OrdinalIgnoreCase)).New;
        Assert.Contains(model, VehicleCloneFamilyRealTests.References(ModdableAssets.ReadPackage(pak, Duster + "BPC_SkyDuster")));
        Assert.True(pak.TryLoadObject<USkeletalMesh>($"{model}.{PackageMap.Leaf(model)}", out var mesh), $"{cook}: {model} does not load");
        var bones = MeshExtractor.ReferenceBones(mesh).Select(b => b.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var mount in new[] { Reported[0].Copy, Reported[1].Copy })
        {
            var bone = Assert.IsType<NameValue>(Defaults(ModdableAssets.ReadPackage(pak, mount)).Find("ParentSocket")!.Value).Value;
            Assert.True(bones.Contains(bone), $"{cook}: {mount} hangs on {bone}, not a bone of {model}");
        }

        // The spawn preset (#SpawnVehicle) fits the clone's mounts.
        var spawned = VehicleParts.Spawned(ModdableAssets.ReadPackage(pak, Preset));
        Assert.Contains(Class(Reported[0].Copy), spawned);
        Assert.Contains(Class(Reported[1].Copy), spawned);
        Assert.DoesNotContain(spawned, s => s.StartsWith(Duster, StringComparison.OrdinalIgnoreCase) && !copies.Contains(VehicleParts.PackageOf(s)));

        // The registry the game reads from the pak: the vehicle (what #SpawnVehicle BPC_SkyDuster finds), its preset and its mounts.
        Assert.NotNull(registry);
        foreach (var (type, objectPath) in new[]
                 {
                     ("Vehicle", Duster + "BPC_SkyDuster.BPC_SkyDuster_C"), ("VehiclePreset", Preset + ".SkyDusterManualSpawnPreset"),
                     ("VehicleAttachment", Class(Reported[0].Copy)), ("VehicleAttachment", Class(Reported[1].Copy)),
                 })
        {
            var record = Assert.Single(registry!.Assets, a => string.Equals(a.ObjectPath, objectPath, StringComparison.OrdinalIgnoreCase));
            Assert.Equal(type, registry.GetTags(record).Single(t => t.Key == "PrimaryAssetType").Value.Text);
        }

        output.WriteLine($"{cook}: {Path.GetFileName(result.PakPath)} {packages.Count} packages; chassis slots {string.Join(", ", slots.Select(VehicleParts.Label))}; seats {string.Join(", ", seats.Select(VehicleParts.Label))}");
    }

    private static Func<string, string> Copied(IReadOnlyList<(string Old, string New)> plan) => classPath =>
        plan.FirstOrDefault(p => string.Equals(p.Old, VehicleParts.PackageOf(classPath), StringComparison.OrdinalIgnoreCase)) is { New: { } copy } ? Class(copy) : classPath;

    private static string Class(string package) => $"{package}.{package[(package.LastIndexOf('/') + 1)..]}_C";

    /// <summary>The <c>PossibleAttachmentClasses</c> of every slot of a chassis' class defaults, in order.</summary>
    private static List<string> SlotClasses(CookedPackage chassis) =>
        ((ArrayValue)Defaults(chassis).Find("_slots")!.Value).Items.OfType<StructValue>()
            .SelectMany(s => s.Properties.First(p => p.Name == "PossibleAttachmentClasses").Value is ArrayValue classes ? classes.Items.OfType<SoftObjectValue>().Select(c => c.AssetPath) : [])
            .ToList();

    /// <summary>The seat classes of a chassis (<c>_mountSlotClasses</c>, imports) as object paths.</summary>
    private static List<string> SeatClasses(CookedPackage chassis) =>
        ((ArrayValue)Defaults(chassis).Find("_mountSlotClasses")!.Value).Items.OfType<ObjectValue>().Select(o =>
        {
            var import = chassis.Imports[-o.Index - 1];
            return $"{chassis.ResolveName(chassis.Imports[-import.OuterIndex - 1].ObjectName)}.{chassis.ResolveName(import.ObjectName)}";
        }).ToList();

    private static PropertyBlock Defaults(CookedPackage package) =>
        package.ReadProperties(Enumerable.Range(0, package.Exports.Count).First(i => package.ResolveName(package.Exports[i].ObjectName).StartsWith("Default__", StringComparison.Ordinal)));
}
