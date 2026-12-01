using ScumStudio.App.Services;
using ScumStudio.App.ViewModels;
using ScumStudio.Core.Abstractions;
using ScumStudio.Level.Import;
using ScumStudio.Tests.Level;

namespace ScumStudio.Tests.App;

/// <summary>
/// The import's setting and questions through the view models (synthetic loose game files, a stand-in engine folder whose
/// editor is never run): Settings › Unreal Engine 4.27 folder (Discord: "where can i change the path?"), which the import
/// then uses first; the question before a big file on the Craftables and Map pages (Discord: a 109 MB model filled the
/// disk); the words for a refused or stopped import and for materials the game would draw flat or grey.
/// </summary>
public sealed class ModelImportAppTests
{
    [Fact]
    public async Task TheSettingsPageKeepsTheEngineFolderAndTheImportUsesItFirst()
    {
        var dialogs = new ScriptedDialogService();
        using var ctx = AppTestContext.Create(dialogs: dialogs);
        var engine = UeCookTests.FakeEngine(ctx.Combine("Epic", "UE_4.27"));
        using var settings = new SettingsPageViewModel(ctx.Services);

        // A folder that is not 4.27: said under the box and in the toast; kept, and the import looks further.
        settings.UnrealEngineFolder = ctx.Combine("Epic");
        Assert.False(settings.EngineFound);
        Assert.Contains("is not an Unreal Engine 4.27 folder", settings.EngineStatus, StringComparison.Ordinal);
        settings.SavePathsCommand.Execute(null);
        Assert.Contains(ctx.Services.Notifications.Toasts, t => t.Message?.Contains("is not an Unreal Engine 4.27 folder", StringComparison.Ordinal) == true);
        Assert.Equal(ctx.Combine("Epic"), ctx.Services.Settings.Load().UnrealEngineFolder);
        Assert.NotEqual(engine, ModelImports.Engine(ctx.Services));

        // Browse into the engine's Binaries folder: the engine's own folder is taken; saved, the import uses it first.
        dialogs.Folders.Enqueue(Path.Combine(engine, "Engine", "Binaries", "Win64"));
        await settings.BrowseCommand.ExecuteAsync("engine");
        Assert.Equal(engine, settings.UnrealEngineFolder);
        Assert.True(settings.EngineFound);
        Assert.Equal($"Import 3D model uses Unreal Engine 4.27 in {engine}.", settings.EngineStatus);
        settings.SavePathsCommand.Execute(null);
        Assert.Equal(engine, ctx.Services.Settings.Load().UnrealEngineFolder);
        Assert.Equal(engine, ModelImports.Engine(ctx.Services));
        Assert.True(ModelImports.HasEngine(ctx.Services));
        using (var again = new SettingsPageViewModel(ctx.Services))
        {
            Assert.Equal(engine, again.UnrealEngineFolder);
        }

        // Emptied: the import looks in SCUMSTUDIO_UE427 and the default folder again, and the message names them.
        settings.UnrealEngineFolder = string.Empty;
        settings.SavePathsCommand.Execute(null);
        Assert.Null(ctx.Services.Settings.Load().UnrealEngineFolder);
        Assert.Contains(UeCook.DefaultEngineDirectory, ModelImports.NoEngineText(ctx.Services), StringComparison.Ordinal);
        Assert.Contains("Settings › Folders › Unreal Engine 4.27 folder", ModelImports.NoEngineText(ctx.Services), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ABigFileIsImportedOnlyAfterTheQuestionOnTheCraftablesPage()
    {
        var dialogs = new ScriptedDialogService();
        using var ctx = AppTestContext.Create(dialogs: dialogs);
        var fbx = await PrepareAsync(ctx);
        using var page = new CraftablesPageViewModel(ctx.Services);

        // Picked: the page asks first, with the size, the textures inside and the disk the engine needs. The file is read for
        // its textures on a worker (a big FBX on a slow drive takes seconds): the click returns before the question is made.
        dialogs.OpenFiles.Enqueue(fbx);
        var asking = page.ImportModelCommand.ExecuteAsync(null);
        Assert.False(asking.IsCompleted);
        await asking;
        Assert.True(page.BigModel.IsAsking);
        Assert.StartsWith("Car.fbx is a big file (26 MB).", page.BigModel.Text, StringComparison.Ordinal);
        Assert.Contains("only with 30 GB free on", page.BigModel.Text, StringComparison.Ordinal);
        Assert.EndsWith("It carries 2 textures inside (11 MB).", page.BigModel.Text, StringComparison.Ordinal);

        // Cancel: nothing runs.
        var toasts = ctx.Services.Notifications.Toasts.Count;
        page.BigModel.CancelCommand.Execute(null);
        Assert.False(page.BigModel.IsAsking);
        Assert.Equal(toasts, ctx.Services.Notifications.Toasts.Count);

        // Import: the import runs with the setting's engine. It gets as far as the game's settings (these loose test files
        // have no pakchunk0) before any engine would start.
        dialogs.OpenFiles.Enqueue(fbx);
        await page.ImportModelCommand.ExecuteAsync(null);
        await page.BigModel.ImportCommand.ExecuteAsync(null);
        Assert.False(page.BigModel.IsAsking);
        Assert.Contains(ctx.Services.Notifications.Toasts, t => t.Message?.Contains("DefaultEngine.ini could not be read", StringComparison.Ordinal) == true);
        Assert.False(page.IsImporting);
        Assert.Empty(page.Items);
    }

    [Fact]
    public async Task ABigFileWaitsForTheQuestionInMyModelsToo()
    {
        var dialogs = new ScriptedDialogService();
        using var ctx = AppTestContext.Create(dialogs: dialogs);
        using var map = new MapPageViewModel(ctx.Services);
        var fbx = await PrepareAsync(ctx);
        await map.LoadCompletion;

        map.RefreshMyModels();
        Assert.False(map.ModelEngineMissing); // the setting's engine
        dialogs.OpenFiles.Enqueue(fbx);
        await map.ImportMapModelCommand.ExecuteAsync(null);
        Assert.True(map.BigModel.IsAsking);
        Assert.StartsWith("Car.fbx is a big file", map.BigModel.Text, StringComparison.Ordinal);
        map.BigModel.CancelCommand.Execute(null);
        Assert.False(map.BigModel.IsAsking);
        Assert.False(map.IsImportingModel);

        // A small file is not asked about.
        var small = ctx.Combine("models", "Cup.obj");
        await File.WriteAllTextAsync(small, "v 0 0 0\n");
        Assert.Null(await ModelImports.BigFileWarningAsync(small));
    }

    [Fact]
    public void ARefusedOrStoppedImportSaysWhyAndWhatGrew()
    {
        using var ctx = AppTestContext.Create();
        var refused = ModelImports.DiskText(new EngineDiskSpaceException("x", stopped: false, @"C:\", 12L << 30, 0, []));
        Assert.StartsWith(@"Only 12 GB is free on C:\. Importing a 3D model needs at least 30 GB free there", refused, StringComparison.Ordinal);

        KeyValuePair<string, long>[] largest = [KeyValuePair.Create(@"C:\ue\SCUM\Saved\Cooked", 300L << 30), KeyValuePair.Create(@"C:\Temp", 2L << 30)];
        var low = ModelImports.DiskText(new EngineDiskSpaceException("x", stopped: true, @"C:\", 9L << 30, 280L << 30, largest));
        Assert.StartsWith(@"The import was stopped to protect the drive: C:\ had only 9", low, StringComparison.Ordinal);
        Assert.Contains(@"C:\ue\SCUM\Saved\Cooked 300 GB, C:\Temp 2", low, StringComparison.Ordinal);

        var used = ModelImports.DiskText(new EngineDiskSpaceException("x", stopped: true, @"C:\", 300L << 30, 51L << 30, largest));
        Assert.StartsWith("The import was stopped to protect the drive: it had used 51 GB (an import may use at most 50 GB).", used, StringComparison.Ordinal);
    }

    /// <summary>Loose game files, a project, the stand-in engine in Settings, and a 26 MB FBX carrying two textures (11 MB).</summary>
    private static async Task<string> PrepareAsync(AppTestContext ctx)
    {
        var game = ctx.Combine("game");
        SyntheticLevels.WriteContent(game, withBlueprintPackage: true);
        await ctx.Services.Workspace.OpenLooseAsync(game, ProgressSink.Null);
        await ctx.Services.Projects.CreateAsync(ctx.Combine("projects"), "Big");
        var engine = UeCookTests.FakeEngine(ctx.Combine("UE_4.27"));
        ctx.Services.UpdateSettings(s => s with { UnrealEngineFolder = engine });
        var fbx = ctx.Combine("models", "Car.fbx");
        Directory.CreateDirectory(Path.GetDirectoryName(fbx)!);
        await using (var file = File.Create(fbx))
        {
            foreach (var length in new[] { 4 << 20, 7 << 20 })
            {
                file.Write([7, .. "Content"u8, (byte)'R', .. BitConverter.GetBytes(length)]);
                file.Write(new byte[length]);
            }

            file.SetLength(26L << 20);
        }

        return fbx;
    }
}
