using ScumStudio.Assets.Catalog;
using ScumStudio.Core.Geometry;
using ScumStudio.Level.Import;
using ScumStudio.Modding;
using ScumStudio.Modding.Tuning;

namespace ScumStudio.Level.Export;

public sealed partial class ProjectExporter
{
    /// <summary>
    /// The imported 3D models (<see cref="ModelLibrary"/>, Pheidian: "import custom models into the editor") one export
    /// draws on the map or on vehicle parts. A placement, mesh swap or part model whose model folder is gone is left out
    /// with a warning (the game would draw nothing there); every model a written level or part draws ships in the pak at its
    /// own <c>/Game/ScumStudio/Imports/&lt;token&gt;/</c> folder, for the client and the server alike.
    /// </summary>
    internal sealed class ModelCarry(string? projectDirectory)
    {
        private readonly Dictionary<string, (string? Folder, string Problem)> _folders = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _written = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The folder of the model <paramref name="meshPath"/> draws (read once), or null with the reason.</summary>
        public string? FolderOf(string meshPath, out string problem)
        {
            var token = ModelLibrary.TokenOf(meshPath) ?? string.Empty;
            if (!_folders.TryGetValue(token, out var known))
            {
                var folder = ModelLibrary.FolderOf(projectDirectory, meshPath, out var reason);
                _folders[token] = known = (folder, reason);
            }

            problem = known.Problem;
            return known.Folder;
        }

        /// <summary>
        /// The meshes of the models <paramref name="meshPaths"/> names, read from their own folders for the export's bounds,
        /// collision and grass checks (the game's catalog has none of them); each catalog is closed once its mesh is read.
        /// </summary>
        public Dictionary<string, BendMesh?> Describe(IEnumerable<string> meshPaths)
        {
            var described = new Dictionary<string, BendMesh?>(StringComparer.OrdinalIgnoreCase);
            foreach (var mesh in meshPaths.Where(ModelLibrary.IsModelMesh))
            {
                if (FolderOf(mesh, out _) is not { } folder)
                {
                    continue;
                }

                try
                {
                    using var own = AssetCatalog.OpenLoose(folder);
                    var read = new BendSupport(own).Describe(mesh);
                    described[mesh] = read;
                    described[AssetPaths.SplitObjectPath(mesh).PackagePath] = read;
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or NotSupportedException)
                {
                    described[mesh] = null; // read as a point (its place), as an unreadable game mesh is
                }
            }

            return described;
        }

        /// <summary>
        /// <paramref name="request"/> without the new actors and mesh swaps of <paramref name="level"/> that draw a model
        /// whose folder is not usable (each one a warning); the models of the rest are remembered for <see cref="CopyInto"/>.
        /// </summary>
        public LevelEditRequest Keep(string level, LevelEditRequest request, List<string> warnings)
        {
            var dropped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool Usable(string what, string mesh)
            {
                if (!ModelLibrary.IsModelMesh(mesh))
                {
                    return true;
                }

                if (FolderOf(mesh, out var problem) is null)
                {
                    warnings.Add($"{level}: {what} draws the imported 3D model {ModelLibrary.TokenOf(mesh)}, which {problem} (removed from the project's imports folder?); it was left out.");
                    return false;
                }

                _written.Add(ModelLibrary.TokenOf(mesh)!);
                return true;
            }

            var adds = new List<StaticMeshActorAdd>();
            foreach (var add in request.StaticMeshAdds)
            {
                if (Usable(add.NewName, add.StaticMesh))
                {
                    adds.Add(add);
                }
                else
                {
                    dropped.Add(add.NewName);
                }
            }

            var meshes = request.Meshes.Where(m => Usable(m.Component is null ? m.Actor : m.Actor + "." + m.Component, m.StaticMesh)).ToList();
            if (adds.Count == request.StaticMeshAdds.Count && meshes.Count == request.Meshes.Count)
            {
                return request;
            }

            return request with
            {
                StaticMeshAdds = adds,
                Meshes = meshes,
                Loot = request.Loot.Where(l => !dropped.Contains(l.Actor)).ToList(),
                Transforms = request.Transforms.Where(t => !dropped.Contains(t.Actor)).ToList(),
            };
        }

        /// <summary>
        /// <paramref name="request"/> without the vehicle parts' model edits (<c>#MeshSetup.Mesh</c>) that name a model whose
        /// folder is not usable (each one a warning: the part keeps the game's model); the models of the rest are remembered
        /// for <see cref="CopyInto"/>.
        /// </summary>
        public AssetModRequest KeepParts(AssetModRequest request, List<string> warnings)
        {
            var edits = new Dictionary<string, IReadOnlyList<TunableEdit>>(StringComparer.OrdinalIgnoreCase);
            var dropped = false;
            foreach (var (package, list) in request.Edits)
            {
                var kept = list.Where(e =>
                {
                    var mesh = e.Value.Trim();
                    if (e.Path != VehicleAttachmentEdits.MeshPath || !ModelLibrary.IsModelMesh(mesh))
                    {
                        return true;
                    }

                    if (FolderOf(mesh, out var problem) is null)
                    {
                        warnings.Add($"{package}: its model is the imported 3D model {ModelLibrary.TokenOf(mesh)}, which {problem} (removed from the project's imports folder?); the part keeps the game's model.");
                        return false;
                    }

                    _written.Add(ModelLibrary.TokenOf(mesh)!);
                    return true;
                }).ToList();
                dropped |= kept.Count < list.Count;
                if (kept.Count > 0)
                {
                    edits[package] = kept;
                }
            }

            return dropped ? request with { Edits = edits } : request;
        }

        /// <summary>The cooked bounds of a model's mesh, read from its own folder; null for any other mesh or when unreadable.</summary>
        public BoundingBox? BoundsOf(string meshPath)
        {
            if (!ModelLibrary.IsModelMesh(meshPath) || FolderOf(meshPath, out _) is not { } folder)
            {
                return null;
            }

            using var own = AssetCatalog.OpenLoose(folder);
            return PartModelFit.BoundsOf(own, meshPath);
        }

        /// <summary>
        /// Copies the files of every model a written level or part draws into <paramref name="staging"/> (<c>SCUM/Content/...</c>,
        /// as the Craftables pak carries them) and returns their packages.
        /// </summary>
        public IReadOnlyList<ExportedAsset> CopyInto(string staging, string projectName)
        {
            var assets = new List<ExportedAsset>();
            foreach (var token in _written.Order(StringComparer.OrdinalIgnoreCase))
            {
                var folder = _folders[token].Folder!;
                UeCook.CopyTree(folder, staging);
                assets.AddRange(Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Where(AssetPaths.IsPackageFile)
                    .Select(file => Path.GetRelativePath(folder, file).Replace('\\', '/'))
                    .Select(virtualPath => new ExportedAsset(AssetPaths.ToPackagePath(virtualPath, projectName), virtualPath, IsClone: false)));
            }

            return assets;
        }
    }
}
