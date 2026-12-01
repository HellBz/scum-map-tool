using ScumStudio.Assets.Catalog;
using ScumStudio.Formats;
using ScumStudio.Formats.IO;
using ScumStudio.Formats.Packages;
using ScumStudio.Tests.Formats;
using ScumStudio.Tests.Modding;
using ScumStudio.Tests.Pak;

namespace ScumStudio.Tests.Assets;

/// <summary>
/// "Show the files related/connect to an item" (Discord #general, 2026-10-30): what a package imports and which packages
/// import it, from the package headers (SCUM's AssetRegistry.bin has no dependency data). No game files: a small loose game.
/// </summary>
public sealed class PackageReferencesTests
{
    internal const string Gun = "/Game/T/Weapon_Gun";
    internal const string Gun2 = "/Game/T/Weapon_Gun2";
    internal const string Mesh = "/Game/T/SK_Gun";
    internal const string Anim = "/Game/T/Gun_Fire_Montage";

    /// <summary>Two weapons on one mesh, the first with an animation, and an import of a package the game files do not have.</summary>
    internal static void WriteGame(string root)
    {
        SyntheticGame.Write(root, Gun, SyntheticGame.Package(Gun, [Mesh, Anim, "/Game/T/Not_There"]));
        SyntheticGame.Write(root, Gun2, SyntheticGame.Package(Gun2, [Mesh]));
        SyntheticGame.Write(root, Mesh, SyntheticGame.Package(Mesh));
        SyntheticGame.Write(root, Anim, SyntheticGame.Package(Anim));
    }

    [Fact]
    public void UsesAreTheImportsAndUsedByIsReadOnceFromEveryHeader()
    {
        using var temp = new TempDirectory();
        WriteGame(temp.Path);
        using var catalog = AssetCatalog.OpenLoose(temp.Path);

        // The /Script modules and the missing package are left out.
        Assert.Equal([Mesh, Anim], catalog.GetImportedPackages(Gun).Select(r => r.PackagePath));
        Assert.Empty(catalog.GetImportedPackages(Mesh));
        Assert.Empty(catalog.GetImportedPackages("/Game/T/Not_There"));

        Assert.Null(catalog.References);
        var reported = new List<int>();
        var references = catalog.BuildReferences(new Progress(n => { lock (reported) { reported.Add(n); } }));
        Assert.Equal(4, references.Count);
        Assert.Equal(3, references.ImportCount);
        Assert.Equal([Gun, Gun2], references.UsedBy(Mesh).Select(r => r.PackagePath).Order(StringComparer.Ordinal));
        Assert.Equal([Gun], references.UsedBy(Anim).Select(r => r.PackagePath));
        Assert.All(references.UsedBy(Mesh), r => Assert.Equal("Blueprint", r.ClassName));
        Assert.Empty(references.UsedBy(Gun));
        Assert.Empty(references.UsedBy("/Game/T/Not_There"));
        Assert.Equal(4, reported[^1]);
        Assert.Same(references, catalog.BuildReferences()); // once per catalog
        Assert.Same(references, catalog.References);
    }

    [Fact]
    public void ACatalogClosedWhileItsReferencesAreReadCancelsTheRead()
    {
        // The workspace closes the catalog on a reload: the Assets page then shows no error toast, and nothing is kept.
        using var temp = new TempDirectory();
        WriteGame(temp.Path);
        using var catalog = AssetCatalog.OpenLoose(temp.Path);
        Assert.Throws<OperationCanceledException>(() => catalog.BuildReferences(new Progress(_ => catalog.Dispose())));
        Assert.Null(catalog.References);
    }

    /// <summary>
    /// A cooked Blueprint has no export named like its package and often starts with a function (SCUM's ZIL BP_131_006:
    /// <c>UserConstructionScript</c>): its class is its <c>_C</c> export's, not the function's.
    /// </summary>
    [Fact]
    public void ABlueprintsMainClassIsItsGeneratedClass()
    {
        using var temp = new TempDirectory();
        const string path = "/Game/T/BP_Truck";
        SyntheticGame.Write(temp.Path, path, BlueprintStartingWithAFunction(path));
        using var catalog = AssetCatalog.OpenLoose(temp.Path);

        Assert.Equal("Function", catalog.GetExports(path)[0].ClassName);
        Assert.Equal("BlueprintGeneratedClass", catalog.GetMainClassName(path));
        Assert.Equal("BlueprintGeneratedClass", catalog.BuildIndex().Find(path)!.ClassName);
    }

    private static PackageBytes BlueprintStartingWithAFunction(string path)
    {
        List<string> names = ["/Script/CoreUObject", "/Script/Engine", "Package", "Class", "Function", "BlueprintGeneratedClass", "None", path, "UserConstructionScript", "BP_Truck_C"];
        FNameRef N(string n) => new(names.IndexOf(n));
        var payload = new ByteWriter();
        payload.FName(N("None"));
        payload.I32(0);
        return PackageWriter.Build(new PackageBuildInput
        {
            Summary = SyntheticPackage.DefaultSummary(),
            Names = names,
            Imports =
            [
                new ImportEntry(N("/Script/CoreUObject"), N("Package"), 0, N("/Script/CoreUObject")),
                new ImportEntry(N("/Script/CoreUObject"), N("Package"), 0, N("/Script/Engine")),
                new ImportEntry(N("/Script/CoreUObject"), N("Class"), -1, N("Function")),
                new ImportEntry(N("/Script/CoreUObject"), N("Class"), -2, N("BlueprintGeneratedClass")),
            ],
            Exports =
            [
                new ExportEntry { ClassIndex = -3, OuterIndex = 2, ObjectName = N("UserConstructionScript"), FirstExportDependency = -1 },
                new ExportEntry { ClassIndex = -4, ObjectName = N("BP_Truck_C"), ObjectFlags = 0x1, FirstExportDependency = -1 },
            ],
            ExportData = [payload.ToArray(), payload.ToArray()],
            PreloadDependencies = [],
        });
    }

    private sealed class Progress(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }
}
