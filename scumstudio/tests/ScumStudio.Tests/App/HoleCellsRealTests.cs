using System.Numerics;
using ScumStudio.App.Localization;
using ScumStudio.App.ViewModels;
using ScumStudio.Core.Abstractions;
using ScumStudio.Core.Mathematics;
using ScumStudio.Level.Editing;
using ScumStudio.Level.Export;
using ScumStudio.Level.World;
using ScumStudio.Pak;
using ScumStudio.Tests.Level;

namespace ScumStudio.Tests.App;

/// <summary>
/// Discord (#bug-reports, a user, 2026-10-23): "Near the edge of the map in 0 Sector - there is no green or amber cells, so
/// nothing happens with the hole tool". On the real island (all 1,600 pieces of landscape have a cell: about one in nine
/// green), the row-0 ground farthest from any green piece: the tool shows the amber pieces around the hole, says why, and the
/// hole cut there opens the collision in the export. Real game files only (<c>SCUM_PAKS</c>).
/// </summary>
public sealed class HoleCellsRealTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [PaksFact]
    public async Task OnAmberGroundFarFromGreenTheToolShowsTheAmberCellsAndTheCollisionOpens()
    {
        using var ctx = AppTestContext.Create();
        ctx.Services.Keys.Set(AesKeyText.FromEnvironmentOrStore()!);
        ctx.Services.UpdateSettings(s => s with { GamePaksFolder = RealPaks.Folder, Ui = s.Ui with { TerrainHolesExperimental = true } });
        await ctx.Services.Workspace.ConnectAsync(ProgressSink.Null);
        var catalog = ctx.Services.Workspace.Catalog!;
        using var map = new MapPageViewModel(ctx.Services);
        await map.LoadCompletion;
        map.NewProjectName = "Edge";
        Assert.True(await map.CreateProjectAsync(ctx.Combine("projects")));
        map.HoleTool = true;
        map.AcceptHoleWarningCommand.Execute(null);

        var places = TerrainHoleLayers.Scan(catalog);
        Assert.Equal(1600, places.Count);
        map.UseHolePlaces(places);
        var green = places.Where(p => p.Visible).ToList();
        static Vector2 Centre(TerrainHoleLayers.Place p) => (p.Min + p.Max) / 2f;
        var edge = places.Where(p => !p.Visible && IslandMap.CellAt(Centre(p).X, Centre(p).Y) is { Row: 0 })
            .MaxBy(p => green.Min(g => Vector2.Distance(Centre(g), Centre(p))))!;
        var at = Centre(edge);
        var z = new GroundHeights(catalog).At(at.X, at.Y) ?? 0f;
        output.WriteLine($"{edge.Tile} {edge.Component} in {IslandMap.CellAt(at.X, at.Y)} at ({at.X:0}, {at.Y:0}): {edge.Why}; nearest green {green.Min(g => Vector2.Distance(Centre(g), at)) / 100f:0} m");

        map.HoverHole(new FVector(at.X, at.Y, z));
        int Count(Vector4 color) => map.HoleOutlines!.Count(o => o.Color == color && o.Points.Count == 5);
        output.WriteLine($"outlines: {Count(MapPageViewModel.HoleVisibleColor)} green, {Count(MapPageViewModel.HoleCollisionOnlyColor)} amber; \"{map.HolePlaceText}\"");
        // Every piece within 2 km in its colour (3.6.0: the amber one under the cursor only, 381 m wide).
        float Off(TerrainHoleLayers.Place p) => Vector2.Distance(Vector2.Clamp(at, p.Min, p.Max), at);
        Assert.Equal(green.Count(p => Off(p) <= 200_000f), Count(MapPageViewModel.HoleVisibleColor));
        Assert.Equal(places.Count(p => !p.Visible && Off(p) <= 200_000f), Count(MapPageViewModel.HoleCollisionOnlyColor));
        Assert.True(Count(MapPageViewModel.HoleCollisionOnlyColor) >= 20);
        Assert.True(map.HolePlaceCollisionOnly);
        Assert.Equal(Loc.T("Map.Hole.Place.CollisionOnly"), map.HolePlaceText);

        // The hole cut there opens the collision (players fall through) in the tile under it.
        await map.CutHoleCommand.ExecuteAsync(null);
        var cut = Assert.Single(map.CutHoles!);
        Assert.Equal(edge.Tile, cut.Tile);
        using var temp = new LevelTempDirectory();
        var result = await new ProjectExporter().ExportAsync(ctx.Services.Projects.Current!, catalog, new ExportOptions { OutputDirectory = temp.Combine("out"), WritePak = false });
        var level = Assert.Single(result.Levels, l => l.PackagePath == edge.Tile);
        output.WriteLine($"export: {level.Report.TerrainHoleCells} collision cell(s) opened in {edge.Tile}");
        Assert.True(level.Report.TerrainHoleCells > 0);
    }

    /// <summary>Where the reporter saw no cells: every piece of the island's landscape has one, and every spot of its ground lies in one (every 100 m).</summary>
    [PaksFact]
    public void EveryPieceOfLandscapeHasACellAndEverySpotOfGroundLiesInOne()
    {
        using var catalog = ScumStudio.Assets.Catalog.AssetCatalog.OpenPaks(RealPaks.Folder!, new ScumStudio.Assets.Catalog.AssetCatalogOptions { AesKey = AesKeyText.FromEnvironmentOrStore() });
        var tiles = TerrainHoles.Tiles(catalog);
        var places = TerrainHoleLayers.Scan(catalog);
        Assert.Equal(400, tiles.Count);
        Assert.Equal(4 * tiles.Count, places.Count); // every LandscapeComponent with the collision component of its place
        var ground = new GroundHeights(catalog);
        int spots = 0, missing = 0, offTile = 0;
        for (var y = tiles.Min(t => t.Min.Y) + 5_000f; y < tiles.Max(t => t.Max.Y); y += 10_000f)
        {
            for (var x = tiles.Min(t => t.Min.X) + 5_000f; x < tiles.Max(t => t.Max.X); x += 10_000f)
            {
                if (ground.At(x, y) is null)
                {
                    continue;
                }

                spots++;
                missing += places.Any(p => p.Contains(x, y)) ? 0 : 1;
                offTile += TerrainHoles.TileAt(tiles, x, y) is null ? 1 : 0;
            }
        }

        output.WriteLine($"{tiles.Count} tiles, {places.Count} pieces: {places.Count(p => p.Visible)} green, {places.Count(p => !p.Visible)} amber ({string.Join(", ", places.Where(p => !p.Visible).GroupBy(p => p.Why).Select(g => $"{g.Key} {g.Count()}"))}); {spots} spots of ground, {missing} in no piece, {offTile} in no tile");
        Assert.True(spots > 20_000);
        Assert.Equal(0, missing);
        Assert.Equal(0, offTile);
    }
}
