using System.Diagnostics;
using System.Numerics;
using ScumStudio.App.ViewModels;
using ScumStudio.Core.Abstractions;
using ScumStudio.Core.Mathematics;
using ScumStudio.Pak;
using ScumStudio.Tests.Assets;
using Xunit.Abstractions;

namespace ScumStudio.Tests.App;

/// <summary>
/// The Assets page on the real game files (<c>SCUM_PAKS</c>), as a user drives it. Discord #bug-reports, 2026-10-23: "so that
/// it could be transferred in assembled form to a 3D editor" (BP_131_006, "Export glTF" greyed). Discord #general,
/// 2026-10-30: "show the files related/connect to an item want to change".
/// </summary>
public sealed class AssetsRelatedRealTests(ITestOutputHelper output)
{
    private const string Zil = "/Game/ConZ_Files/Models/Vehicles/Zil_Truck/ZIL131/BP_131_006";
    private const string Ak = "/Game/ConZ_Files/Items/Weapons/Ranged_Weapons/Weapon_AK47";
    private const string AkMesh = "/Game/ConZ_Files/Models/Weapons/Ranged_Weapons/Automatic_Rifles/AK47/Animations/SK_AK47";
    private const string M1911 = "/Game/ConZ_Files/Items/Weapons/Ranged_Weapons/Weapon_M1911";

    [PaksFact]
    public async Task TheZilBlueprintExportsAsTheAssembledModelThePreviewShows()
    {
        using var ctx = AppTestContext.Create();
        using var page = await OpenAsync(ctx);
        var details = await SelectAsync(page, Zil);
        Assert.Equal(16, details.Preview!.Parts.Count);
        Assert.True(details.CanExportGltf);
        Assert.Null(details.GltfNote);

        var path = ctx.Combine("export", "BP_131_006.gltf");
        Assert.True(await page.ExportGltfToAsync(path));
        Assert.Contains(ctx.Services.Notifications.Toasts, t => t.Title == "Model exported" && t.Message.StartsWith("16 parts: BP_131_006.gltf, BP_131_006.bin", StringComparison.Ordinal));
        var gltf = GltfReader.Load(path);
        foreach (var node in gltf.Nodes)
        {
            output.WriteLine($"{node.Name} | mesh {node.Mesh} | T {node.Translation} R {node.Rotation} S {node.Scale}");
        }

        // A node per part, named by mesh, material and component; repeated meshes (4 + 3 wheels, 3 axles, 2 tanks) written once.
        Assert.Equal(16, gltf.Nodes.Count);
        Assert.Equal(8, gltf.MeshPrimitives.Count);
        Assert.Contains(gltf.Nodes, n => n.Name == "SM_131_Chassis_01 / M_131_Body_02 (StaticMesh)");
        Assert.Equal(4, gltf.Nodes.Count(n => n.Name.StartsWith("SM_131F_Wheels_01a / M_131F_Wheels_01 (InstancedStaticMesh", StringComparison.Ordinal)));
        Assert.Contains(gltf.Nodes, n => n.Name.EndsWith(" #4)", StringComparison.Ordinal));
        Assert.Equal(["M_131F_Wheels_01", "M_131_Body_02", "M_131_Glass", "M_131_Trailer_02"], gltf.MaterialNames.Order(StringComparer.Ordinal));

        // The export is where the preview draws it: every vertex of every part, placed by its transform, to 1 mm.
        var exported = Bounds(gltf.Nodes.SelectMany(gltf.WorldPositions));
        var preview = Bounds(details.Preview.Parts.SelectMany(p => Enumerable.Range(0, p.Mesh.VertexCount)
            .Select(i => UeToGl.Point(p.Transform.TransformPosition(new FVector(p.Mesh.Positions[i * 3], p.Mesh.Positions[(i * 3) + 1], p.Mesh.Positions[(i * 3) + 2])), 0.01f))));
        output.WriteLine($"exported {exported.Min} .. {exported.Max}, preview parts {preview.Min} .. {preview.Max}");
        Assert.True(Vector3.Distance(exported.Min, preview.Min) < 0.001f && Vector3.Distance(exported.Max, preview.Max) < 0.001f);

        // The size the preview shows (its parts' boxes, length x width x height = UE X, Y, Z = glTF X, Z, Y): 2.60 x 7.28 x 3.20 m.
        var boxes = Bounds(gltf.Nodes.SelectMany(n => Corners(gltf, n)));
        var size = boxes.Max - boxes.Min;
        var exact = exported.Max - exported.Min;
        output.WriteLine($"size by part boxes {size.X:0.000} x {size.Z:0.000} x {size.Y:0.000} m, by vertices {exact.X:0.000} x {exact.Z:0.000} x {exact.Y:0.000} m");
        Assert.True(Math.Abs(size.X - 2.60f) < 0.01f && Math.Abs(size.Z - 7.28f) < 0.01f && Math.Abs(size.Y - 3.20f) < 0.01f, $"{size}");

        // All files (the package's own header): a cooked Blueprint's class is its generated class, not its first export (a function).
        page.IsObjectsView = false;
        var file = await SelectAsync(page, Zil);
        Assert.Equal("BlueprintGeneratedClass", file.ClassName);
        Assert.True(file.CanExportGltf);
    }

    [PaksFact]
    public async Task TheAkListsItsMeshAndAnimationsAndItsMeshListsTheAk()
    {
        using var ctx = AppTestContext.Create();
        using var page = await OpenAsync(ctx);
        var ak = await SelectAsync(page, Ak);
        output.WriteLine($"{ak.UsesTitle}: " + string.Join(", ", ak.Uses.GroupBy(r => r.Reference.ClassName).Select(g => $"{g.Key} {g.Count()}")));
        var mesh = Assert.Single(ak.Uses, r => r.PackagePath == AkMesh);
        Assert.Equal("SkeletalMesh", mesh.Reference.ClassName);
        Assert.Contains(ak.Uses, r => r.Name == "AK47_Fire_Montage" && r.Reference.ClassName == "AnimMontage");
        Assert.Contains(ak.Uses, r => r.Reference.ClassName == "AnimSequence");
        Assert.Contains(ak.Uses, r => r.Reference.ClassName == "AkAudioEvent");
        Assert.Contains(ak.Uses, r => r.Name == "WeaponDesc_Table");

        var watch = Stopwatch.StartNew();
        await ak.UsedByCompletion;
        var references = ctx.Services.Workspace.Catalog!.References!;
        output.WriteLine($"references: {references.Count:N0} packages, {references.ImportCount:N0} imports, {watch.Elapsed.TotalSeconds:0.0} s; {ak.UsedByTitle}: {string.Join(", ", ak.UsedBy.Select(r => r.Name))}");
        Assert.True(references.Count > 100_000);

        // Its mesh, from its Uses list: used by the AK.
        page.OpenRelatedCommand.Execute(mesh);
        await page.DetailsCompletion;
        var sk = page.Details!;
        Assert.Equal(AkMesh, sk.PackagePath);
        Assert.Equal("SkeletalMesh", sk.ClassName);
        await sk.UsedByCompletion;
        output.WriteLine($"{sk.UsedByTitle}: {string.Join(", ", sk.UsedBy.Select(r => r.Name + " (" + r.Reference.ClassName + ")"))}");
        Assert.Contains(sk.UsedBy, r => r.PackagePath == Ak && r.Reference.ClassName == "BlueprintGeneratedClass");

        // The same through the search.
        await page.SearchAsync("uses:SK_AK47");
        Assert.Contains(page.Items, i => i.Entry.PackagePath == Ak);
        await page.SearchAsync("usedby:Weapon_AK47 class:SkeletalMesh");
        Assert.Contains(page.Items, i => i.Entry.PackagePath == AkMesh);

        // The M1911: its mesh and its fire montage.
        var pistol = await SelectAsync(page, M1911);
        Assert.Contains(pistol.Uses, r => r.Name == "SK_M1911" && r.Reference.ClassName == "SkeletalMesh");
        Assert.Contains(pistol.Uses, r => r.Name == "Pistol_M1911_Fire_Montage" && r.Reference.ClassName == "AnimMontage");
    }

    private static async Task<AssetsPageViewModel> OpenAsync(AppTestContext ctx)
    {
        ctx.Services.Keys.Set(AesKeyText.FromEnvironmentOrStore()!);
        ctx.Services.UpdateSettings(s => s with { GamePaksFolder = RealPaks.Folder! });
        await ctx.Services.Workspace.ConnectAsync(ProgressSink.Null);
        var page = new AssetsPageViewModel(ctx.Services);
        await page.LoadCompletion;
        return page;
    }

    /// <summary>Searches the package by name in the current view, selects it and waits for its details and preview.</summary>
    private static async Task<AssetDetailsViewModel> SelectAsync(AssetsPageViewModel page, string packagePath)
    {
        await page.SearchAsync(packagePath[(packagePath.LastIndexOf('/') + 1)..]);
        page.SelectedItem = Assert.Single(page.Items, i => i.Entry.PackagePath == packagePath);
        await page.DetailsCompletion;
        return page.Details!;
    }

    private static (Vector3 Min, Vector3 Max) Bounds(IEnumerable<Vector3> points) =>
        points.Aggregate((Min: new Vector3(float.MaxValue), Max: new Vector3(float.MinValue)), (b, p) => (Vector3.Min(b.Min, p), Vector3.Max(b.Max, p)));

    /// <summary>The corners of a node's mesh box placed by the node (how the preview measures a model).</summary>
    private static IEnumerable<Vector3> Corners(GltfReader gltf, GltfReader.Node node)
    {
        var (min, max) = gltf.AccessorBounds(gltf.MeshPrimitives[node.Mesh][0].Position);
        for (var i = 0; i < 8; i++)
        {
            yield return Vector3.Transform(new Vector3((i & 1) == 0 ? min.X : max.X, (i & 2) == 0 ? min.Y : max.Y, (i & 4) == 0 ? min.Z : max.Z), node.Matrix);
        }
    }
}
