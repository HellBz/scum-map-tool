using System.Numerics;
using Avalonia.Controls;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.UObject;
using ScumStudio.App.Localization;
using ScumStudio.App.Services;
using ScumStudio.App.ViewModels;
using ScumStudio.Assets.Catalog;
using ScumStudio.Core.Abstractions;
using ScumStudio.Core.Geometry;
using ScumStudio.Core.Mathematics;
using ScumStudio.Formats.Packages;
using ScumStudio.Level.Export;
using ScumStudio.Level.Import;
using ScumStudio.Level.Projects;
using ScumStudio.Modding.Cloning;
using ScumStudio.Modding.Tuning;
using ScumStudio.Pak;
using Xunit.Abstractions;
using static ScumStudio.Tests.App.WheelModelsRealTests;

namespace ScumStudio.Tests.App;

/// <summary>
/// Discord #general 2026-10-31 (a user): "How you adding new vehicles? I try make my own, but clone require in-game assets (i
/// doesn't see option to upload new one)". Your models on the Vehicles page with the real game files (<c>SCUM_PAKS</c>, key
/// from this PC's store; <c>SCUM_SERVER_PAKS</c> for the server's pak): a Rager clone, a model of the project's imports put on
/// its front-left headlight and front-left seat with Use; a door (a skeletal mesh) refuses it. This PC has no Unreal Engine
/// 4.27, so the import is a stand-in made without it: the game's cooked armory table renamed to an import's path, as
/// <see cref="MapModelsRealTests"/> does. The 3D view draws it at once where the headlight is; the app's exports (the whole
/// project's pak and the Vehicles page's pak, client and server) pass the package check, carry the model's files at its own
/// folder and the parts name it, with a <c>MeshSetup.Offset</c> that puts its LOD 0 vertices on the game part's; the
/// server's pak gets the same offsets. Whether the game draws a mesh cooked by UE 4.27 there only the game can show.
/// </summary>
public sealed class VehicleOwnModelRealTests(ITestOutputHelper output)
{
    private const string Table = "/Game/ConZ_Files/Models/Objects/Indoor/Armory/Table/SM_Table_01";
    private const string RagerAttachments = "/Game/ConZ_Files/Vehicles/Car/Rager/Attachments/";
    private const string RagerMeshes = "/Game/ConZ_Files/Models/Vehicles2/Pickup/Meshes/";

    /// <summary>The parts given the model, with the game's model each one shows.</summary>
    private static readonly (string Part, string GameMesh)[] Parts =
    [
        ("Headlight_FrontLeft", RagerMeshes + "SM_Rager_Lights_FrontLeft.SM_Rager_Lights_FrontLeft"),
        ("Seat_FrontLeft", RagerMeshes + "SM_Rager_Seat_Left.SM_Rager_Seat_Left"),
    ];

    [AvaloniaPaksFact]
    public async Task YourModelOnARagerCloneShowsFittedAndShipsInTheVehiclesPakForClientAndServer()
    {
        var server = Environment.GetEnvironmentVariable("SCUM_SERVER_PAKS") is { Length: > 0 } s && Directory.Exists(s) ? s : null;
        using var ctx = AppTestContext.Create(inline: false);
        ctx.Services.Keys.Set(AesKeyText.FromEnvironmentOrStore()!);
        ctx.Services.UpdateSettings(settings => settings with { GamePaksFolder = RealPaks.Folder!, ServerPaksFolder = server ?? string.Empty });
        var (window, vm) = HeadlessUi.ShowMainWindow(ctx.Services, 1600, 900);
        try
        {
            await ctx.Services.Workspace.ConnectAsync(ProgressSink.Null);
            var project = await ctx.Services.Projects.CreateAsync(ctx.Combine("projects"), "Own lamp");
            var catalog = ctx.Services.Workspace.Catalog!;
            var model = await WriteStandInAsync(catalog, project.DirectoryPath, "SS_Real_Lamp");

            var vehicles = (VehiclesPageViewModel)vm.NavigateTo("vehicles")!;
            await vehicles.LoadCompletion;
            Assert.True(await vehicles.SelectAsync("BPC_Rager"));
            vehicles.CloneName = "OwnLamp";
            await vehicles.CreateCloneAsync();
            await vehicles.PreviewCompletion;
            Assert.True(HeadlessUi.PumpUntil(() => vehicles.Preview is not null && vehicles.HasPaints, TimeSpan.FromSeconds(60)));
            vehicles.StudioTab = StudioTab.Parts;
            await vehicles.StudioPartsCompletion;
            var row = Assert.Single(vehicles.PartModels);
            Assert.Equal("Real Lamp", row.Name);

            // The panel in the window (the page's 3D tab): the list with the model's Use button, and Import a model….
            vehicles.ShowPreviewTab = true;
            Assert.True(HeadlessUi.PumpUntil(() => HeadlessUi.FindNamed<ItemsControl>(window, "PartModelList") is { ItemCount: 1, IsEffectivelyVisible: true }, TimeSpan.FromSeconds(20)), "Your models is shown");
            var use = Assert.Single(HeadlessUi.Find<Button>(HeadlessUi.FindNamed<ItemsControl>(window, "PartModelList")!));
            Assert.Equal((Loc.T("Studio.Parts.MyModels.Use"), row.Place), (use.Content as string, use.Command));
            var import = HeadlessUi.FindNamed<Button>(window, "ImportPartModelButton");
            Assert.True(import is { IsEffectivelyVisible: true } && Equals(import.Content, Loc.T("Studio.Parts.MyModels.Import")) && import.Command == vehicles.ImportPartModelCommand, "Import a model… is shown");
            var clone = project.State.FindCloneOf(vehicles.SelectedItem!.PackagePath)!;
            string CloneOf(string part) => clone.Packages.Single(p => p.Old == RagerAttachments + "BPC_Rager_" + part).New;
            int Index(string part)
            {
                var index = vehicles.Preview!.Parts.ToList().FindIndex(p => p.Attachment == RagerAttachments + "BPC_Rager_" + part);
                Assert.True(index >= 0, $"{part} is not drawn: {string.Join(", ", vehicles.Preview.Parts.Select(p => p.Attachment).Distinct().Select(PackageMap.Leaf))}");
                return index;
            }

            var game = Parts.ToDictionary(p => p.Part, p => WorldBounds(vehicles.Preview!.Parts.Where(d => d.Attachment == RagerAttachments + "BPC_Rager_" + p.Part)));

            // A door moves on bones (a skeletal mesh): refused with the reason, nothing journaled.
            vehicles.OnStudioPick(Index("Door_FrontLeft"));
            var history = project.History.Count;
            row.Place.Execute(null);
            Assert.Equal(Loc.T("Studio.Parts.MyModels.Skeletal"), vehicles.StudioPartNote);
            Assert.Equal(history, project.History.Count);

            // The headlight and the seat (static meshes) take it: one step each.
            foreach (var (part, _) in Parts)
            {
                vehicles.OnStudioPick(Index(part));
                row.Place.Execute(null);
                Assert.Equal(++history, project.History.Count);
                output.WriteLine($"{part}: '{vehicles.StudioPartNote}' / '{vehicles.StudioPartModel}'");
                Assert.Equal(Loc.F("Studio.Parts.ModelFitted", "SM_SS_Real_Lamp", PackageMap.Leaf(VehicleParts.PackageOf(Parts.Single(p => p.Part == part).GameMesh))), vehicles.StudioPartModel);
            }

            // The 3D view draws the model where each part is, at its size, read from the model's own files.
            Assert.True(HeadlessUi.PumpUntil(() => Parts.All(p => vehicles.Preview!.Parts.Any(d => d.Attachment == CloneOf(p.Part))), TimeSpan.FromSeconds(60)), "the model is drawn on the parts");
            await vehicles.StudioPartsCompletion;
            foreach (var (part, _) in Parts)
            {
                var shown = WorldBounds(vehicles.Preview!.Parts.Where(p => p.Attachment == CloneOf(part)));
                output.WriteLine($"view {part}: game centre {game[part].Center} size {game[part].Size}; model centre {shown.Center} size {shown.Size}");
                Assert.True(Vector3.Distance(game[part].Center, shown.Center) < 1f, $"{part}: {shown.Center} vs {game[part].Center}");
                Assert.Equal(Largest(game[part].Size), Largest(shown.Size), 1f);
            }

            // The app's exports: the whole project's pak and the Vehicles page's pak, for the client and (with a server's files) the server.
            var whole = await ModExportService.ExportAsync(ctx.Services, new ModExportRequest(project, ctx.Combine("out"), null, IncludeServer: server is not null), ProgressSink.Null);
            var page = await ModExportService.ExportModuleAsync(ctx.Services, project, ExportModule.Vehicles, ctx.Combine("pages"), includeServer: server is not null, ProgressSink.Null);
            var results = whole.Concat(page).Where(r => r.Assets.Any(a => a.PackagePath == CloneOf(Parts[0].Part))).ToList();
            Assert.Equal(server is null ? 2 : 4, results.Count);
            List<FVector> standIn;
            using (var own = AssetCatalog.OpenLoose(ModelLibrary.FolderOf(project.DirectoryPath, model.MeshObjectPath, out _)!))
            {
                standIn = Vertices(own, model.MeshObjectPath);
            }

            var offsets = new Dictionary<(ProjectSourceRole, string), FTransform>();
            foreach (var result in results)
            {
                output.WriteLine($"{result.Role} {Path.GetFileName(result.PakPath)}: {result.Validation?.Summary}");
                foreach (var warning in result.Warnings)
                {
                    output.WriteLine("  " + warning);
                }

                Assert.True(result.Validation is { Passed: true }, string.Join('\n', result.Validation?.Problems ?? ["not checked"]));
                Assert.DoesNotContain(result.Warnings, w => w.Contains("SS_Real_Lamp", StringComparison.Ordinal) || w.Contains("could not be read", StringComparison.Ordinal));
                var (packages, _) = ModuleExport.ReadPak(result.PakPath!, catalog.ProjectName);
                Assert.Contains(model.MeshPackage, packages);
                using var written = AssetCatalog.OpenLoose(result.StagingDirectory);
                Assert.True(written.TryLoadObject<CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh>(model.MeshObjectPath, out _), "the shipped model loads at its own path");
                foreach (var (part, gameMesh) in Parts)
                {
                    Assert.Contains(CloneOf(part), packages);
                    var cdo = written.LoadPackage(CloneOf(part)).GetExports().Single(e => e.Name.StartsWith("Default__", StringComparison.Ordinal));
                    var setup = cdo.GetOrDefault<FStructFallback>("MeshSetup");
                    Assert.Equal(model.MeshObjectPath, setup.GetOrDefault<FSoftObjectPath>("Mesh").AssetPathName.Text);
                    var offset = Offset(setup.GetOrDefault<FStructFallback>("Offset"));
                    var placed = BoundingBox.FromPositions(standIn.SelectMany(v => Floats(offset.TransformPosition(v))).ToArray());
                    var own = BoundingBox.FromPositions(Vertices(catalog, gameMesh).SelectMany(Floats).ToArray());
                    output.WriteLine($"  {part}: offset {offset}; model placed centre {placed.Center} size {placed.Size}; game centre {own.Center} size {own.Size}");
                    Assert.True(Vector3.Distance(own.Center, placed.Center) < 0.5f, $"{part}: centre {placed.Center} vs {own.Center}");
                    Assert.Equal(Largest(own.Size), Largest(placed.Size), 0.5f);
                    offsets[(result.Role, part)] = offset;
                }
            }

            // The server's cook fits the model the same way (the bounds of both models are in its files too).
            foreach (var (part, _) in server is null ? [] : Parts)
            {
                Assert.True(offsets[(ProjectSourceRole.Server, part)].Equals(offsets[(ProjectSourceRole.Client, part)], 1e-4f), part);
            }

            // Ctrl+Z: the seat shows the game's model again.
            ctx.Services.Projects.Undo();
            await vehicles.StudioPartsCompletion;
            Assert.True(HeadlessUi.PumpUntil(() => !vehicles.Preview!.Parts.Any(p => p.Attachment == CloneOf("Seat_FrontLeft")), TimeSpan.FromSeconds(30)));
            Assert.Contains(vehicles.Preview!.Parts, p => p.Attachment == CloneOf("Headlight_FrontLeft"));
        }
        finally
        {
            window.Close();
            vm.Dispose();
        }
    }

    /// <summary>The stand-in import: the game's cooked armory table renamed into the project's imports folder.</summary>
    private static async Task<LibraryModel> WriteStandInAsync(AssetCatalog catalog, string projectDirectory, string token)
    {
        var model = new LibraryModel(token, UeCook.ImportsFolder + "/" + token);
        Assert.True(catalog.TryGetPackageFile(Table, out var file));
        var (uasset, uexp, ubulk) = ProjectExporter.ReadPackageFiles(catalog, file);
        var copy = PackageCloner.Clone(CookedPackage.Parse(uasset, uexp, ubulk, Table), Table, new PackageMap([KeyValuePair.Create(Table, model.MeshPackage)]));
        var stem = Path.Combine(projectDirectory, model.Folder, "SCUM", "Content", "ScumStudio", "Imports", token, "SM_" + token);
        Directory.CreateDirectory(Path.GetDirectoryName(stem)!);
        await copy.Bytes.WriteAsync(stem, ".uasset");
        if (copy.UBulk is not null)
        {
            await File.WriteAllBytesAsync(stem + ".ubulk", copy.UBulk);
        }

        Assert.Equal(model, Assert.Single(ModelLibrary.List(projectDirectory)));
        return model;
    }
}
