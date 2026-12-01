namespace ScumStudio.Assets.Catalog;

/// <summary>A package another one imports, or that imports it, with the class of its main object when known.</summary>
/// <param name="PackagePath">Package path (<c>/Game/A/SK_B</c>).</param>
/// <param name="ClassName">Class of the package's main object (<c>SkeletalMesh</c>, <c>AnimMontage</c>, <c>BlueprintGeneratedClass</c> …), or null.</param>
public sealed record PackageReference(string PackagePath, string? ClassName)
{
    /// <summary>Package name.</summary>
    public string Name => PackagePath[(PackagePath.LastIndexOf('/') + 1)..];

    /// <summary>Folder path.</summary>
    public string Folder => PackagePath[..Math.Max(PackagePath.LastIndexOf('/'), 0)];
}

/// <summary>
/// Which packages import which, read from the import table of every package header (<see cref="AssetCatalog.BuildReferences"/>):
/// SCUM's <c>AssetRegistry.bin</c> keeps no dependencies (its dependency section is empty), so a package's "used by" can only
/// be found by reading them all. Imports of packages the catalog does not have (the <c>/Script</c> modules) are left out.
/// </summary>
public sealed class PackageReferences
{
    private readonly string[] _paths;
    private readonly string?[] _classes;
    private readonly Dictionary<string, int> _ids;
    private readonly int[][] _usedBy;

    internal PackageReferences(string[] paths, string?[] classes, Dictionary<string, int> ids, int[]?[] imports)
    {
        _paths = paths;
        _classes = classes;
        _ids = ids;
        var counts = new int[paths.Length];
        foreach (var list in imports)
        {
            foreach (var target in list ?? [])
            {
                counts[target]++;
            }
        }

        _usedBy = counts.Select(c => c == 0 ? [] : new int[c]).ToArray();
        Array.Clear(counts);
        for (var source = 0; source < imports.Length; source++)
        {
            foreach (var target in imports[source] ?? [])
            {
                _usedBy[target][counts[target]++] = source;
            }
        }

        ImportCount = imports.Sum(i => i?.Length ?? 0);
    }

    /// <summary>Packages read.</summary>
    public int Count => _paths.Length;

    /// <summary>Package imports found (one per importing package and imported package).</summary>
    public int ImportCount { get; }

    /// <summary>The packages that import <paramref name="packagePath"/>, with their classes; empty when none does or it is not in the catalog.</summary>
    public IReadOnlyList<PackageReference> UsedBy(string packagePath) =>
        _ids.TryGetValue(packagePath, out var id) ? _usedBy[id].Select(i => new PackageReference(_paths[i], _classes[i])).ToList() : [];

    /// <summary>The class of a package's main object as its header names it, or null when unknown.</summary>
    public string? ClassOf(string packagePath) => _ids.TryGetValue(packagePath, out var id) ? _classes[id] : null;
}
