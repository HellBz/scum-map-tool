using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScumStudio.App.Localization;
using ScumStudio.App.ViewModels;
using ScumStudio.Assets.Catalog;
using ScumStudio.Level.Import;
using ScumStudio.Level.Projects;

namespace ScumStudio.App.Services;

/// <summary>
/// The one import of 3D models (FBX, OBJ) behind the Craftables page's Import 3D model and the Map's Add object › My
/// models: the engine check, the file picker and <see cref="UeCook.ImportAsync"/> under the app's operation runner. The
/// model lands in the project's library (<see cref="ModelLibrary"/>), which both pages list: imported once, used in both.
/// </summary>
public static class ModelImports
{
    /// <summary>From this size a 3D file is big: the page asks before it is imported (<see cref="BigFileWarningAsync"/>).</summary>
    public const long BigFileBytes = 25L << 20;

    /// <summary>The engine the import uses: Settings › Unreal Engine 4.27 folder, then <see cref="UeCook.EngineVariable"/>, then the default; null when none is 4.27.</summary>
    public static string? Engine(AppServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return UeCook.FindEngine(services.Settings.Load().UnrealEngineFolder);
    }

    /// <summary>Unreal Engine 4.27 is where the import looks (it needs it).</summary>
    public static bool HasEngine(AppServices services) => Engine(services) is not null;

    /// <summary>What the import needs when <see cref="HasEngine"/> is false: the folders it looked in and the setting.</summary>
    public static string NoEngineText(AppServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return Loc.F("Craftables.Import.NoEngine", string.Join(", ", UeCook.EngineCandidates(services.Settings.Load().UnrealEngineFolder)), UeCook.EngineVariable);
    }

    /// <summary>
    /// Picks an FBX or OBJ file for the open project. Null when the game files or a project are missing
    /// (<paramref name="noProjectText"/>) or Unreal Engine 4.27 is not installed (<see cref="NoEngineText"/>), each said in a
    /// notification under <paramref name="title"/>, or when the picker was closed.
    /// </summary>
    public static async Task<ModelImportJob?> PickAsync(AppServices services, string title, string noProjectText)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Workspace.Catalog is not { } catalog || services.Projects.Current is not { } project)
        {
            services.Notifications.Warning(title, services.Projects.HasProject ? Loc.T("Craftables.ConnectFirst") : noProjectText);
            return null;
        }

        if (!HasEngine(services))
        {
            services.Notifications.Error(title, NoEngineText(services));
            return null;
        }

        var file = await services.Dialogs.OpenFileAsync(Loc.T("Craftables.Import"), string.Join(';', UeCook.Extensions), Loc.T("Craftables.Import.Filter")).ConfigureAwait(true);
        return file is null ? null : new ModelImportJob(catalog, project, file);
    }

    /// <summary>
    /// Imports <paramref name="job"/>'s file into its project's library (minutes the first time); null when it failed or
    /// was cancelled (the operation runner reports it). Materials the game would draw flat or grey are named in a warning.
    /// </summary>
    public static async Task<ImportedModel?> ImportAsync(AppServices services, ModelImportJob job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(job);
        services.Keys.TryGet(out var key);
        var engine = services.Settings.Load().UnrealEngineFolder;
        var (ok, model) = await services.Operations.RunAsync(Loc.F("Craftables.Importing", Path.GetFileName(job.File)), async (sink, ct) =>
        {
            try
            {
                return await UeCook.ImportAsync(job.Catalog, job.File, job.Project.DirectoryPath, sink, engine, aesKey: key, cancellationToken: ct).ConfigureAwait(false);
            }
            catch (EngineDiskSpaceException ex)
            {
                throw new IOException(DiskText(ex), ex);
            }
        }, cancellationToken).ConfigureAwait(true);
        if (!ok || model is null)
        {
            return null;
        }

        var name = new LibraryModel(model.Token, model.Folder).Name;
        if (model.UntexturedMaterials.Count > 0)
        {
            services.Notifications.Warning(Loc.T("Craftables.Import.Check"), Loc.F("Craftables.Import.Untextured", name, string.Join(", ", model.UntexturedMaterials)));
        }

        if (model.PartWithoutMaterial)
        {
            services.Notifications.Warning(Loc.T("Craftables.Import.Check"), Loc.F("Craftables.Import.NoMaterial", name));
        }

        return model;
    }

    /// <summary>The words for an import refused or stopped to keep a drive from filling up.</summary>
    public static string DiskText(EngineDiskSpaceException ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        var folders = string.Join(", ", ex.Largest.Select(f => f.Key + " " + AssetDetailsViewModel.FormatBytes(f.Value)));
        return !ex.Stopped ? Loc.F("Craftables.Import.DiskLow", AssetDetailsViewModel.FormatBytes(ex.FreeBytes), ex.Drive, AssetDetailsViewModel.FormatBytes(UeCook.MinFreeToStart))
            : ex.StoppedForFreeSpace ? Loc.F("Craftables.Import.DiskStoppedLow", ex.Drive, AssetDetailsViewModel.FormatBytes(ex.FreeBytes), AssetDetailsViewModel.FormatBytes(UeCook.MinFreeWhileRunning), folders)
            : Loc.F("Craftables.Import.DiskStoppedUsed", AssetDetailsViewModel.FormatBytes(ex.UsedBytes), AssetDetailsViewModel.FormatBytes(UeCook.MaxJobGrowth), folders);
    }

    /// <summary>
    /// What the page says before <paramref name="file"/> is imported when it is big (<see cref="BigFileBytes"/>): its size, the
    /// textures an FBX carries inside, and the time and disk the engine needs; null when it is small. The FBX is read for its
    /// textures on a worker: the whole file, seconds from a slow drive.
    /// </summary>
    public static async Task<string?> BigFileWarningAsync(string file)
    {
        var size = File.Exists(file) ? new FileInfo(file).Length : 0;
        if (size < BigFileBytes)
        {
            return null;
        }

        var text = Loc.F("Craftables.Import.Big", Path.GetFileName(file), AssetDetailsViewModel.FormatBytes(size), AssetDetailsViewModel.FormatBytes(UeCook.MinFreeToStart),
            Path.GetPathRoot(UeCook.DefaultProjectDirectory), AssetDetailsViewModel.FormatBytes(UeCook.MaxJobGrowth));
        (int Count, long Bytes) media = (0, 0);
        try
        {
            media = Path.GetExtension(file).Equals(".fbx", StringComparison.OrdinalIgnoreCase) ? await Task.Run(() => UeCook.EmbeddedMedia(file)).ConfigureAwait(true) : media;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // not readable now: the import says what it finds
        }

        return media.Count > 0 ? text + " " + Loc.F("Craftables.Import.Big.Pictures", media.Count, AssetDetailsViewModel.FormatBytes(media.Bytes)) : text;
    }
}

/// <summary>A picked 3D file and where it goes (<see cref="ModelImports.PickAsync"/>).</summary>
/// <param name="Catalog">The game files it is checked against.</param>
/// <param name="Project">The project it is kept in (the one open when it was picked).</param>
/// <param name="File">The FBX or OBJ file.</param>
public sealed record ModelImportJob(AssetCatalog Catalog, Project Project, string File);

/// <summary>
/// The question a page shows before a big 3D file is imported (Discord #bug-reports: a 109 MB model took 15 minutes and
/// filled the disk; <see cref="ModelImports.BigFileWarningAsync"/>): Import runs it, Cancel drops it. A small file runs at once.
/// </summary>
public sealed partial class BigModelQuestion : ObservableObject
{
    private readonly Func<ModelImportJob, Task> _import;
    private ModelImportJob? _job;

    /// <summary>Creates the question over the page's import (<paramref name="import"/>).</summary>
    public BigModelQuestion(Func<ModelImportJob, Task> import) => _import = import;

    /// <summary>The warning while a big file waits for Import or Cancel; null otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAsking))]
    private string? _text;

    /// <summary>A big file waits for Import or Cancel.</summary>
    public bool IsAsking => Text is not null;

    /// <summary>Imports <paramref name="job"/> at once when its file is small; otherwise shows the question.</summary>
    public async Task StartAsync(ModelImportJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (await ModelImports.BigFileWarningAsync(job.File).ConfigureAwait(true) is not { } warning)
        {
            await _import(job).ConfigureAwait(true);
            return;
        }

        (_job, Text) = (job, warning);
    }

    [RelayCommand]
    private Task ImportAsync()
    {
        var job = _job;
        (_job, Text) = (null, null);
        return job is null ? Task.CompletedTask : _import(job);
    }

    [RelayCommand]
    private void Cancel() => (_job, Text) = (null, null);
}
