using System.Numerics;
using ScumStudio.Core.Geometry;
using ScumStudio.Modding.Crafting;

namespace ScumStudio.Tests.Modding;

/// <summary>
/// r41 without the game: how a door leaf mesh is fitted into the game's leaf (bounds of the real meshes, read on the real files
/// by <see cref="CraftDoorsRealTests"/>), and the file's new values (health, door).
/// </summary>
public sealed class CraftDoorsTests
{
    // The game's wooden door leaf (SM_Palisade_Door_Single_L_Wood): its pivot on the hinge, the leaf along +X.
    private static readonly BoundingBox Stock = new(new Vector3(-6.6f, -6.6f, -1.5f), new Vector3(183.5f, 6.6f, 298.7f));

    [Fact]
    public void AHouseDoorAlongXFillsTheGamesLeafFromItsHinge()
    {
        // SM_Door_100x210_01 (Palace Energetik): X 1 .. 91.2, Y -7.2 .. 3.2, Z 2 .. 205.
        var fit = CraftablesPlanner.FitDoorLeaf(Stock, new BoundingBox(new Vector3(1, -7.2f, 2), new Vector3(91.2f, 3.2f, 205)));
        Assert.Equal(DoorHinge.MinX, fit.Hinge);
        Assert.True(fit.Fits);
        Assert.Equal(183.5f / 91.2f, fit.Scale.X, 3);
        Assert.Equal(1f, fit.Scale.Y); // its thickness stays
        Assert.Equal(300.2f / 203f, fit.Scale.Z, 3);
        Assert.Equal(0f, fit.Location.X); // the game's hinge axis
        Assert.Equal(2f, fit.Location.Y, 1); // centred on the game's leaf
        Assert.Equal(-1.5f - (300.2f / 203f * 2), fit.Location.Z, 1); // its bottom on the game's leaf's bottom
    }

    [Fact]
    public void AHouseDoorAlongMinusXTurnsOnTheFarJamb()
    {
        // SM_PS_Door_01 (Pripyat stadium): X -108.5 .. -0.6.
        var fit = CraftablesPlanner.FitDoorLeaf(Stock, new BoundingBox(new Vector3(-108.5f, -9.8f, -5.2f), new Vector3(-0.6f, 11.8f, 201.8f)));
        Assert.Equal(DoorHinge.MaxX, fit.Hinge);
        Assert.Equal(183.5f / 108.5f, fit.Scale.X, 3);
        Assert.Equal(183.5f, fit.Location.X, 1);
    }

    [Fact]
    public void AnImportedModelFillsTheOpeningAndTurnsAboutItsMiddle()
    {
        // The import puts every model's pivot at its bottom centre (UeCook): a 90 x 6 x 200 cm leaf spans X -45 .. 45, Z 0 .. 200.
        var fit = CraftablesPlanner.FitDoorLeaf(Stock, new BoundingBox(new Vector3(-45, -3, 0), new Vector3(45, 3, 200)));
        Assert.Equal(DoorHinge.Middle, fit.Hinge);
        Assert.True(fit.Fits);
        Assert.Equal(183.5f / 90, fit.Scale.X, 3); // the game's opening from its hinge to the far edge
        Assert.Equal(300.2f / 200, fit.Scale.Z, 3);
        Assert.Equal(91.8f, fit.Location.X, 1); // its pivot in the opening's middle
        Assert.Equal(0f, fit.Location.Y, 1);
        Assert.Equal(-1.5f, fit.Location.Z, 1);
        Assert.Null(CraftablesPlanner.HingeProblem(DoorHinge.Middle));

        // A pivot a little off the middle still fills the opening: its edges land on the game's leaf's.
        var near = CraftablesPlanner.FitDoorLeaf(Stock, new BoundingBox(new Vector3(-40, -3, 0), new Vector3(50, 3, 200)));
        Assert.Equal(DoorHinge.Middle, near.Hinge);
        Assert.Equal(0f, near.Location.X - (near.Scale.X * 40), 0.2f);
        Assert.Equal(183.5f, near.Location.X + (near.Scale.X * 50), 0.2f);
    }

    [Fact]
    public void ALeafThatWouldNotTurnOnAHingeIsNotFitted()
    {
        var off = CraftablesPlanner.FitDoorLeaf(Stock, new BoundingBox(new Vector3(-30, -3, 0), new Vector3(60, 3, 200))); // a third of the way
        Assert.Equal(DoorHinge.Off, off.Hinge);
        Assert.False(off.Fits);
        Assert.Equal(Vector3.One, off.Scale);
        // SM_DoorNarrow_01 (school): its width along Y.
        var school = CraftablesPlanner.FitDoorLeaf(Stock, new BoundingBox(new Vector3(-8.8f, -0.9f, 3.6f), new Vector3(8.7f, 101.7f, 214.8f)));
        Assert.Equal(DoorHinge.AlongY, school.Hinge);
        Assert.False(school.Fits);
        Assert.Equal(Vector3.One, school.Scale);
        Assert.Equal(DoorHinge.Off, CraftablesPlanner.FitDoorLeaf(Stock, BoundingBox.Empty).Hinge);
        Assert.NotNull(CraftablesPlanner.HingeProblem(DoorHinge.AlongY));
        Assert.NotNull(CraftablesPlanner.HingeProblem(DoorHinge.Off));
        Assert.Null(CraftablesPlanner.HingeProblem(DoorHinge.MaxX));

        // The game's own leaf fits itself unchanged.
        var own = CraftablesPlanner.FitDoorLeaf(Stock, Stock);
        Assert.Equal((1f, 1f, 1f), (own.Scale.X, own.Scale.Y, own.Scale.Z));
        Assert.Equal((0f, 0f, 0f), (own.Location.X, own.Location.Y, own.Location.Z));
    }

    [Fact]
    public void HealthAndDoorsRoundTripThroughTheFileAndOlderFilesStayAsTheyWere()
    {
        var file = new CraftablesFile
        {
            Items =
            [
                new Craftable { Name = "Handrail", Token = "SS_Handrail", Source = CraftFixture.Table, Mesh = CraftFixture.Table, Health = 200 },
                new Craftable { Name = "House Door", Token = "SS_House_Door", Source = CraftFixture.Table, Mesh = CraftFixture.Table, Kind = CraftKind.Door, FreeDoor = true },
            ],
        };
        var json = file.ToJson();
        Assert.Contains("\"Kind\": \"Door\"", json, StringComparison.Ordinal);
        var back = CraftablesFile.Parse(json);
        Assert.Equal(200f, back.Items[0].Health);
        Assert.Null(back.Items[0].FreeDoor);
        Assert.Equal(CraftKind.Door, back.Items[1].Kind);
        Assert.True(back.Items[1].FreeDoor);

        var plain = new CraftablesFile { Items = [new Craftable { Name = "Chair", Token = "SS_Chair", Source = CraftFixture.Table, Mesh = CraftFixture.Table }] }.ToJson();
        Assert.DoesNotContain("Health", plain, StringComparison.Ordinal);
        Assert.DoesNotContain("FreeDoor", plain, StringComparison.Ordinal);

        // A door is built on the game's single wooden door unless its settings name another door; its folder is Doors.
        Assert.Equal(CraftablesPlanner.DoorElement, CraftablesPlanner.ElementSource(back.Items[1]));
        Assert.Equal("Doors", CraftableNames.SuggestFolder(back.Items[1]));
        Assert.True(CraftCategories.IsPlaceable(CraftKind.Door));
        Assert.Equal(CraftFixture.Table, CraftablesPlanner.ElementSource(back.Items[0])); // furniture: its own source
    }
}
