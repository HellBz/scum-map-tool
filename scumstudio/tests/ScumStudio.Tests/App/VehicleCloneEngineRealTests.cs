using ScumStudio.App.Services;
using ScumStudio.App.ViewModels;
using ScumStudio.Core.Abstractions;
using ScumStudio.Pak;
using ScumStudio.Tests.Modding;

namespace ScumStudio.Tests.App;

/// <summary>
/// r41 sweep of every vehicle clone: the Vehicles page's "Engine" part (the torque curve that makes a vehicle faster) is a
/// clone's own copy of the curve. 3.6.0 left the RIS's <c>Curves/EngineTorqueCurve</c> (no token in its name) and the
/// bicycles' <c>Bike/Bicycle/Curves/CityBikeTorqueCurve</c> (outside the bike's folder) as the game's, so those clones
/// had no Engine part. Cloned on the Vehicles page with the real game files (<c>SCUM_PAKS</c>).
/// </summary>
public sealed class VehicleCloneEngineRealTests
{
    [PaksFact]
    public async Task TheRisAndTheBicycleClonesTuneTheirOwnEngineCurve()
    {
        using var ctx = AppTestContext.Create();
        ctx.Services.Keys.Set(AesKeyText.FromEnvironmentOrStore()!);
        ctx.Services.UpdateSettings(s => s with { GamePaksFolder = RealPaks.Folder });
        await ctx.Services.Workspace.ConnectAsync(ProgressSink.Null);
        await ctx.Services.Projects.CreateAsync(ctx.Combine("projects"), "EngineClones");
        using var page = new VehiclesPageViewModel(ctx.Services);
        await page.LoadCompletion;

        foreach (var (stock, name, stockCurve, copy) in new[]
                 {
                     ("BPC_RIS", "QuadEngine", "/Game/ConZ_Files/Vehicles/ATV/RIS/Curves/EngineTorqueCurve", "/Game/ConZ_Files/Vehicles/ATV/RIS/Curves/QuadEngine_EngineTorqueCurve"),
                     ("BPC_CityBike", "BlueBike", "/Game/ConZ_Files/Vehicles/Bike/Bicycle/Curves/CityBikeTorqueCurve", "/Game/ConZ_Files/Vehicles/Bike/Bicycle/Curves/BlueBikeTorqueCurve"),
                 })
        {
            Assert.True(await page.SelectAsync(stock));
            Assert.Equal(stockCurve, Assert.Single(page.Parts, p => p.IsTorqueCurve).PackagePath);
            page.CloneName = name;
            await page.CreateCloneAsync();
            Assert.DoesNotContain(ctx.Services.Notifications.Toasts, t => t.IsError);
            Assert.Equal("BPC_" + name, page.SelectedItem!.Name);
            Assert.Equal(copy, Assert.Single(page.Parts, p => p.IsTorqueCurve).PackagePath);
        }
    }
}
