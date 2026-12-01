using System.Globalization;
using System.Numerics;
using ScumStudio.App.Localization;
using ScumStudio.App.ViewModels;
using ScumStudio.Core.Geometry;
using ScumStudio.Modding.Crafting;
using ScumStudio.Modding.Tuning;

namespace ScumStudio.Tests.App;

/// <summary>
/// The Craftables page without the game (r41, Discord #general 2026-10-29: "I add Handrail to crafting, but it has only 20 HP. I
/// want to set it to 200"; "we can't craft doors that can be opened"): a furniture or station craftable's Health shows the
/// game's value and is saved when changed, a Door is chosen in the kind box with "Placed without a door frame", and each change
/// is one Undo step. The exported paks are checked on the real files by <see cref="ScumStudio.Tests.Modding.CraftDoorsRealTests"/>.
/// </summary>
[Collection(LanguageCollection.Name)] // compares texts of the UI language
public sealed class CraftHealthDoorPageTests
{
    private const string Rail = "/Game/ConZ_Files/Models/Objects/Indoor/Armory/Table/SM_Table_01";

    [Fact]
    public async Task AHandrailsHealthShowsTheGamesAndIsSavedWithUndo()
    {
        using var ctx = AppTestContext.Create();
        var (page, project) = await PageAsync(ctx);
        using var _ = page;
        var row = page.SelectedItem!;
        Assert.True(row.HasOwnHealth);
        Assert.False(row.HasLevelValues);
        Assert.Null(row.Health); // the game's is read with the game's files
        row.SetGameHealth(20, 2000);
        Assert.Equal(20m, row.Health);
        Assert.Equal(Loc.F("Craftables.Element.Stock", 20.ToString(CultureInfo.CurrentCulture)), row.HealthStock);

        row.Health = 200;
        Assert.Equal(200f, Saved(project).Health);
        row.Health = 20; // the game's again: nothing stored
        Assert.Null(Saved(project).Health);
        row.Health = 250.4m;
        Assert.Equal(250f, Saved(project).Health); // whole hit points

        page.UndoCommand.Execute(null);
        Assert.Null(Saved(project).Health);
        page.UndoCommand.Execute(null);
        Assert.Equal(200f, Saved(project).Health);

        // A station shows the workbench's; an element's and a door's health are their levels' (More options).
        row = page.SelectedItem!;
        row.SetGameHealth(20, 2000);
        row.KindChoice = CraftChoice.Of(CraftKind.Station);
        Assert.Equal(200m, row.Health); // the user's stays
        Assert.Equal(Loc.F("Craftables.Element.Stock", 2000.ToString(CultureInfo.CurrentCulture)), row.HealthStock);
        row.KindChoice = CraftChoice.Of(CraftKind.Door);
        Assert.False(row.HasOwnHealth);
        Assert.True(row.HasLevelValues);
        Assert.Null(row.Health);
        Assert.Equal(200f, Saved(project).Health); // kept in the file, not used by a door
    }

    [Fact]
    public async Task ADoorIsChosenPlacedWithoutAFrameAndShowsHowItsLeafFits()
    {
        using var ctx = AppTestContext.Create();
        var (page, project) = await PageAsync(ctx);
        using var _ = page;
        var row = page.SelectedItem!;
        Assert.Contains(CraftKind.Door, row.Kinds);
        row.KindChoice = CraftChoice.Of(CraftKind.Door);
        Assert.True(row.IsDoor);
        Assert.True(row.IsBuilding);
        Assert.False(row.InFrontOffered); // a door snaps into its frame
        Assert.True(row.ShowsElementCard);
        Assert.Equal(CraftKind.Door, Saved(project).Kind);
        Assert.Null(Saved(project).Element); // built on the game's single wooden door (CraftablesPlanner.DoorElement)
        Assert.Null(row.DoorFitText); // the sizes are read with the game's files

        // The game's door family and the fit, as the page reads them on a worker (sizes of the real meshes).
        var stock = new BoundingBox(new Vector3(-6.6f, -6.6f, -1.5f), new Vector3(183.5f, 6.6f, 298.7f));
        var mesh = new BoundingBox(new Vector3(1, -7.2f, 2), new Vector3(91.2f, 3.2f, 205));
        row.SetDoor(DoorFamily(), CraftablesPlanner.FitDoorLeaf(stock, mesh), mesh, stock);
        Assert.Same(row.DoorEditor, row.ShownElement);
        Assert.True(row.HasShownElement);
        Assert.Equal(Loc.F("Craftables.Door.Fit", "90", "203", "−X", "184", "300", 2.01.ToString("0.##", CultureInfo.CurrentCulture), 1.48.ToString("0.##", CultureInfo.CurrentCulture)), row.DoorFitText);

        row.FreeDoor = true;
        Assert.True(Saved(project).FreeDoor);
        Assert.Equal(CraftablesPlanner.DoorElement, Saved(project).Element!.Template); // the editor's family is saved now
        Assert.Equal(Loc.F("Craftables.Door.FreeFit", "90", "203", "−X"), row.DoorFitText);

        // A level's health in the door editor is the door's (one Undo step each).
        row.DoorEditor!.Levels[0].Values.Single(v => v.Key == "_healthPoints").Number = 300;
        Assert.Equal("300", Saved(project).Element!.Levels[0]["_healthPoints"]);
        page.UndoCommand.Execute(null);
        Assert.Empty(Saved(project).Element!.Levels);
        page.UndoCommand.Execute(null);
        Assert.Null(Saved(project).FreeDoor);

        // An imported model (its pivot at its bottom centre) fills the opening and turns about its middle; a mesh whose pivot is
        // elsewhere is named, not fitted.
        row = page.SelectedItem!;
        var centred = new BoundingBox(new Vector3(-45, -3, 0), new Vector3(45, 3, 200));
        row.SetDoor(DoorFamily(), CraftablesPlanner.FitDoorLeaf(stock, centred), centred, stock);
        Assert.Equal(Loc.F("Craftables.Door.FitMiddle", "90", "200", "184", "300", 2.04.ToString("0.##", CultureInfo.CurrentCulture), 1.5.ToString("0.##", CultureInfo.CurrentCulture)), row.DoorFitText);
        var off = new BoundingBox(new Vector3(-30, -3, 0), new Vector3(60, 3, 200));
        row.SetDoor(DoorFamily(), CraftablesPlanner.FitDoorLeaf(stock, off), off, stock);
        Assert.Equal(Loc.F("Craftables.Door.Fit.Problem", "90", "200", Loc.T("Craftables.Door.Hinge.Off")), row.DoorFitText);
        row.SetDoor(null, null, BoundingBox.Empty, BoundingBox.Empty);
        Assert.Equal(Loc.T("Craftables.Door.NotRead"), row.ShownNote);
    }

    /// <summary>
    /// A saved door's settings are the game's door's, not its mesh's (review r41): reopened, a house-door mesh offers no Element;
    /// as furniture it keeps no door settings in the file, so a row rebuilt from it (Undo, the next start) offers none either.
    /// The page's read of the real door family is in <see cref="CraftablesPageRealTests"/>.
    /// </summary>
    [Fact]
    public async Task ASavedDoorsSettingsStayTheDoorsWhenItBecomesFurniture()
    {
        using var ctx = AppTestContext.Create();
        var project = await ctx.Services.Projects.CreateAsync(ctx.Combine("projects"), "Crafty");
        const string houseDoor = "/Game/ConZ_Files/Models/Buildings/Abandoned_City/Buildings/Palace_Energetik/Objects/SM_Door_100x210_01";
        var settings = new ElementSettings { Template = CraftablesPlanner.DoorElement, Levels = [new Dictionary<string, string> { ["_healthPoints"] = "300" }] };
        new CraftablesFile { Items = [new Craftable { Name = "House Door", Token = "SS_House_Door", Source = houseDoor, Mesh = houseDoor, Kind = CraftKind.Door, Element = settings, Ingredients = [new("CI_Plank", 2)] }] }
            .Save(project.DirectoryPath);
        using var page = new CraftablesPageViewModel(ctx.Services);
        var row = page.SelectedItem!;
        Assert.DoesNotContain(CraftKind.Element, row.Kinds);
        row.SetDoor(DoorFamily(), null, BoundingBox.Empty, BoundingBox.Empty);
        Assert.Equal(300m, row.DoorEditor!.Levels[0].Values.Single(v => v.Key == "_healthPoints").Number);

        row.KindChoice = CraftChoice.Of(CraftKind.Furniture);
        Assert.False(row.CanBeLikeGame);
        Assert.DoesNotContain(CraftKind.Element, row.Kinds);
        Assert.Null(Saved(project).Element);
        row.KindChoice = CraftChoice.Of(CraftKind.Door);
        Assert.Equal("300", Saved(project).Element!.Levels[0]["_healthPoints"]); // they come back with the door

        page.UndoCommand.Execute(null); // rebuilt from the furniture's file
        row = page.SelectedItem!;
        Assert.Equal(CraftKind.Furniture, row.Kind);
        Assert.DoesNotContain(CraftKind.Element, row.Kinds);
    }

    private static ElementFamily DoorFamily()
    {
        const string cdo = "Default__BP_Base_BasicDoor_Single_C";
        return new ElementFamily(CraftablesPlanner.DoorElement, CraftablesPlanner.DoorRecipe, "BaseBuildingComponent", null,
            [new ElementLevel(CraftablesPlanner.DoorRecipe, CraftablesPlanner.DoorElement, [new(cdo, "_healthPoints", TunableKind.Float, "100") { Name = "_healthPoints" }])], false);
    }

    private static async Task<(CraftablesPageViewModel Page, ScumStudio.Level.Projects.Project Project)> PageAsync(AppTestContext ctx)
    {
        var project = await ctx.Services.Projects.CreateAsync(ctx.Combine("projects"), "Crafty");
        File.WriteAllText(Path.Combine(project.DirectoryPath, CraftablesFile.FileName), $$"""
            { "Items": [ { "Name": "Handrail", "Token": "SS_Handrail", "Source": "{{Rail}}", "Mesh": "{{Rail}}", "Exported": false, "Ingredients": [ { "Tag": "CI_Plank", "Amount": 2 } ] } ] }
            """);
        var page = new CraftablesPageViewModel(ctx.Services);
        Assert.Same(page.Items[0], page.SelectedItem);
        return (page, project);
    }

    private static Craftable Saved(ScumStudio.Level.Projects.Project project) => CraftablesFile.Load(project.DirectoryPath).Items[0];
}
