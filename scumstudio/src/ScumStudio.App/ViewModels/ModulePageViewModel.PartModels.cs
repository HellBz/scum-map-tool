using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScumStudio.App.Localization;
using ScumStudio.App.Services;
using ScumStudio.Assets.Catalog;
using ScumStudio.Level.Import;

namespace ScumStudio.App.ViewModels;

/// <content>
/// Your models on the Parts panel (Discord #general, 2026-10-31: "clone require in-game assets (i doesn't see option to
/// upload new one)"): the project's imported 3D models (<see cref="ModelLibrary"/>, the same ones as the Map's My models and
/// the Craftables page), each put on the picked part by Use as "Other model…" puts a model of the game: fitted where the
/// part's own model is, one journal step, carried into the pak by the export. Import a model… is the same import
/// (<see cref="ModelImports"/>). They are static meshes, so a part drawn as a skeletal mesh (doors, hoods, bumpers and body
/// panels of the cars) is refused with the reason.
/// </content>
public abstract partial class ModulePageViewModel
{
    private CancellationTokenSource? _partModelImportCancel;
    private string? _partModelsOf;

    /// <summary>The project's 3D models (a row's Place command is Use: the picked part takes it).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPartModels))]
    private IReadOnlyList<MapModelRow> _partModels = [];

    /// <summary>A 3D file is being imported (shows Cancel).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ImportPartModelCommand))]
    private bool _isImportingPartModel;

    /// <summary>Unreal Engine 4.27 is not installed: the import explains what it needs instead of starting.</summary>
    [ObservableProperty]
    private bool _partModelEngineMissing;

    /// <summary>The project has imported 3D models.</summary>
    public bool HasPartModels => PartModels.Count > 0;

    /// <summary>What the import needs (<see cref="PartModelEngineMissing"/>).</summary>
    public string PartModelEngineHint => ModelImports.NoEngineText(_services);

    /// <summary>Lists the open project's 3D models again (the Parts tab opens, the page is shown again, another project opens, an import ends).</summary>
    public void RefreshPartModels()
    {
        _partModelsOf = _services.Projects.Current?.DirectoryPath;
        PartModelEngineMissing = !ModelImports.HasEngine(_services);
        PartModels = ModelLibrary.List(_partModelsOf).Select(m => new MapModelRow(m, 0, UsePartModel, PartModelPictureAsync)).ToList();
    }

    partial void OnStudioTabChanged(StudioTab value)
    {
        if (value == StudioTab.Parts)
        {
            RefreshPartModels();
        }
    }

    /// <inheritdoc />
    public override void OnNavigatedTo()
    {
        base.OnNavigatedTo();
        if (StudioTab == StudioTab.Parts)
        {
            RefreshPartModels(); // the page is kept: a model imported on the Map or the Craftables page meanwhile
        }
    }

    /// <summary>The list follows the open project while the Parts tab is shown.</summary>
    private void RefreshPartModelsOfProject()
    {
        if (StudioTab == StudioTab.Parts && !string.Equals(_partModelsOf, _services.Projects.Current?.DirectoryPath, StringComparison.OrdinalIgnoreCase))
        {
            RefreshPartModels();
        }
    }

    /// <summary>Puts <paramref name="row"/>'s model on the picked part in place of its own (refused for a skeletal part, with the reason).</summary>
    private void UsePartModel(MapModelRow row)
    {
        if (_studioPart is not { } part)
        {
            StudioPartNote = Loc.T("Studio.Parts.PickFirst");
            return;
        }

        if ((part.GameMesh ?? part.Mesh) is { } own && ClassOfMesh(own) == "SkeletalMesh")
        {
            StudioPartNote = Loc.T("Studio.Parts.MyModels.Skeletal");
            return;
        }

        if (ModelLibrary.FolderOf(_services.Projects.Current?.DirectoryPath, row.Model.MeshPackage, out var problem) is null)
        {
            _services.Notifications.Warning(Loc.T("Studio.Parts.MyModels"), Loc.F("Map.MyModels.Gone", row.Name, problem));
            RefreshPartModels();
            return;
        }

        SwapPartMesh(row.Model.MeshObjectPath);
    }

    [RelayCommand(CanExecute = nameof(CanImportPartModel))]
    private async Task ImportPartModelAsync()
    {
        var title = Loc.T("Studio.Parts.MyModels");
        if (await ModelImports.PickAsync(_services, title, Loc.T("Studio.Parts.MyModels.NoProject")).ConfigureAwait(true) is not { } job)
        {
            PartModelEngineMissing = !ModelImports.HasEngine(_services);
            return;
        }

        using var cancel = _partModelImportCancel = new CancellationTokenSource();
        IsImportingPartModel = true;
        try
        {
            if (await ModelImports.ImportAsync(_services, job, cancel.Token).ConfigureAwait(true) is { } model)
            {
                _services.Notifications.Success(title, Loc.F("Studio.Parts.MyModels.Imported", new LibraryModel(model.Token, model.Folder).Name, job.Project.Manifest.Name));
            }
        }
        finally
        {
            _partModelImportCancel = null;
            IsImportingPartModel = false;
            RefreshPartModels();
        }
    }

    private bool CanImportPartModel() => !IsImportingPartModel;

    [RelayCommand]
    private void CancelPartModelImport() => _partModelImportCancel?.Cancel();

    /// <summary>The 3D picture of a model, made from its own cooked files (the Assets page's thumbnails).</summary>
    private async Task<Bitmap?> PartModelPictureAsync(MapModelRow row, CancellationToken cancellationToken)
    {
        if (ModelLibrary.FolderOf(_services.Projects.Current?.DirectoryPath, row.Model.MeshPackage, out _) is not { } folder)
        {
            return null;
        }

        using var own = AssetCatalog.OpenLoose(folder);
        if (!own.TryGetPackageFile(row.Model.MeshPackage, out var file))
        {
            return null;
        }

        var png = await _services.Thumbnails.GetAssetAsync(own, new PackageEntry(file.Path, row.Model.MeshPackage, "StaticMesh"), cancellationToken).ConfigureAwait(false);
        return png is null ? null : await Task.Run(() => new Bitmap(png), cancellationToken).ConfigureAwait(false);
    }
}
