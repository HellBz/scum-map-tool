using ScumStudio.App.ViewModels;
using ScumStudio.Tests.Assets;
using ScumStudio.Tests.Pak;
using static ScumStudio.Tests.Assets.PackageReferencesTests;

namespace ScumStudio.Tests.App;

/// <summary>
/// The Assets page's Uses / Used by lists and the <c>uses:</c> / <c>usedby:</c> search (Discord #general, 2026-10-30: "show
/// the files related/connect to an item"), driven like a user: select, read the lists, click a row, list them all. No game
/// files: the small loose game of <see cref="PackageReferencesTests"/>.
/// </summary>
public sealed class AssetsRelatedTests
{
    [Fact]
    public async Task TheDetailsListWhatAPackageUsesAndWhatUsesItAndARowSelectsThatPackage()
    {
        using var temp = new TempDirectory();
        WriteGame(temp.Path);
        using var ctx = AppTestContext.Create();
        using var page = new AssetsPageViewModel(ctx.Services);
        Assert.True(await page.OpenLooseFolderAsync(temp.Path));

        await page.SearchAsync("Weapon_Gun");
        page.SelectedItem = page.Items.Single(i => i.Entry.PackagePath == Gun);
        await page.DetailsCompletion;
        var gun = page.Details!;
        Assert.Equal("USES (2)", gun.UsesTitle);
        Assert.Equal([Anim, Mesh], gun.Uses.Select(r => r.PackagePath).Order(StringComparer.Ordinal));
        Assert.Null(gun.UsesNote);
        await gun.UsedByCompletion;
        Assert.False(gun.IsUsedByLoading);
        Assert.Equal("USED BY (0)", gun.UsedByTitle);
        Assert.Equal("No package of the game files imports it.", gun.UsedByNote);

        // A Blueprint that draws no mesh: nothing to export, and the page says why.
        Assert.False(gun.CanExportGltf);
        Assert.Contains("Weapon_Gun draws no mesh", gun.GltfNote, StringComparison.Ordinal);

        // A click on a row selects that package (it is not in the list, which stays as it was).
        var listed = page.Items;
        page.OpenRelatedCommand.Execute(gun.Uses.Single(r => r.PackagePath == Mesh));
        Assert.Equal(Mesh, page.SelectedItem!.Entry.PackagePath);
        Assert.Same(listed, page.Items);
        await page.DetailsCompletion;
        var mesh = page.Details!;
        Assert.Equal("USES (0)", mesh.UsesTitle);
        Assert.Equal("It imports no other package of the game files.", mesh.UsesNote);
        await mesh.UsedByCompletion;
        Assert.Equal("USED BY (2)", mesh.UsedByTitle);
        Assert.Equal([Gun, Gun2], mesh.UsedBy.Select(r => r.PackagePath));
        Assert.Equal("Blueprint · /Game/T", mesh.UsedBy[0].Caption);

        // Back to the weapon from its mesh's Used by: the row that the list shows is selected, not a copy.
        await page.SearchAsync("Gun");
        page.OpenRelatedCommand.Execute(mesh.UsedBy.Single(r => r.PackagePath == Gun2));
        Assert.Same(page.Items.Single(i => i.Entry.PackagePath == Gun2), page.SelectedItem);
        Assert.True(page.SelectedItem!.IsSelected);
    }

    [Fact]
    public async Task UsesAndUsedBySearchesListTheRelatedPackages()
    {
        using var temp = new TempDirectory();
        WriteGame(temp.Path);
        using var ctx = AppTestContext.Create();
        using var page = new AssetsPageViewModel(ctx.Services);
        Assert.True(await page.OpenLooseFolderAsync(temp.Path));

        Assert.Equal([Gun, Gun2], await Listed(page, "uses:SK_Gun"));
        Assert.Equal([Gun], await Listed(page, "uses:" + Anim));
        Assert.Equal([Anim, Mesh], await Listed(page, "usedby:Weapon_Gun"));
        Assert.Equal([Gun2], await Listed(page, "uses:sk_gun Gun2")); // names are case-insensitive, words narrow
        Assert.Equal([Mesh], await Listed(page, "usedby:Weapon_Gun usedby:Weapon_Gun2")); // every token must hold
        Assert.Empty(await Listed(page, "uses:Weapon_Gun"));
        Assert.Contains("No packages match", page.ResultText, StringComparison.Ordinal);
        Assert.Empty(await Listed(page, "uses:Nothing_Like_It"));

        // List in the details pane is the same search for the selected package.
        await page.SearchAsync("SK_Gun");
        page.SelectedItem = page.Items.Single();
        page.ListRelatedCommand.Execute("uses");
        Assert.Equal("uses:" + Mesh, page.SearchText);
        await page.SearchAsync(page.SearchText);
        Assert.Equal([Gun, Gun2], page.Items.Select(i => i.Entry.PackagePath).Order(StringComparer.Ordinal));
        Assert.Equal("2 matches", page.ResultText);
    }

    [Fact]
    public void TheRelatedTokensAreNoWordsOfTheFilter()
    {
        Assert.Equal([(false, "SK_Gun"), (true, "/Game/T/Weapon_Gun")], AssetsPageViewModel.RelatedTokens("uses:SK_Gun rifle usedby:/Game/T/Weapon_Gun class:X uses:"));
        var entries = new[] { Entry(Gun), Entry(Gun2), Entry(Mesh) };
        var (matches, total) = AssetsPageViewModel.Filter(entries, "uses:SK_Gun Weapon", 10);
        Assert.Equal(2, total);
        Assert.Equal([Gun, Gun2], matches.Select(m => m.PackagePath));
        Assert.Equal(3, AssetsPageViewModel.Filter(entries, "usedby:Weapon_Gun", 10).Total);

        static ScumStudio.Assets.Catalog.PackageEntry Entry(string path) => new("SCUM/Content" + path[5..] + ".uasset", path, "Blueprint");
    }

    private static async Task<IReadOnlyList<string>> Listed(AssetsPageViewModel page, string search)
    {
        await page.SearchAsync(search);
        return page.Items.Select(i => i.Entry.PackagePath).Order(StringComparer.Ordinal).ToList();
    }
}
