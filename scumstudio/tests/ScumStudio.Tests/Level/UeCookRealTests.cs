using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Objects.UObject;
using ScumStudio.Assets.Catalog;
using ScumStudio.Formats.Packages;
using ScumStudio.Level.Export;
using ScumStudio.Level.Import;
using ScumStudio.Level.Projects;
using ScumStudio.Modding.Catalog;
using ScumStudio.Modding.Cloning;
using ScumStudio.Modding.Crafting;
using ScumStudio.Pak;
using Xunit.Abstractions;

namespace ScumStudio.Tests.Level;

/// <summary>
/// Imported models drawn with the engine's grey checker (Discord #general, 2026-10-23: a placed painting whose pak has its
/// textures; 2026-10-31: "the cube isn't being added with textures"), on the real game files: a built base element is drawn
/// through instanced meshes and the game sets its own element materials up for that; the check of a cooked import refuses a
/// material without that usage, the Craftables export names one imported before 3.7.0 (client and server), and the texture
/// check names a material without a texture. The imports are stand-ins (game packages copied to an import's path): Unreal
/// Engine is not installed here.
/// </summary>
public sealed class UeCookRealTests(ITestOutputHelper output)
{
    private const string Table = "/Game/ConZ_Files/Models/Objects/Indoor/Armory/Table/SM_Table_01";
    private const string BaseMaster = "/Game/ConZ_Files/Models/Objects/Outdoor/Base_Building_Elements/Modular/Materials/New/M_BB_Master_new";
    private const string FurnitureMaster = "/Game/ConZ_Files/Models/Objects/Outdoor/Base_Building_Elements/Modular/Materials/New/M_BB_Furniture_Master";
    private const string Opaque = "/Game/ConZ_Files/Materials/M_OpaqueMaster_MainShader";
    private const string Boiling = "/Game/ConZ_Files/Materials/Boiling/M_BoilingLiquid"; // the game's, without the usage

    /// <summary>
    /// The base's actor <c>BP_ConZBaseElement</c> holds the instanced mesh components the built elements are drawn with
    /// (<c>_hismComponent</c>, <c>MeshMap</c>; native <c>AConZBaseElement._elementClassMap</c> in the SDK), and the base materials
    /// of the game's own element meshes carry <c>bUsedWithInstancedStaticMeshes</c>: the usage an import's materials lacked. So
    /// do all materials of the furniture template an imported model is built as (<c>BP_Chair_Improvised_Wood</c>).
    /// </summary>
    [PaksFact]
    public void BuiltElementsAreDrawnInstancedAndTheGameSetsItsElementMaterialsUpForIt()
    {
        using var catalog = Open(RealPaks.Folder!);
        var actor = catalog.PackageFiles.Single(p => p.EndsWith("/BP_ConZBaseElement.uasset", StringComparison.OrdinalIgnoreCase));
        var cooked = ModdableAssets.ReadPackage(catalog, "/Game/" + actor["SCUM/Content/".Length..^".uasset".Length]);
        Assert.Contains(cooked.Imports, i => cooked.ResolveName(i.ObjectName) == "HierarchicalInstancedStaticMeshComponent");

        const string root = "SCUM/Content/ConZ_Files/BaseBuilding/BaseElements/";
        var bases = new Dictionary<string, (bool Instanced, string Element)>(StringComparer.OrdinalIgnoreCase);
        var elements = catalog.PackageFiles.Where(p => p.StartsWith(root, StringComparison.OrdinalIgnoreCase) && Path.GetFileName(p).StartsWith("BP_", StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var element in elements)
        {
            var package = "/Game/" + element["SCUM/Content/".Length..^".uasset".Length];
            string? mesh;
            try
            {
                mesh = CraftablesPlanner.MeshOf(catalog, package);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException)
            {
                continue;
            }

            foreach (var slot in (mesh is null ? null : catalog.LoadFirstExport<UStaticMesh>(mesh))?.StaticMaterials ?? [])
            {
                if (BaseOf(slot.MaterialInterface?.Load()) is { } parent)
                {
                    bases.TryAdd(parent.GetPathName(), (parent.GetOrDefault<bool>("bUsedWithInstancedStaticMeshes"), Path.GetFileNameWithoutExtension(element)));
                }
            }
        }

        // The furniture template the Craftables export clones for an imported model (the painting of the report) is a
        // data-only element: the base draws its StaticMesh through that instanced mesh, and every material of it is set up so.
        var chairMesh = CraftablesPlanner.MeshOf(catalog, "/Game/ConZ_Files/BaseBuilding/BaseElements/BP_Chair_Improvised_Wood");
        var chair = (chairMesh is null ? null : catalog.LoadFirstExport<UStaticMesh>(chairMesh))?.StaticMaterials?.Select(s => BaseOf(s.MaterialInterface?.Load())).ToList();
        output.WriteLine($"furniture template {chairMesh}: {string.Join(", ", (chair ?? []).Select(m => m?.Name + " " + m?.GetOrDefault<bool>("bUsedWithInstancedStaticMeshes")))}");
        Assert.NotEmpty(chair ?? []);
        Assert.All(chair!, m => Assert.True(m?.GetOrDefault<bool>("bUsedWithInstancedStaticMeshes") == true, m?.GetPathName()));

        var flagged = bases.Count(b => b.Value.Instanced);
        output.WriteLine($"{elements.Count} element packages, {bases.Count} base materials, {flagged} set up for instanced meshes; without:");
        foreach (var (path, (_, element)) in bases.Where(b => !b.Value.Instanced))
        {
            output.WriteLine($"  {path} (first seen on {element})");
        }

        Assert.True(elements.Count > 200, $"{elements.Count} element packages");
        Assert.True(flagged >= bases.Count * 0.8, $"{flagged} of {bases.Count}");
        static string Key(string package) => "SCUM/Content/" + package["/Game/".Length..] + "." + package[(package.LastIndexOf('/') + 1)..];
        Assert.True(bases[Key(BaseMaster)].Instanced);
        Assert.True(bases[Key(FurnitureMaster)].Instanced);
    }

    /// <summary>
    /// A cooked import whose material is set up for instanced meshes passes the check; one without the usage (the game's
    /// boiling-liquid material at an import's path) fails it by name, and the studio's property reader agrees with CUE4Parse.
    /// The texture check names a material that imports no texture and not one that does.
    /// </summary>
    [PaksFact]
    public void TheCheckOfACookedImportRefusesAMaterialTheGameWouldDrawGrey()
    {
        using var catalog = Open(RealPaks.Folder!);
        using var temp = new LevelTempDirectory();
        var folder = temp.Combine("imports", "SS_T");
        StandIn(catalog, folder, Table, "SS_T", "SM_SS_T");
        StandIn(catalog, folder, BaseMaster, "SS_T", "M_Painting");
        Assert.Empty(UeCook.Verify(folder, "SS_T", catalog.PackageExists));
        Assert.Empty(UeCook.UninstancedMaterials(folder, "SS_T"));
        Assert.False(catalog.LoadFirstExport<UMaterial>(Boiling)!.GetOrDefault<bool>("bUsedWithInstancedStaticMeshes"));

        StandIn(catalog, folder, Boiling, "SS_T", "M_Back");
        var problems = UeCook.Verify(folder, "SS_T", catalog.PackageExists);
        output.WriteLine(string.Join(Environment.NewLine, problems));
        Assert.Equal(["/Game/ScumStudio/Imports/SS_T/M_Back is not set up for instanced meshes (bUsedWithInstancedStaticMeshes): the game would draw it with its grey checker."], problems);
        Assert.Equal(["/Game/ScumStudio/Imports/SS_T/M_Back"], UeCook.UninstancedMaterials(folder, "SS_T"));

        // The texture check: a game material that imports textures is not named, one that imports none is.
        var textured = new[] { Opaque, BaseMaster, FurnitureMaster }.FirstOrDefault(m => Textured(catalog, m));
        var untextured = new[] { "/Game/ConZ_Files/Materials/BasicShape/M_BasicShape", Boiling, "/Game/ConZ_Files/Materials/Glass/M_Glass_MainShader" }
            .FirstOrDefault(m => !Textured(catalog, m));
        output.WriteLine($"textured stand-in: {textured}, untextured stand-in: {untextured}");
        Assert.True(textured is not null && untextured is not null, "no sample material");
        StandIn(catalog, folder, textured!, "SS_T", "M_Textured");
        StandIn(catalog, folder, untextured!, "SS_T", "M_Flat");
        var (flat, defaultMaterial) = UeCook.TextureCheck(folder, "SS_T");
        Assert.Contains("M_Flat", flat);
        Assert.DoesNotContain("M_Textured", flat);
        Assert.False(defaultMaterial); // the table's slots have the game's materials
    }

    /// <summary>
    /// The Craftables export of a model imported before 3.7.0 (its material without the usage) says the built piece will be
    /// grey and to import it again, and still ships the model; with the usage set there is no such warning. Client and server.
    /// </summary>
    [PaksFact]
    public async Task TheCraftablesExportNamesAModelThatWouldBeDrawnGreyInBothRoles()
    {
        using var client = Open(RealPaks.Folder!);
        await ExportAsync(client, client, ProjectSourceRole.Client);
        if (Environment.GetEnvironmentVariable("SCUM_SERVER_PAKS") is { Length: > 0 } server && Directory.Exists(server))
        {
            using var dedicated = Open(server);
            await ExportAsync(client, dedicated, ProjectSourceRole.Server);
        }
        else
        {
            output.WriteLine("SCUM_SERVER_PAKS not set: the server role was not checked.");
        }
    }

    /// <summary>The stand-ins come from the client's files (an import is one client cook, shipped in both roles), each material with its textures; the export runs on <paramref name="catalog"/>.</summary>
    private async Task ExportAsync(AssetCatalog client, AssetCatalog catalog, ProjectSourceRole role)
    {
        using var temp = new LevelTempDirectory();
        var project = temp.Combine("project");
        Craftable Model(string token, string material)
        {
            var folder = Path.Combine(project, UeCook.ImportsFolder, token);
            StandIn(client, folder, Table, token, "SM_" + token);
            StandIn(client, folder, material, token, "M_Frame", own: true);
            return new Craftable { Name = token[3..].Replace('_', ' '), Source = Path.Combine(project, token[3..] + ".fbx"), Mesh = $"{UeCook.ImportsRoot}/{token}/SM_{token}", Imported = UeCook.ImportsFolder + "/" + token, SizeMeters = 1.6f };
        }

        var old = Model("SS_Old_Painting", Boiling);
        var fresh = Model("SS_New_Painting", BaseMaster);
        var result = await CraftablesExporter.ExportAsync(new CraftablesFile { ProjectDirectory = project, Items = [old, fresh] }, "GreyMod", catalog,
            new ExportOptions { OutputDirectory = temp.Combine("out") }, role);
        Assert.NotNull(result);
        output.WriteLine($"{role}: " + string.Join(" | ", result!.Warnings));
        Assert.Contains(result.Warnings, w => w.StartsWith("Old Painting: the materials of its imported model (M_Frame) are not set up for instanced meshes", StringComparison.Ordinal)
            && w.EndsWith("Import its 3D file again with Import 3D model (that adds a new craftable) and remove this one.", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Warnings, w => w.StartsWith("New Painting", StringComparison.Ordinal) && w.Contains("instanced", StringComparison.Ordinal));
        // Read back from the written pak: each model ships, and its material as it was cooked (the old one still without the usage).
        using var pak = AssetCatalog.OpenPaks(result.PakPath!);
        foreach (var (token, instanced) in new[] { ("SS_Old_Painting", false), ("SS_New_Painting", true) })
        {
            Assert.True(pak.PackageExists($"{UeCook.ImportsRoot}/{token}/SM_{token}"), token);
            var frame = pak.LoadFirstExport<UMaterial>($"{UeCook.ImportsRoot}/{token}/M_Frame");
            output.WriteLine($"{role} pak: {frame?.GetPathName()} bUsedWithInstancedStaticMeshes={frame?.GetOrDefault<bool>("bUsedWithInstancedStaticMeshes")}");
            Assert.NotNull(frame);
            Assert.Equal(instanced, frame!.GetOrDefault<bool>("bUsedWithInstancedStaticMeshes"));
        }
    }

    private static AssetCatalog Open(string paks) => AssetCatalog.OpenPaks(paks, new AssetCatalogOptions { AesKey = AesKeyText.FromEnvironmentOrStore() });

    /// <summary>The base material (end of the parent chain) of <paramref name="material"/>, or null.</summary>
    private static UMaterial? BaseOf(UObject? material)
    {
        for (var depth = 0; material is UMaterialInstance && depth < 16; depth++)
        {
            material = material.GetOrDefault<FPackageIndex?>("Parent")?.Load();
        }

        return material as UMaterial;
    }

    /// <summary>
    /// The game's <paramref name="source"/> as <c>imports/&lt;token&gt;</c>'s <paramref name="name"/> (cloned to that path, as
    /// Unreal would cook it). With <paramref name="own"/>, every /Game package it needs (a material's textures) comes along into
    /// that folder under its own name, as in a real import: a dedicated server lacks some of the game's textures (T_Bubbles).
    /// </summary>
    private static void StandIn(AssetCatalog catalog, string folder, string source, string token, string name, bool own = false)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [source] = $"{UeCook.ImportsRoot}/{token}/{name}" };
        var queue = new Queue<string>();
        if (own)
        {
            queue.Enqueue(source);
        }

        while (queue.TryDequeue(out var next))
        {
            var cooked = ModdableAssets.ReadPackage(catalog, next);
            foreach (var needed in cooked.Imports.Where(i => i.OuterIndex == 0).Select(i => cooked.ResolveName(i.ObjectName)).Where(n => n.StartsWith("/Game/", StringComparison.Ordinal)))
            {
                if (map.TryAdd(needed, $"{UeCook.ImportsRoot}/{token}/{needed[(needed.LastIndexOf('/') + 1)..]}"))
                {
                    queue.Enqueue(needed);
                }
            }
        }

        var packages = new PackageMap(map);
        foreach (var (old, target) in map)
        {
            Assert.True(catalog.TryGetPackageFile(old, out var file), old);
            var (uasset, uexp, ubulk) = ProjectExporter.ReadPackageFiles(catalog, file);
            var clone = PackageCloner.Clone(CookedPackage.Parse(uasset, uexp, ubulk, old), old, packages);
            var stem = Path.Combine([folder, "SCUM", "Content", .. target["/Game/".Length..].Split('/')]);
            Directory.CreateDirectory(Path.GetDirectoryName(stem)!);
            clone.Bytes.WriteAsync(stem, ".uasset").GetAwaiter().GetResult();
            if (clone.UBulk is not null)
            {
                File.WriteAllBytes(stem + ".ubulk", clone.UBulk);
            }
        }
    }

    private static bool Textured(AssetCatalog catalog, string material)
    {
        var cooked = ModdableAssets.ReadPackage(catalog, material);
        return cooked.Imports.Any(i => cooked.ResolveName(i.ClassName).StartsWith("Texture", StringComparison.Ordinal));
    }
}
