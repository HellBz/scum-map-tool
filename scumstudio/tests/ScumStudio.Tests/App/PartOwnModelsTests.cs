using System.Numerics;
using ScumStudio.App.Localization;
using ScumStudio.App.Services;
using ScumStudio.App.ViewModels;
using ScumStudio.Assets.Catalog;
using ScumStudio.Core.Geometry;
using ScumStudio.Formats.Packages;
using ScumStudio.Level.Editing;
using ScumStudio.Level.Export;
using ScumStudio.Level.Import;
using ScumStudio.Level.Projects;
using ScumStudio.Modding.Catalog;
using ScumStudio.Modding.Cloning;
using ScumStudio.Modding.Tuning;
using ScumStudio.Pak.Inspection;
using ScumStudio.Tests.Level;
using ScumStudio.Viewport;
using static ScumStudio.Tests.Modding.PartsSynthetic;

namespace ScumStudio.Tests.App;

/// <summary>
/// Discord #general 2026-10-31 (a user): "How you adding new vehicles? I try make my own, but clone require in-game assets
/// (i doesn't see option to upload new one)". A clone's part given one of the project's imported 3D models: fitted like
/// "Other model…" fits a model of the game, journaled, drawn at once, carried into the pak by the export for the client
/// and the server; the Parts panel's Your models lists the imports and puts one on the picked part; a part drawn as a
/// skeletal mesh takes none. A synthetic car on the Vehicles page; the import is a synthetic static mesh at an import's
/// path (this PC has no Unreal Engine 4.27).
/// </summary>
public sealed class PartOwnModelsTests
{
    private const string Door = "/Game/T/SK_Door.SK_Door";

    [Fact]
    public async Task AnImportedModelGoesOnAStaticPartFittedAndCtrlZTakesItBack()
    {
        using var rig = await Rig.CreateAsync("SS_Big_Wheel");
        var (page, project, model) = (rig.Page, rig.Project, rig.Model);

        // The wheel (a static mesh) takes it: one step, drawn at once fitted where the game's wheel is, the game's hidden.
        var wheel = page.Preview!.Parts.ToList().FindIndex(p => p.Attachment == PartModelViewportTests.StockWheel);
        page.OnStudioPick(wheel);
        var history = project.History.Count;
        Assert.True(page.SwapPartMesh(model.MeshObjectPath), page.StudioPartNote);
        Assert.Equal(history + 1, project.History.Count);
        Assert.Equal(model.MeshObjectPath, page.StudioPart!.Mesh);
        Assert.Equal(Loc.F("Studio.Parts.WheelModelFitted", "SM_SS_Big_Wheel", "SM_Wheel"), page.StudioPartModel);
        await page.StudioPartsCompletion;
        var shown = Assert.Single(page.Preview!.Parts, p => p.Attachment == PartModelViewportTests.CloneWheel);
        Assert.True(page.StudioPartOverrides.TryGetValue(wheel, out var game) && game.Hidden, "the game's wheel is hidden");
        var placed = BoundingBox.FromPositions(PartModelViewportTests.Transformed(shown));
        var expected = PartModelFit.Apply(PartModelViewportTests.WheelBone, PartModelViewportTests.RagerWheel);
        Assert.True(Vector3.Distance(expected.Center, placed.Center) < 0.01f, $"{placed.Center} vs {expected.Center}");
        Assert.Equal(expected.Size.X, placed.Size.X, 0.05f);

        // Ctrl+Z: the game's wheel again.
        rig.Services.Projects.Undo();
        await page.StudioPartsCompletion;
        Assert.DoesNotContain(page.Preview!.Parts, p => p.Attachment == PartModelViewportTests.CloneWheel);
    }

    [Fact]
    public async Task TheExportCarriesAPartsImportedModelForClientAndServer()
    {
        using var rig = await Rig.CreateAsync("SS_Big_Wheel");
        var (project, model) = (rig.Project, rig.Model);
        using var catalog = AssetCatalog.OpenLoose(rig.Game);

        // The step the Parts panel journals for the clone's wheel (its model = the import).
        var clone = project.State.FindCloneOf(PartModelViewportTests.CloneWheel)!;
        var cloned = PackageCloner.Clone(ModdableAssets.ReadPackage(catalog, PartModelViewportTests.StockWheel), PartModelViewportTests.StockWheel,
            new PackageMap(clone.Packages.Select(p => KeyValuePair.Create(p.Old, p.New))));
        var edit = VehicleAttachmentEdits.SwapMesh(CookedPackage.Parse(cloned.Bytes.UAsset, cloned.Bytes.UExp, null, PartModelViewportTests.CloneWheel), model.MeshObjectPath, _ => "StaticMesh");
        rig.Services.Projects.Apply(new SetAssetValueOp(PartModelViewportTests.CloneWheel, edit.Export, edit.Path, "Text", PartModelViewportTests.GameWheel, model.MeshObjectPath));

        // Export mod: the pak carries the model's files and the clone's wheel names the model, for the client and the server.
        var options = new ExportOptions { OutputDirectory = rig.Combine("out"), BendMeshes = _ => null, Validate = false }; // synthetic packages, no cooked data to check
        foreach (var role in new[] { ProjectSourceRole.Client, ProjectSourceRole.Server })
        {
            var result = await new ProjectExporter().ExportAsync(project, catalog, options, role);
            Assert.Contains(result.Assets, a => a.PackagePath == model.MeshPackage && a.VirtualPath == "SCUM/Content/ScumStudio/Imports/SS_Big_Wheel/SM_SS_Big_Wheel.uasset");
            Assert.Contains(PakInspector.ReadIndex(result.PakPath!).Entries, e => e.Path.EndsWith("ScumStudio/Imports/SS_Big_Wheel/SM_SS_Big_Wheel.uexp", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(model.MeshObjectPath, StagedMesh(result, PartModelViewportTests.CloneWheel));
        }

        // A model whose folder is gone is left out with a warning: the part keeps the game's model.
        Directory.Delete(Path.Combine(project.DirectoryPath, model.Folder), recursive: true);
        var gone = await new ProjectExporter().ExportAsync(project, catalog, options);
        Assert.Contains(gone.Warnings, w => w.Contains("imported 3D model SS_Big_Wheel", StringComparison.Ordinal) && w.Contains("keeps the game's model", StringComparison.Ordinal));
        Assert.DoesNotContain(gone.Assets, a => a.PackagePath == model.MeshPackage);
        Assert.Equal(PartModelViewportTests.GameWheel, StagedMesh(gone, PartModelViewportTests.CloneWheel));
    }

    [Fact]
    public async Task APaintedSkeletalPartKeepsItsKindOfModel()
    {
        using var rig = await Rig.CreateAsync("SS_Panel");
        var (page, project) = (rig.Page, rig.Project);
        page.OnStudioPick(page.Preview!.Parts.ToList().FindIndex(p => p.Attachment == Attachments + "/BPC_Car_Door_FrontLeft"));
        Assert.True(page.CanEditPart);
        var history = project.History.Count;

        // The door is skeletal, its model the clone's painted copy of the game's: a static model of the game or of the
        // project's imports is refused, nothing is journaled.
        Assert.False(page.SwapPartMesh(PartModelViewportTests.Zil));
        Assert.False(page.SwapPartMesh(rig.Model.MeshObjectPath));
        Assert.Contains(rig.Services.Notifications.Toasts, t => t.Message.Contains("a part keeps its kind of model", StringComparison.Ordinal));
        Assert.Equal(history, project.History.Count);
    }

    [Fact]
    public async Task YourModelsListsTheImportsAndUsePutsOneOnThePickedPart()
    {
        using var rig = await Rig.CreateAsync("SS_Big_Wheel", tab: false);
        var (page, project, model) = (rig.Page, rig.Project, rig.Model);

        // The Parts tab lists the project's models: the library the Map's My models and the Craftables page share.
        Assert.Empty(page.PartModels);
        page.StudioTab = StudioTab.Parts;
        var row = Assert.Single(page.PartModels);
        Assert.Equal(("Big Wheel", "SM_SS_Big_Wheel"), (row.Name, row.Caption));

        // Use with no part picked says what is missing; on the door it says why not.
        var history = project.History.Count;
        row.Place.Execute(null);
        Assert.Equal(Loc.T("Studio.Parts.PickFirst"), page.StudioPartNote);
        page.OnStudioPick(page.Preview!.Parts.ToList().FindIndex(p => p.Attachment == Attachments + "/BPC_Car_Door_FrontLeft"));
        row.Place.Execute(null);
        Assert.Equal(Loc.T("Studio.Parts.MyModels.Skeletal"), page.StudioPartNote);
        Assert.Equal(history, project.History.Count);

        // On the wheel it is "Other model…" with the model: one step, Ctrl+Z takes it back.
        var wheel = page.Preview!.Parts.ToList().FindIndex(p => p.Attachment == PartModelViewportTests.StockWheel);
        page.OnStudioPick(wheel);
        row.Place.Execute(null);
        Assert.Equal(history + 1, project.History.Count);
        Assert.Equal(model.MeshObjectPath, page.StudioPart!.Mesh);
        rig.Services.Projects.Undo();
        page.OnStudioPick(wheel);
        Assert.Equal(PartModelViewportTests.GameWheel, page.StudioPart!.Mesh);

        // Import a model… is the Craftables page's and the Map's import: without Unreal Engine 4.27 it says what it needs.
        await page.ImportPartModelCommand.ExecuteAsync(null);
        Assert.False(page.IsImportingPartModel);
        Assert.Equal(!ModelImports.HasEngine(rig.Services), page.PartModelEngineMissing);
        if (!ModelImports.HasEngine(rig.Services)) // this PC and CI; with the engine the scripted picker returns no file
        {
            Assert.Contains(rig.Services.Notifications.Toasts, t => t.Title == Loc.T("Studio.Parts.MyModels") && t.Message == ModelImports.NoEngineText(rig.Services));
        }

        Assert.Single(page.PartModels);

        // A model imported on another page meanwhile (the Map's My models): listed when the page is shown again.
        await WriteImportAsync(project.DirectoryPath, "SS_Lamp");
        page.OnNavigatedTo();
        Assert.Equal(["Big Wheel", "Lamp"], page.PartModels.Select(r => r.Name).Order(StringComparer.Ordinal));
    }

    /// <summary>A synthetic static mesh at <paramref name="token"/>'s place in the project's imports (<see cref="UeCook.ImportAsync"/>'s layout).</summary>
    private static Task WriteImportAsync(string projectDirectory, string token)
    {
        var p = new SyntheticLevelPackage();
        p.SetPayload(p.Export("SM_" + token, p.ScriptClass(Engine, "StaticMesh"), 0, flags: 0x3), p.Properties());
        return p.Build().WriteAsync(Path.Combine(projectDirectory, UeCook.ImportsFolder, token, "SCUM", "Content", "ScumStudio", "Imports", token, "SM_" + token));
    }

    /// <summary>The model a staged part of <paramref name="result"/> shows (<c>MeshSetup.Mesh</c>).</summary>
    private static string? StagedMesh(ExportResult result, string package)
    {
        var asset = Assert.Single(result.Assets, a => a.PackagePath == package);
        var stem = Path.Combine([result.StagingDirectory, .. asset.VirtualPath[..^".uasset".Length].Split('/')]);
        return VehicleAttachmentEdits.MeshOf(CookedPackage.Parse(File.ReadAllBytes(stem + ".uasset"), File.ReadAllBytes(stem + ".uexp"), null, package));
    }

    /// <summary>
    /// The synthetic car and its clone in a project with one import (<paramref name="token"/>, <see cref="UeCook.ImportAsync"/>'s
    /// folder layout holding a synthetic static mesh), the Vehicles page on the clone's 3D view (the Parts tab unless
    /// <paramref name="tab"/> is false). The models stand in as boxes of the real meshes' cooked bounds.
    /// </summary>
    private sealed class Rig : IDisposable
    {
        private readonly LevelTempDirectory _temp;
        private readonly AppTestContext _ctx;

        private Rig(LevelTempDirectory temp, AppTestContext ctx, VehiclesPageViewModel page, LibraryModel model)
        {
            (_temp, _ctx, Page, Model) = (temp, ctx, page, model);
        }

        public VehiclesPageViewModel Page { get; }

        public LibraryModel Model { get; }

        public AppServices Services => _ctx.Services;

        public Project Project => _ctx.Services.Projects.Current!;

        /// <summary>The synthetic game files.</summary>
        public string Game => _temp.Path;

        public string Combine(string name) => _ctx.Combine(name);

        public static async Task<Rig> CreateAsync(string token, bool tab = true)
        {
            var temp = new LevelTempDirectory();
            var clone = await PartModelViewportTests.WriteCarAsync(temp);
            var ctx = AppTestContext.Create(dialogs: new ScriptedDialogService());
            await ctx.Services.Projects.CreateAsync(ctx.Combine("projects"), "Own models");
            ctx.Services.Projects.Apply(clone);
            await WriteImportAsync(ctx.Services.Projects.Current!.DirectoryPath, token);
            var model = new LibraryModel(token, UeCook.ImportsFolder + "/" + token);

            var page = new VehiclesPageViewModel(ctx.Services);
            page.PreviewLoaderOverride = (_, _) => Task.FromResult<PreviewModel?>(PartModelViewportTests.Car());
            page.PartModelLoaderOverride = m => m == model.MeshObjectPath ? PartModelViewportTests.Box("SM_" + token, PartModelViewportTests.ZilWheel) : null;
            page.MeshBoundsOverride = m => m == PartModelViewportTests.GameWheel ? PartModelViewportTests.RagerWheel
                : m == Door ? new BoundingBox(new Vector3(-50, -5, 0), new Vector3(50, 5, 100))
                : m == model.MeshObjectPath || m == PartModelViewportTests.Zil ? PartModelViewportTests.ZilWheel
                : null;
            Assert.True(await page.OpenLooseFolderAsync(temp.Path));
            Assert.True(await page.SelectAsync("BPC_New"));
            await page.PreviewCompletion;
            await page.StudioPartsCompletion;
            if (tab)
            {
                page.StudioTab = StudioTab.Parts;
            }

            return new Rig(temp, ctx, page, model);
        }

        public void Dispose()
        {
            Page.Dispose();
            _ctx.Dispose();
            _temp.Dispose();
        }
    }
}
