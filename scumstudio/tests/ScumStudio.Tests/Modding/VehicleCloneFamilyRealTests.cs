using ScumStudio.Assets.Catalog;
using ScumStudio.Formats.Packages;
using ScumStudio.Formats.Properties;
using ScumStudio.Level.Export;
using ScumStudio.Modding;
using ScumStudio.Modding.Catalog;
using ScumStudio.Modding.Cloning;
using ScumStudio.Modding.Tuning;
using ScumStudio.Pak;
using Xunit.Abstractions;

namespace ScumStudio.Tests.Modding;

/// <summary>
/// Discord #bug-reports (r41): "The aircraft clone did not include these": the Kinglet Duster's
/// <c>Attachments/BPC_Kinglet_Weapon_Mount_Left</c>, <c>_Right</c> and <c>MountSlots</c>. 3.6.0 took a package of the
/// vehicle's folder into its clone only when its name carried the vehicle's token (<c>Kinglet_Duster</c>); the Duster's
/// weapon mounts and seats say only "Kinglet", so its clone kept the game's (and so did the RIS's engine torque curve,
/// the Big Raft's and the WolfsWagen dashboard's anim Blueprints, the cars' weapon-aiming curves), and the bicycles' curves
/// named after them in <c>Bike/Bicycle/Curves</c> stayed the game's. Every drivable vehicle of the game, cloned and built:
/// wherever the vehicle points into its own folder or at vehicle data named after it, its clone points at its own copy;
/// every package a copy refers to is in the game or in the clone; no property of a copy lost its name to the rename. Real
/// game files only (<c>SCUM_PAKS</c>).
/// </summary>
public sealed class VehicleCloneFamilyRealTests(ITestOutputHelper output)
{
    [PaksFact]
    public void EveryVehicleCloneOwnsWhatItsFolderGivesIt()
    {
        using var catalog = AssetCatalog.OpenPaks(RealPaks.Folder!, new AssetCatalogOptions
        {
            AesKey = AesKeyText.FromEnvironmentOrStore(),
            PakFileFilter = OwnPaks.Filter(OwnPaks.ProjectNames("VehicleSweep")),
        });
        var vehicles = ModdableAssets.Find(catalog).Where(a => a.Kind == ModdableKind.Vehicle).ToList();
        Assert.True(vehicles.Count >= 18, $"{vehicles.Count} vehicles");
        var problems = new List<string>();
        foreach (var vehicle in vehicles)
        {
            var token = ModdableAssets.VehicleToken(vehicle.Name);
            var plan = CloneFamilyPlanner.PlanVehicle(catalog, vehicle.PackagePath, "Zq" + token + "Sw");
            var folder = PackageMap.Folder(vehicle.PackagePath) + "/";
            var copies = plan.Packages.Select(p => p.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var result = AssetModBuilder.Build(catalog, new AssetModRequest([plan], new Dictionary<string, IReadOnlyList<TunableEdit>>()) { SellClones = false });
            problems.AddRange(result.Warnings.Where(w => w.Contains(plan.NewPrimary, StringComparison.OrdinalIgnoreCase)).Select(w => $"{vehicle.Name}: {w}"));
            var built = result.Packages.Where(p => p.IsClone).ToDictionary(p => p.PackagePath, StringComparer.OrdinalIgnoreCase);
            var outside = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (stockPath, copyPath) in plan.Packages)
            {
                if (!built.TryGetValue(copyPath, out var copy))
                {
                    problems.Add($"{vehicle.Name}: {copyPath} was not built");
                    continue;
                }

                var stock = ModdableAssets.ReadPackage(catalog, stockPath);
                var clone = CookedPackage.Parse(copy.Bytes.UAsset, copy.Bytes.UExp, copy.UBulk, copyPath);
                foreach (var reference in References(clone).Where(r => !copies.Contains(r)))
                {
                    if (reference.StartsWith(folder, StringComparison.OrdinalIgnoreCase) || NamedAfter(reference, token))
                    {
                        problems.Add($"{vehicle.Name}: {copyPath} still points at the game's {reference}");
                    }
                    else if (!catalog.PackageExists(reference))
                    {
                        problems.Add($"{vehicle.Name}: {copyPath} refers to {reference}, in neither the game nor the clone");
                    }
                    else
                    {
                        outside.Add(reference);
                    }
                }

                for (var i = 0; i < stock.Exports.Count; i++)
                {
                    if (Shape(stock, i) is { } before && Shape(clone, i) is var after && !before.SequenceEqual(after ?? []))
                    {
                        problems.Add($"{vehicle.Name}: {copyPath} export {i + 1}: a property name changed ({string.Join(", ", before.Except(after ?? []).Take(3))})");
                    }
                }
            }

            // What the token rule of 3.6.0 left out: the members whose name does not carry the vehicle's token.
            var squashed = token.Replace("_", string.Empty, StringComparison.Ordinal);
            var renamed = plan.Packages.Where(p => p.Key.StartsWith(folder, StringComparison.OrdinalIgnoreCase)
                    && !PackageMap.Leaf(p.Key).Contains(token, StringComparison.OrdinalIgnoreCase) && !PackageMap.Leaf(p.Key).Contains(squashed, StringComparison.OrdinalIgnoreCase))
                .Select(p => $"{p.Key[folder.Length..]} -> {PackageMap.Leaf(p.Value)}").ToList();
            var elsewhere = plan.Packages.Where(p => !p.Key.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && NamedAfter(p.Key, token)
                && !p.Key.StartsWith(CloneFamilyPlanner.ManualSpawnPresets, StringComparison.OrdinalIgnoreCase)).Select(p => $"{p.Key} -> {PackageMap.Leaf(p.Value)}").ToList();
            output.WriteLine($"{vehicle.Name}: {plan.Packages.Count} copied ({plan.Packages.Count(p => !p.Key.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && !p.Key.StartsWith(CloneFamilyPlanner.ManualSpawnPresets, StringComparison.OrdinalIgnoreCase) && !NamedAfter(p.Key, token))} painted models/materials elsewhere), "
                + $"{outside.Count} game packages outside its folder referenced, {renamed.Count} without the token: {(renamed.Count == 0 ? "none" : string.Join("; ", renamed))}; "
                + $"{elsewhere.Count} named after it in another vehicle folder: {(elsewhere.Count == 0 ? "none" : string.Join("; ", elsewhere))}");
        }

        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    /// <summary>Vehicle data named after the vehicle in another folder of the game's vehicles (Bike/Bicycle/Curves/CityBikeTorqueCurve); in case, as the game writes it.</summary>
    private static bool NamedAfter(string package, string token) =>
        package.StartsWith(ModdableAssets.ConZ + "Vehicles/", StringComparison.OrdinalIgnoreCase)
        && (PackageMap.Leaf(package).Contains(token, StringComparison.Ordinal) || PackageMap.Leaf(package).Contains(token.Replace("_", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal));

    /// <summary>The packages <paramref name="package"/> refers to as the game reads them: its package imports and every soft path of its properties.</summary>
    internal static IEnumerable<string> References(CookedPackage package)
    {
        var references = package.Imports
            .Where(i => i.OuterIndex == 0 && package.ResolveName(i.ClassName) == "Package")
            .Select(i => package.ResolveName(i.ObjectName))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < package.Exports.Count; i++)
        {
            if (Read(package, i) is { } block)
            {
                references.UnionWith(block.Properties.SelectMany(t => SoftPaths(t.Value)).Select(VehicleParts.PackageOf));
            }
        }

        return references.Where(r => r.StartsWith("/Game/", StringComparison.OrdinalIgnoreCase));
    }

    private static IEnumerable<string> SoftPaths(PropertyValue value) => value switch
    {
        SoftObjectValue { AssetPath.Length: > 0 } soft when soft.AssetPath != "None" => [soft.AssetPath],
        StructValue s => s.Properties.SelectMany(p => SoftPaths(p.Value)),
        ArrayValue a => a.Items.SelectMany(SoftPaths),
        SetValue s => s.Items.SelectMany(SoftPaths),
        MapValue m => m.Entries.SelectMany(e => SoftPaths(e.Key).Concat(SoftPaths(e.Value))),
        _ => [],
    };

    /// <summary>Every property's path and type in export <paramref name="index"/> (null when the reader cannot read it).</summary>
    private static List<string>? Shape(CookedPackage package, int index) =>
        Read(package, index)?.EnumerateAll().Select(t => $"{t.Path}:{t.Tag.Type}:{t.Tag.StructName}:{t.Tag.EnumName}:{t.Tag.InnerType}:{t.Tag.ValueType}").ToList();

    private static PropertyBlock? Read(CookedPackage package, int index)
    {
        try
        {
            return package.ReadProperties(index);
        }
        catch (Exception ex) when (ex is FormatException or EndOfStreamException or NotSupportedException or ArgumentOutOfRangeException or InvalidDataException or IndexOutOfRangeException)
        {
            return null;
        }
    }
}
