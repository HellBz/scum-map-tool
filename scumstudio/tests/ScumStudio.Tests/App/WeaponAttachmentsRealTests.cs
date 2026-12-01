using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Engine;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Core.i18N;
using ScumStudio.App.Localization;
using ScumStudio.App.Services;
using ScumStudio.App.ViewModels;
using ScumStudio.Assets.Catalog;
using ScumStudio.Core.Abstractions;
using ScumStudio.Level.Editing;
using ScumStudio.Level.Export;
using ScumStudio.Level.Projects;
using ScumStudio.Modding;
using ScumStudio.Modding.Catalog;
using ScumStudio.Modding.Registry;
using ScumStudio.Modding.Tuning;
using ScumStudio.Pak;
using Xunit.Abstractions;

namespace ScumStudio.Tests.App;

/// <summary>
/// r41, Discord #feature-requests (2026-10-24): "I see still we missing scopes &amp; silencers menu for editing, we can only find
/// them at assets." On the real game files (<c>SCUM_PAKS</c>, and <c>SCUM_SERVER_PAKS</c> for the server's cook) the Weapons page
/// lists the game's attachments under their own chip with what they do as their key values, each with a tip: a suppressor's
/// shot noise and wear per shot, a scope's zoom levels, the mount type it fits by (read-only). A suppressor and a scope are
/// changed, the scope is cloned with a zoom and a price of its own, and the Weapons page's export is read back from its pak with
/// the game's reader (CUE4Parse), for the client and the server: the changed values, the clone's own class, setup, trader row
/// and spawnable registry records. What only the game can show: how the zoom and the shot noise feel in play.
/// </summary>
public sealed class WeaponAttachmentsRealTests(ITestOutputHelper output)
{
    private const string Folder = "/Game/ConZ_Files/Items/Weapons/Attachments/";
    private const string Suppressor = Folder + "Suppressors/WeaponSuppressor_5_45x39";
    private const string Acog = Folder + "Scope/WeaponScope_ACOG_01";
    private const string Clone = Folder + "Scope/WeaponScope_ACOG_Mod";
    private const string Name = "Attachments";

    [PaksFact]
    public async Task SuppressorsAndScopesAreEditedClonedAndExportedOnTheWeaponsPage()
    {
        using var ctx = AppTestContext.Create();
        ctx.Services.Keys.Set(AesKeyText.FromEnvironmentOrStore()!);
        var serverPaks = Environment.GetEnvironmentVariable("SCUM_SERVER_PAKS") is { Length: > 0 } s && Directory.Exists(s) ? s : null;
        ctx.Services.UpdateSettings(x => x with { GamePaksFolder = RealPaks.Folder, ServerPaksFolder = serverPaks });
        await ctx.Services.Workspace.ConnectAsync(ProgressSink.Null);
        var game = ctx.Services.Workspace.Catalog!;
        var project = await ctx.Services.Projects.CreateAsync(ctx.Combine("projects"), Name);
        using var page = new WeaponsPageViewModel(ctx.Services);
        await page.LoadCompletion;

        // The game's attachments: on the Weapons page under their own chip, by their type's folder; not among the Items page's items.
        var attachments = page.AllItems.Where(i => i.Asset.Kind == ModdableKind.Attachment).ToList();
        output.WriteLine($"{attachments.Count} attachments: " + string.Join(", ", attachments.GroupBy(i => i.Asset.Category).Select(g => $"{g.Key} {g.Count()}")));
        Assert.True(attachments.Count >= 100, $"{attachments.Count} attachments");
        Assert.Subset(attachments.Select(i => i.Asset.Category).ToHashSet(), new HashSet<string> { "Scope", "Sights", "Suppressors", "Rail" });
        Assert.All(attachments, i => Assert.StartsWith(Folder, i.PackagePath, StringComparison.Ordinal));
        page.SelectedFilter = Assert.Single(page.Filters, f => f.Kind == ModdableKind.Attachment);
        Assert.Equal("Attachments", page.SelectedFilter.Label);
        Assert.Equal(attachments.Count, page.Items.Count);
        using (var items = new ItemsPageViewModel(ctx.Services))
        {
            await items.LoadCompletion;
            Assert.True(items.AllItems.Count > 2000, $"{items.AllItems.Count} items");
            Assert.DoesNotContain(items.AllItems, i => i.PackagePath.StartsWith(Folder, StringComparison.OrdinalIgnoreCase));

            // A price set on the Trader part goes with the page that lists the thing (a row names only its class): every
            // attachment's with the Weapons page, every Items page item's with the Items page (but the names the rules before 3.7.0
            // give the Weapons or the Vehicles page: a digital deluxe knife 1H_…, the Weapon_Cleaning_Kit).
            string[] before = ["Weapon_", "Magazine_", "Cal_", "BP_WeaponBullet_", "1H_", "2H_", "BPC_"];
            output.WriteLine("Items page items priced with another page by those rules: "
                + string.Join(", ", items.AllItems.Where(i => before.Any(b => i.Name.StartsWith(b, StringComparison.OrdinalIgnoreCase))).Select(i => i.Name)));
            ExportModule PageOfPrice(ModuleItemViewModel i) => ModuleExport.OfValue(project.State,
                new ScumStudio.Level.Editing.AssetValueOverride(DataTableEdits.TradeableTable, "Table_TradeableDesc", $"Rows[{i.Name}_C].BasePurchasePrice", "Int", "1", "2"));
            Assert.DoesNotContain(attachments, i => PageOfPrice(i) != ExportModule.Weapons);
            Assert.DoesNotContain(items.AllItems, i => !before.Any(b => i.Name.StartsWith(b, StringComparison.OrdinalIgnoreCase)) && PageOfPrice(i) != ExportModule.Items);
        }

        // 1. A suppressor: its shot noise and wear per shot, and the mount it fits by; spawn rarity and places only under all values.
        Assert.True(await page.SelectAsync("WeaponSuppressor_5_45x39"));
        Assert.Equal(["Attachment", "Entity setup", "Trader"], page.Parts.Select(p => p.Label));
        var key = Shown(page);
        Assert.Subset(key.Select(r => r.Tunable.Name).ToHashSet(), new HashSet<string> { "NoiseMultiplier", "_damageOnShot", "_damageOverTime", WeaponMounts.MountTypeProperty });
        Assert.DoesNotContain(key, r => r.Tunable.Name is "_rarity" or "Urban" or "CachedMaxDrawDistance");
        Assert.All(key, r => Assert.NotNull(r.TipKey));
        Assert.StartsWith(Loc.T("Module.Value.Noise.Tip") + Environment.NewLine, key.Single(r => r.Tunable.Name == "NoiseMultiplier").LabelTip, StringComparison.Ordinal);
        var mount = key.Single(r => r.Tunable.Name == WeaponMounts.MountTypeProperty);
        Assert.Equal(("Suppressor AKS74U", true), (mount.StockValue, mount.IsReadOnly));
        page.KeyStatsOnly = false;
        Assert.Contains(page.Groups.SelectMany(g => g.Rows), r => r.Tunable.Name == "_rarity");
        page.KeyStatsOnly = true;
        Set(page, "NoiseMultiplier", "0.3", "0.1");
        Set(page, "_damageOnShot", "0.266", "0.05");
        page.ApplyChanges();

        // Journaled: undo puts the wear back, redo the new one.
        ctx.Services.Projects.Undo();
        Assert.Equal("0.266", page.FindRow("_damageOnShot")!.CommittedValue);
        ctx.Services.Projects.Redo();
        Assert.Equal(("0.1", "0.05"), (page.FindRow("NoiseMultiplier")!.CommittedValue, page.FindRow("_damageOnShot")!.CommittedValue));
        Assert.Equal(2, page.AllItems.Single(i => i.Name == "WeaponSuppressor_5_45x39").EditCount);

        // Its price at the traders (the game's table, its row): into the Weapons page's pak too.
        Assert.True(await page.SelectPartAsync("Trader"));
        Assert.Equal(Loc.T("Economy.Price.Tip"), page.FindRow("BasePurchasePrice")!.LabelTip.Split(Environment.NewLine)[0]);
        Set(page, "BasePurchasePrice", "2200", "1800");
        page.ApplyChanges();

        // 2. A scope: its zoom (the game's scopes show 1.5 x the zoom they draw: the ACOG 2.667 for 4x), made 4x → 6x.
        Assert.True(await page.SelectAsync("WeaponScope_ACOG_01"));
        key = Shown(page);
        output.WriteLine("ACOG key values: " + string.Join(", ", key.Select(r => $"{r.Tunable.Name}={r.StockValue}")));
        Assert.Equal(("WeaverRail Long", "0.1"), (key.Single(r => r.Tunable.Name == WeaponMounts.MountTypeProperty).StockValue, key.Single(r => r.Tunable.Name == "_scopingStopDelay").StockValue));
        Assert.Equal("_zoomLevelSettings[0].Magnification", page.FindRow("Magnification")!.Tunable.Path);
        Assert.Contains("two thirds", page.FindRow("Magnification")!.LabelTip, StringComparison.Ordinal);
        Set(page, "Magnification", "2.666667", "4");
        Set(page, "DisplayedMagnification", "4", "6");
        page.ApplyChanges();

        // A colour variant stores no zoom: the note names the scope it zooms as.
        Assert.True(await page.SelectAsync("WeaponScope_M82A1_Black"));
        Assert.DoesNotContain(page.Groups.SelectMany(g => g.Rows), r => r.Tunable.Name == "Magnification");
        Assert.Equal(Loc.F("Module.Note.ScopeParent", "WeaponScope_M82A1"), page.ValuesNote);
        Assert.True(await page.SelectAsync("WeaponScope_ACOG_01"));
        Assert.Equal(string.Empty, page.ValuesNote);

        // 3. A clone of the scope: its own name, 8x, and its own price at the traders.
        page.CloneName = "WeaponScope_ACOG_Mod";
        page.CloneCaption = "ACOG 8x";
        await page.CreateCloneAsync();
        Assert.Equal(("WeaponScope_ACOG_Mod", "#SpawnItem WeaponScope_ACOG_Mod", "ACOG 8x", ModdableKind.Attachment),
            (page.SelectedItem!.Name, page.SpawnCommandText, page.Caption, page.SelectedItem.Asset.Kind));
        Assert.Equal(["Attachment", "Entity setup", "Trader"], page.Parts.Select(p => p.Label));
        Assert.True(await page.SelectPartAsync("Attachment")); // the in-game name was written into its entity setup
        Set(page, "Magnification", "2.666667", "5.333333"); // the clone starts from the game's ACOG
        Set(page, "DisplayedMagnification", "4", "8");
        page.ApplyChanges();
        Assert.True(await page.SelectPartAsync("Trader"));
        Assert.Equal("Rows[WeaponScope_ACOG_Mod_C].BasePurchasePrice", page.FindRow("BasePurchasePrice")!.Tunable.Path);
        Set(page, "BasePurchasePrice", "2200", "3000");
        page.ApplyChanges();
        Assert.Equal("attachment", Assert.Single(project.State.AssetClones).Kind);

        // The Weapons page's export, as Projects → Export (this page) writes it: client, and server with a server's paks.
        var results = await ModExportService.ExportModuleAsync(ctx.Services, project, ExportModule.Weapons, ctx.Combine("out"), includeServer: serverPaks is not null, ProgressSink.Null);
        Assert.Null(results.ServerRefused);
        var pakName = ModuleExport.PakFileName(Name, ExportModule.Weapons, ProjectExporter.DefaultPakChunkIndex);
        var paks = results.Where(r => Path.GetFileName(r.PakPath) == pakName).ToList();
        ProjectSourceRole[] roles = serverPaks is null ? [ProjectSourceRole.Client] : [ProjectSourceRole.Client, ProjectSourceRole.Server];
        Assert.Equal(roles, paks.Select(r => r.Role));
        if (serverPaks is null)
        {
            output.WriteLine("SCUM_SERVER_PAKS is not set: the server's pak was not checked.");
        }

        foreach (var result in paks)
        {
            output.WriteLine($"{result.Role} {pakName}: {result.Validation?.Summary}; {result.Warnings.Count} warning(s)");
            Assert.True(result.Validation is { Passed: true } && File.Exists(result.SigPath), string.Join('\n', result.Validation?.Problems ?? ["not checked"]));
            Assert.DoesNotContain(result.Warnings, w => w.Contains("WeaponScope_ACOG_Mod", StringComparison.Ordinal));
            using var pak = AssetCatalog.OpenPaks(result.PakPath!);

            // The suppressor's shot noise and wear, the ACOG's zoom; the clone with its own zoom, class, setup and trader row.
            var suppressor = Cdo(pak, Suppressor, "Default__WeaponSuppressor_5_45x39_C");
            Assert.Equal((0.1f, 0.05f), (suppressor.GetOrDefault<float>("NoiseMultiplier", -1f), suppressor.GetOrDefault<float>("_damageOnShot", -1f)));
            Assert.Equal((4f, 6f), Zoom(pak, Acog));
            Assert.Equal((5.333333f, 8f), Zoom(pak, Clone));
            Assert.Equal(ParentOf(game, Acog), ParentOf(pak, Clone));
            Assert.Equal("/Script/SCUM.WeaponAttachmentScope", ParentOf(pak, Clone));
            Assert.Equal("ACOG 8x", Cdo(pak, Clone + "_ES", "Default__WeaponScope_ACOG_Mod_ES_C").GetOrDefault<FText>("Caption")?.Text);
            var table = pak.LoadObject<UDataTable>(DataTableEdits.TradeableTable + ".Table_TradeableDesc");
            int Price(string row) => table.RowMap.Single(r => r.Key.Text == row).Value.GetOrDefault<int>("BasePurchasePrice", -1);
            Assert.Equal((3000, 2200, 1800), (Price("WeaponScope_ACOG_Mod_C"), Price("WeaponScope_ACOG_01_C"), Price("WeaponSuppressor_5_45x39_C")));

            // Spawnable: the clone's item and setup records, without the tag that hides an item from #SpawnItem.
            var registry = ModuleExport.ReadPak(result.PakPath!, game.ProjectName).Registry!;
            foreach (var (package, type) in new[] { (Clone, "Item"), (Clone + "_ES", "LWObjectSetup") })
            {
                var leaf = package[(package.LastIndexOf('/') + 1)..];
                var record = Assert.Single(registry.Assets, a => a.ObjectPath == $"{package}.{leaf}_C");
                var tags = registry.GetTags(record).ToDictionary(t => t.Key, t => t.Value.Text, StringComparer.Ordinal);
                Assert.Equal((type, leaf), (tags["PrimaryAssetType"], tags["PrimaryAssetName"]));
                Assert.False(tags.ContainsKey(RegistryCloner.HiddenFromAdminCommandsTag));
            }

            // Only what was asked for: the two changed attachments and the traders' table change; the rest is the clone's.
            var shipped = result.Assets.Select(a => a.PackagePath).ToList();
            output.WriteLine($"{result.Role} ships: {string.Join(", ", shipped.Select(p => p[(p.LastIndexOf('/') + 1)..]))}");
            Assert.DoesNotContain(Acog + "_ES", shipped);
            ExportSafety.AssertOnlyAdds(game, shipped, new HashSet<string>([Suppressor, Acog, DataTableEdits.TradeableTable], StringComparer.OrdinalIgnoreCase));
        }

        // The game's own files are as they were.
        var stock = Cdo(game, Suppressor, "Default__WeaponSuppressor_5_45x39_C");
        Assert.Equal((0.3f, 0.266f), (stock.GetOrDefault<float>("NoiseMultiplier", -1f), stock.GetOrDefault<float>("_damageOnShot", -1f)));
        Assert.Equal((2.666667f, 4f), Zoom(game, Acog));
    }

    /// <summary>
    /// Review r41: a 3.6.0 project that changed an attachment on the Items page, which listed them then. Its Items pak still ships
    /// the attachment as it was and loads above the Weapons pak (both <c>_P</c>: the same read order, and the higher name mounts
    /// first), so the game takes that copy. With nothing left on the Items page it cannot be exported again: the Weapons page's
    /// export names the pak as left over and says to delete it (it said to export the Items page again, which is refused); with
    /// changes of its own, to export it again. The traders' price is the new one meanwhile: the Registry pak above both builds
    /// its table from the project.
    /// </summary>
    [PaksFact]
    public async Task AnOldItemsPakThatShipsAnAttachmentIsNamedAsLeftOverByTheWeaponsExport()
    {
        using var ctx = AppTestContext.Create();
        ctx.Services.Keys.Set(AesKeyText.FromEnvironmentOrStore()!);
        ctx.Services.UpdateSettings(x => x with { GamePaksFolder = RealPaks.Folder });
        await ctx.Services.Workspace.ConnectAsync(ProgressSink.Null);
        var game = ctx.Services.Workspace.Catalog!;
        var project = await ctx.Services.Projects.CreateAsync(ctx.Combine("projects"), Name);
        const string cdo = "Default__WeaponSuppressor_5_45x39_C", price = "Rows[WeaponSuppressor_5_45x39_C].BasePurchasePrice";
        var folder = ctx.Combine("out");
        var client = ProjectExporter.ExportFolder(folder, Name, pages: true, ProjectSourceRole.Client);
        float Noise(string pak)
        {
            using var read = AssetCatalog.OpenPaks(pak);
            return Cdo(read, Suppressor, cdo).GetOrDefault<float>("NoiseMultiplier", -1f);
        }

        int Price(string pak)
        {
            using var read = AssetCatalog.OpenPaks(pak);
            return read.LoadObject<UDataTable>(DataTableEdits.TradeableTable + ".Table_TradeableDesc").RowMap
                .Single(r => r.Key.Text == "WeaponSuppressor_5_45x39_C").Value.GetOrDefault<int>("BasePurchasePrice", -1);
        }

        // What the Items page's export of 3.6.0 wrote for the suppressor: noise 0.3 → 0.2, price 2200 → 2000.
        project.Apply(new SetAssetValueOp(Suppressor, cdo, "NoiseMultiplier", "Float", "0.3", "0.2"));
        project.Apply(new SetAssetValueOp(DataTableEdits.TradeableTable, "Table_TradeableDesc", price, "Int", "2200", "2000"));
        var old = await new ProjectExporter().ExportAsync(project.State, Name, game,
            new ExportOptions { OutputDirectory = folder, ProjectDirectory = project.DirectoryPath, LeaveOutEconomy = true, Module = ExportModule.Items }, ProjectSourceRole.Client);
        Assert.Equal(ModuleExport.PakFileName(Name, ExportModule.Items, ProjectExporter.DefaultPakChunkIndex), Path.GetFileName(old.PakPath));

        // 3.7.0: both are the Weapons page's, changed again there; the Items page has nothing to export.
        project.Apply(new SetAssetValueOp(Suppressor, cdo, "NoiseMultiplier", "Float", "0.2", "0.1"));
        project.Apply(new SetAssetValueOp(DataTableEdits.TradeableTable, "Table_TradeableDesc", price, "Int", "2000", "1800"));
        Assert.Equal(Loc.F("Export.Module.Nothing", ModExportService.ModuleLabel(ExportModule.Items)), ModExportService.ModuleBlocker(ctx.Services, project, ExportModule.Items));
        var results = await ModExportService.ExportModuleAsync(ctx.Services, project, ExportModule.Weapons, folder, includeServer: false, ProgressSink.Null);
        var weapons = Assert.Single(results, r => Path.GetFileName(r.PakPath) == ModuleExport.PakFileName(Name, ExportModule.Weapons, ProjectExporter.DefaultPakChunkIndex)).PakPath!;
        var registry = Assert.Single(results, r => Path.GetFileName(r.PakPath) == ModuleExport.RegistryPakFileName(Name, ProjectExporter.DefaultPakChunkIndex)).PakPath!;

        // Installed together, the game reads the old Items pak's suppressor (3.6.0's noise) and the Registry pak's traders' table.
        Assert.True(InstallCheck.LoadsBefore(old.PakPath!, weapons) && InstallCheck.LoadsBefore(registry, old.PakPath!));
        Assert.Equal((0.2f, 0.1f, 2000, 1800), (Noise(old.PakPath!), Noise(weapons), Price(old.PakPath!), Price(registry)));

        // The export says the old pak is left over and to delete it.
        var hidden = Assert.Single(ModuleExport.HiddenBy(client, Name, ExportModule.Weapons, game.ProjectName));
        Assert.Equal((ExportModule.Items, 1), (hidden.Above, hidden.Count));
        Assert.Equal(Suppressor, hidden.Example, ignoreCase: true);
        var toast = Assert.Single(ctx.Services.Notifications.Toasts, t => t.Title == Loc.T("Export.Module.HiddenTitle"));
        output.WriteLine(toast.Message);
        Assert.Equal(Loc.F("Export.Module.HiddenLeftover", hidden.AbovePak, 1, hidden.Example, ModExportService.ModuleLabel(ExportModule.Items), Path.GetFileName(weapons)), toast.Message);

        // With changes of its own (an item clone) the Items page can build its pak again, without the attachment: the warning says so.
        const string coins = "/Game/ConZ_Files/Items/Equipment/Active_Items/Copper_Coins";
        var plan = ScumStudio.Modding.Cloning.CloneFamilyPlanner.PlanItem(game, coins, "Attachments_Coins");
        project.Apply(new CloneAssetOp("item", coins, plan.NewPrimary, plan.Packages.Select(p => new PackagePair(p.Key, p.Value)).ToList()));
        ctx.Services.Notifications.DismissAll();
        await ModExportService.ExportModuleAsync(ctx.Services, project, ExportModule.Weapons, folder, includeServer: false, ProgressSink.Null);
        Assert.Equal(Loc.F("Export.Module.Hidden", hidden.AbovePak, 1, hidden.Example, ModExportService.ModuleLabel(ExportModule.Items), Path.GetFileName(weapons)),
            Assert.Single(ctx.Services.Notifications.Toasts, t => t.Title == Loc.T("Export.Module.HiddenTitle")).Message);

        // Deleted as the first warning says and the Weapons page exported again: its pak is the only one (one page pak needs no Registry pak).
        File.Delete(old.PakPath!);
        File.Delete(old.SigPath!);
        ctx.Services.Notifications.DismissAll();
        await ModExportService.ExportModuleAsync(ctx.Services, project, ExportModule.Weapons, folder, includeServer: false, ProgressSink.Null);
        Assert.DoesNotContain(ctx.Services.Notifications.Toasts, t => t.Title == Loc.T("Export.Module.HiddenTitle"));
        Assert.Equal([Path.GetFileName(weapons)], Directory.GetFiles(client, "*.pak").Select(Path.GetFileName));
        Assert.Equal(0.1f, Noise(weapons));
    }

    /// <summary>The rows the page shows (Key stats on).</summary>
    private static List<TunableRowViewModel> Shown(ModulePageViewModel page) => page.Groups.SelectMany(g => g.Rows).ToList();

    /// <summary>Sets the row <paramref name="name"/> of the selected part, checking its stock value.</summary>
    private static void Set(ModulePageViewModel page, string name, string stock, string value)
    {
        var row = page.FindRow(name);
        Assert.True(row is not null, $"{page.SelectedPart?.PackagePath} has no {name}");
        Assert.True(row!.Tunable.CanEdit, $"{name} is read-only");
        Assert.Equal(stock, row.StockValue);
        row.Value = value;
        Assert.Null(row.Error);
    }

    private static UObject Cdo(AssetCatalog catalog, string package, string export) =>
        catalog.LoadPackage(package).GetExports().Single(e => e.Name == export);

    /// <summary>The first zoom level of a scope's <c>WeaponScopeItemComponent</c>: (Magnification, DisplayedMagnification).</summary>
    private static (float, float) Zoom(AssetCatalog catalog, string package)
    {
        var levels = Cdo(catalog, package, "WeaponeScopeItemComponent").GetOrDefault<FStructFallback[]>("_zoomLevelSettings") ?? [];
        var first = Assert.Single(levels);
        return (first.GetOrDefault<float>("Magnification", -1f), first.GetOrDefault<float>("DisplayedMagnification", -1f));
    }

    /// <summary>The parent class of the package's Blueprint class (<c>/Script/SCUM.WeaponAttachmentScope</c>), from its header.</summary>
    private static string ParentOf(AssetCatalog catalog, string package)
    {
        var cooked = ModdableAssets.ReadPackage(catalog, package);
        var leaf = package[(package.LastIndexOf('/') + 1)..];
        var cls = Enumerable.Range(0, cooked.Exports.Count).Single(i => cooked.ResolveName(cooked.Exports[i].ObjectName) == leaf + "_C");
        return cooked.GetFullPath(cooked.Exports[cls].SuperIndex);
    }
}
