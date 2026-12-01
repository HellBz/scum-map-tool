using ScumStudio.App.ViewModels;
using ScumStudio.Level.Editing;
using ScumStudio.Level.Export;
using ScumStudio.Modding.Catalog;
using ScumStudio.Modding.Tuning;
using ScumStudio.Tests.Modding;
using ScumStudio.Tests.Pak;

namespace ScumStudio.Tests.App;

/// <summary>
/// r41, Discord #feature-requests (2026-10-24): "I see still we missing scopes &amp; silencers menu for editing, we can only find
/// them at assets." The game's 109 attachments (<c>Items/Weapons/Attachments/&lt;Type&gt;/</c>) were 109 of the Items page's
/// 2,351 items, under its "Weapons" folder chip. They are now on the Weapons page under their own chip, and an edit or a clone of
/// one goes into the Weapons page's pak, also a clone made on the Items page before. No game files: a small loose game.
/// </summary>
public sealed class WeaponAttachmentsTests
{
    private const string Scope = "/Game/ConZ_Files/Items/Weapons/Attachments/Scope/WeaponScope_ACOG_01";
    private const string Coins = "/Game/ConZ_Files/Items/Equipment/Active_Items/Copper_Coins";
    private const string Rifle = "/Game/ConZ_Files/Items/Weapons/Ranged_Weapons/Weapon_AK47";

    [Fact]
    public async Task TheWeaponsPageListsTheAttachmentsUnderTheirOwnChip()
    {
        using var temp = new TempDirectory();
        foreach (var (package, leaf) in new[] { (Scope, "WeaponScope_ACOG_01"), (Coins, "Copper_Coins"), (Rifle, "Weapon_AK47") })
        {
            SyntheticGame.Write(temp.Path, package, SyntheticGame.Package(package, [], [leaf + "_C", "Default__" + leaf + "_C"]));
            SyntheticGame.Write(temp.Path, package + "_ES", SyntheticGame.Package(package + "_ES", [], [$"{package}.{leaf}_C", leaf + "_ES_C"]));
        }

        using var ctx = AppTestContext.Create();
        using var weapons = new WeaponsPageViewModel(ctx.Services);
        Assert.True(await weapons.OpenLooseFolderAsync(temp.Path));
        Assert.Equal(["All", "Weapons", "Attachments"], weapons.Filters.Select(f => f.Label));
        var scope = Assert.Single(weapons.AllItems, i => i.Asset.Kind == ModdableKind.Attachment);
        Assert.Equal((Scope, Scope + "_ES", "Attachment · Scope", "Icon.Weapon"), (scope.PackagePath, scope.Asset.EntitySetupPath, scope.Detail, scope.IconKey));
        weapons.SelectedFilter = weapons.Filters[2];
        Assert.Equal([scope], weapons.Items);

        Assert.True(await weapons.SelectAsync("WeaponScope_ACOG_01"));
        Assert.Equal(["Attachment", "Entity setup"], weapons.Parts.Select(p => p.Label));
        Assert.Equal("Gameplay values of the attachment", weapons.Parts[0].Description);
        Assert.Equal("#SpawnItem WeaponScope_ACOG_01", weapons.SpawnCommandText);
        weapons.CloneName = "WeaponScope_ACOG_Mod";
        Assert.Contains("#SpawnItem WeaponScope_ACOG_Mod", weapons.ClonePreview, StringComparison.Ordinal);

        // The Items page keeps every other item.
        using var items = new ItemsPageViewModel(ctx.Services);
        await items.LoadCompletion;
        Assert.Equal(["Copper_Coins"], items.AllItems.Select(i => i.Name));
    }

    [Fact]
    public void AnAttachmentsEditsAndClonesGoIntoTheWeaponsPak()
    {
        const string folder = "/Game/ConZ_Files/Items/Weapons/Attachments/Scope/";
        const string coinsClone = "/Game/ConZ_Files/Items/Equipment/Active_Items/Hedgehog_Coins";
        var state = new EditState();
        foreach (var op in new EditOp[]
                 {
                     new SetAssetValueOp(Scope, "WeaponeScopeItemComponent", "_zoomLevelSettings[0].Magnification", "Float", "2.666667", "4"),
                     new SetAssetValueOp(Scope + "_ES", "Default__WeaponScope_ACOG_01_ES_C", "Weight", "Float", "368", "200"),
                     new CloneAssetOp("attachment", Scope, folder + "ACOG_Mod", [new PackagePair(Scope, folder + "ACOG_Mod"), new PackagePair(Scope + "_ES", folder + "ACOG_Mod_ES")]),
                     new CloneAssetOp("item", Scope, folder + "ACOG_Old", [new PackagePair(Scope, folder + "ACOG_Old")]), // cloned on the Items page (3.6.0)
                     new SetAssetValueOp(folder + "ACOG_Mod_ES", "Default__ACOG_Mod_ES_C", "Weight", "Float", "368", "300"),
                     new CloneAssetOp("item", Coins, coinsClone, [new PackagePair(Coins, coinsClone)]),

                     // Prices of the game's attachments (a row names a class, not its folder) and of two items of the Items page.
                     Price("WeaponScope_ACOG_01_C"), Price("WeaponSuppressor_5_45x39_C"), Price("M70_Bayonet_C"), Price("MP5_Rail_Short_C"),
                     Price("BowSilencer_SlipOn_C"), Price("Copper_Coins_C"), Price("WeaponRack_Wood_C"),
                 })
        {
            state.Apply(op);
        }

        var weapons = ModuleExport.StateOf(state, ExportModule.Weapons);
        Assert.Equal([Scope, Scope + "_ES", folder + "ACOG_Mod_ES"], weapons.AssetValueOverrides.Where(v => v.Package != DataTableEdits.TradeableTable).Select(v => v.Package));
        Assert.Equal(["WeaponScope_ACOG_01_C", "WeaponSuppressor_5_45x39_C", "M70_Bayonet_C", "MP5_Rail_Short_C", "BowSilencer_SlipOn_C"], Rows(weapons));
        Assert.Equal([folder + "ACOG_Mod", folder + "ACOG_Old"], weapons.AssetClones.Select(c => c.NewPrimary));
        var items = ModuleExport.StateOf(state, ExportModule.Items);
        Assert.Equal([coinsClone], items.AssetClones.Select(c => c.NewPrimary));
        Assert.Equal(["Copper_Coins_C", "WeaponRack_Wood_C"], Rows(items));
    }

    private static SetAssetValueOp Price(string row) =>
        new(DataTableEdits.TradeableTable, "Table_TradeableDesc", $"Rows[{row}].BasePurchasePrice", "Int", "2200", "3000");

    /// <summary>The trader rows a page's part of the project changes.</summary>
    private static string[] Rows(EditState state) =>
        [.. state.AssetValueOverrides.Where(v => v.Package == DataTableEdits.TradeableTable).Select(v => v.Path[5..v.Path.IndexOf(']', StringComparison.Ordinal)])];
}
