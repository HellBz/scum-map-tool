using ScumStudio.App.Services;
using ScumStudio.Modding.Catalog;

namespace ScumStudio.App.ViewModels;

/// <summary>
/// Vehicles module: every vehicle Blueprint of the game files (cars, planes, boats, bikes) with its stored handling
/// values (mass, wheels, suspension, engine RPM, gears, push force …), entity setup and attachments; tune them or clone
/// the whole vehicle family under a new name that <c>#SpawnVehicle</c> finds.
/// </summary>
public sealed class VehiclesPageViewModel : ModulePageViewModel
{
    private static readonly HashSet<string> KeyNames = new(StringComparer.Ordinal)
    {
        "ChassisMass", "IdleRPM", "MaxRPM", "Radius", "Width", "Mass", "DampingRate", "MaxBrakeTorque", "MaxHandBrakeTorque",
        "MaxSteer", "Ratio", "ReverseGearRatio", "SwitchTime", "NaturalFrequency", "SpringDamperRatio", "MaxCompression",
        "MaxDroop", "_maxPushForce", "_minPushForce", "_maxPushForcePerPusher", "_maxLinearVelocityWhenPushing",
        "_inWaterDestructionTimeInSeconds", "_explosionDamageRatio", "_shouldVehicleBurnWhenDestroyed", "Caption", "Description",
        "_displayName", "Weight", "MaxTorque", "MaxPower", "_maxHealth", "_health", "MaxHealth", "Health", "FuelCapacity",
        "_fuelCapacity", "_maxFuel", "TopSpeed", "MaxSpeed", "bAutoReverse", "bAutoBrake", "StopThreshold",
        "BasePurchasePrice", "BaseSalePrice", "RequiredFamePoints", "CanBePurchasedByPlayer", "CanBeSoldByPlayer", "MaxAmountPurchasedAtOnce",
    };

    /// <summary>
    /// A plane's key values (Discord unknownskill, r40: "I change the speed of the plane but it does not apply while the
    /// Rager and the WolfsWagen are OK"): the game pushes it with <c>_propellerForce</c> and stops its speed at
    /// <c>_maxVelocity</c> (<see cref="ScumStudio.Modding.Tuning.InheritedValues.NativeDefaults"/>); the engine, gear and wheel
    /// values a car's speed comes from only roll it on the ground (none of its wheels is driven), so they are not its key values.
    /// </summary>
    private static readonly HashSet<string> AirplaneKeyNames = new(StringComparer.Ordinal)
    {
        "_propellerForce", "_maxVelocity", "_reverseTaxiingForce", "_maxReverseTaxiingVelocity",
        "_inWaterDestructionTimeInSeconds", "_explosionDamageRatio", "_shouldVehicleBurnWhenDestroyed", "Caption", "Description",
        "_displayName", "Weight", "_maxHealth", "_health", "MaxHealth", "Health", "FuelCapacity", "_fuelCapacity", "_maxFuel",
        "BasePurchasePrice", "BaseSalePrice", "RequiredFamePoints", "CanBePurchasedByPlayer", "CanBeSoldByPlayer", "MaxAmountPurchasedAtOnce",
    };

    /// <summary>Creates the page.</summary>
    public VehiclesPageViewModel(AppServices services, Action? openSetup = null)
        : base(services, openSetup, "vehicles", "Vehicles", "Tune handling or clone a vehicle under a new name", [ModdableKind.Vehicle])
    {
    }

    /// <inheritdoc />
    protected override IReadOnlySet<string> KeyStats => KeyNames;

    /// <summary>True for a plane (the game's <c>Vehicles/Airplane</c> folder: the Kinglet Duster and Mariner, and their clones).</summary>
    internal static bool IsAirplane(ModuleItemViewModel? item) => string.Equals(item?.Asset.Category, "Airplane", StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc />
    protected override bool IsKeyStat(ScumStudio.Modding.Tuning.Tunable value) =>
        IsAirplane(SelectedItem) ? AirplaneKeyNames.Contains(value.Name) : base.IsKeyStat(value);

    /// <inheritdoc />
    protected override string ValuesNoteFor(ModuleItemViewModel item, ModulePart part, IReadOnlyList<ScumStudio.Modding.Tuning.Tunable> values)
    {
        if (!IsAirplane(item))
        {
            return string.Empty;
        }

        if (string.Equals(part.PackagePath, item.PackagePath, StringComparison.OrdinalIgnoreCase))
        {
            return Localization.Loc.T("Module.Note.Airplane");
        }

        // The plane's engine part (BPC_Kinglet_Duster_Engine: RpmMax, RpmLimiter …) sets its engine sound, not its pull.
        return part.PackagePath.EndsWith("_Engine", StringComparison.OrdinalIgnoreCase) ? Localization.Loc.T("Module.Note.AirplaneEngine") : string.Empty;
    }

    /// <inheritdoc />
    protected override IReadOnlyList<ModuleFilter> BuildFilters(IReadOnlyList<ModuleItemViewModel> items) =>
        new[] { new ModuleFilter(Localization.Loc.T("Module.Filter.All"), null, null) }
            .Concat(items.Select(i => i.Asset.Category).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)
                .Select(c => new ModuleFilter(c, ModdableKind.Vehicle, c)))
            .ToList();
}

/// <summary>
/// Weapons module: weapons, magazines, attachments (scopes, suppressors, sights …), ammunition and projectiles with their
/// stored values (damage per shot, rate of fire, range, magazine capacity, zoom, shot noise, muzzle velocity, penetration,
/// weight, inventory size, spawn zones …); tune them or clone an item under a new name that <c>#SpawnItem</c> finds.
/// </summary>
public sealed class WeaponsPageViewModel : ModulePageViewModel
{
    private static readonly HashSet<string> KeyNames = new(StringComparer.Ordinal)
    {
        "DamagePerShot", "MaxRange", "ROF", "MaxLoadedAmmo", "EventMaxAmmo", "BurstShotsCount", "WeaponFiringStateType",
        "WeaponCategory", "ZeroRangeStep", "ZeroRangeMax", "_capacity", "MaxAmmoCount", "MuzzleVelocity", "InitialDamage",
        "InitialDamageInGameEvent", "PenetrationFactor", "Caption", "Description", "Weight", "GridInventoryRowSpan",
        "GridInventoryColumnSpan", "_rarity", "_noiseLevel", "_damageOverTime", "Multiplier", "AddImpulseOnHit",
        "PitchMin", "PitchMax", "YawMin", "YawMax", "IsCarriedWithTwoHands", "_spawnRotationRandomization",
        "Urban", "Rural", "Industrial", "Police", "MilitaryMedium", "MilitaryAdvanced", "Sport", "Market", "GasStation",
        "Damage", "Energy", "SharpnessSlash", "SharpnessPierce", "CombatAnimationPlayRateModifier", "DamageOnUse", "MaxHealth",
        "BasePurchasePrice", "BaseSalePrice", "RequiredFamePoints", "CanBePurchasedByPlayer", "CanBeSoldByPlayer", "MaxAmountPurchasedAtOnce",
    };

    /// <summary>
    /// An attachment's key values (r41, Discord #feature-requests: "we missing scopes &amp; silencers menu for editing, we can only
    /// find them at assets"), each with the string key of what it does in the game. What it does as an attachment: a
    /// suppressor's <c>NoiseMultiplier</c> and wear per shot (class <c>WeaponAttachmentSuppressor</c>), a bow silencer's or
    /// stabilizer's <c>_noiseMultiplier</c>, a scope's zoom levels (<c>WeaponScopeItemComponent</c>), a weapon light's beam
    /// (its spot light: the brightness is the light profile's times <c>IESBrightnessScale</c>, its <c>Intensity</c> is not used)
    /// and the mount type it fits by; then its item data (entity setup) and the traders' row. Spawn rarity and places stay
    /// under all values.
    /// </summary>
    private static readonly Dictionary<string, string?> AttachmentValues = new(StringComparer.Ordinal)
    {
        ["NoiseMultiplier"] = "Module.Value.Noise.Tip",
        ["_noiseMultiplier"] = "Module.Value.BowNoise.Tip",
        ["_damageOnShot"] = "Module.Value.WearPerShot.Tip",
        ["Magnification"] = "Module.Value.Magnification.Tip",
        ["DisplayedMagnification"] = "Module.Value.DisplayedMagnification.Tip",
        ["_scopingStopDelay"] = "Module.Value.ScopingStopDelay.Tip",
        ["FrontFocalPlane"] = "Module.Value.FrontFocalPlane.Tip",
        ["HasCrosshairParallax"] = "Module.Value.Parallax.Tip",
        ["_EMInterferenceDisabledTime"] = "Module.Value.EmInterference.Tip",
        ["IESBrightnessScale"] = "Module.Value.LightBrightness.Tip",
        ["AttenuationRadius"] = "Module.Value.LightReach.Tip",
        ["InnerConeAngle"] = "Module.Value.LightCone.Tip",
        ["OuterConeAngle"] = "Module.Value.LightCone.Tip",
        [ScumStudio.Modding.Tuning.WeaponMounts.MountTypeProperty] = "Module.Value.MountType.Tip",
        ["Caption"] = "Module.Value.Caption.Tip",
        ["Description"] = "Module.Value.Description.Tip",
        ["Weight"] = "Module.Value.Weight.Tip",
        ["GridInventoryRowSpan"] = "Module.Value.InventorySize.Tip",
        ["GridInventoryColumnSpan"] = "Module.Value.InventorySize.Tip",
        ["MaxHealth"] = "Module.Value.MaxHealth.Tip",
        ["_damageOverTime"] = "Module.Value.DamageOverTime.Tip",
        ["BasePurchasePrice"] = "Economy.Price.Tip",
        ["BaseSalePrice"] = "Economy.Sell.Tip",
        ["RequiredFamePoints"] = "Economy.Fame.Tip",
        ["CanBePurchasedByPlayer"] = "Economy.OnSaleBox.Tip",
        ["OnlyAvailableAfterPlayerSale"] = "Economy.AfterSaleBox.Tip",
    };

    /// <summary>Creates the page.</summary>
    public WeaponsPageViewModel(AppServices services, Action? openSetup = null)
        : base(services, openSetup, "weapons", "Weapons", "Tune weapons, attachments, magazines and ammunition or clone them under a new name",
            [ModdableKind.Weapon, ModdableKind.Magazine, ModdableKind.Attachment, ModdableKind.Ammo, ModdableKind.Projectile])
    {
    }

    /// <inheritdoc />
    protected override IReadOnlySet<string> KeyStats => KeyNames;

    private bool IsAttachment => SelectedItem?.Asset.Kind == ModdableKind.Attachment;

    /// <inheritdoc />
    protected override bool IsKeyStat(ScumStudio.Modding.Tuning.Tunable value) =>
        IsAttachment ? AttachmentValues.ContainsKey(value.Name) : base.IsKeyStat(value);

    /// <inheritdoc />
    protected override string? ValueTipKey(ScumStudio.Modding.Tuning.Tunable value) =>
        IsAttachment ? AttachmentValues.GetValueOrDefault(value.Name) : null;

    /// <summary>
    /// A colour variant of a scope (the M82A1's black, desert and snow ones) stores no zoom: its parent scope's applies, which
    /// this page cannot write into the variant, so the note names the scope to change.
    /// </summary>
    protected override string ValuesNoteFor(ModuleItemViewModel item, ModulePart part, IReadOnlyList<ScumStudio.Modding.Tuning.Tunable> values) =>
        item.Asset is { Kind: ModdableKind.Attachment, Category: "Scope" } && string.Equals(part.PackagePath, item.PackagePath, StringComparison.OrdinalIgnoreCase)
        && !values.Any(v => v.Name == "Magnification")
        && values.FirstOrDefault(v => v.InheritedFrom?.StartsWith("/Game/", StringComparison.Ordinal) == true)?.InheritedFrom is { } parent
            ? Localization.Loc.F("Module.Note.ScopeParent", TunableRowViewModel.ParentLabel(parent))
            : string.Empty;

    /// <summary>
    /// Owner: "the page opens on the dildo; make the AKM the default and the top, firearms first, sorted sensibly". Guns by
    /// family (assault rifles first, the AKM and AK-47 at their top), then melee and spare parts; a clone right after its gun.
    /// </summary>
    protected override IEnumerable<ModuleItemViewModel> Order(IEnumerable<ModuleItemViewModel> items) =>
        items.Select(i => (Item: i, Rank: WeaponFamilies.Rank(TemplateLeaf(i), i.Asset.Category)))
            .OrderBy(e => e.Item.Asset.Kind)
            .ThenBy(e => e.Item.Asset.Kind == ModdableKind.Weapon ? e.Rank.Family : WeaponFamily.Other)
            .ThenBy(e => e.Item.Asset.Kind == ModdableKind.Weapon ? e.Rank.Order : 0)
            .ThenBy(e => e.Item.Asset.Kind == ModdableKind.Weapon ? string.Empty : e.Item.Asset.Category, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => TemplateLeaf(e.Item), StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Item.IsClone)
            .ThenBy(e => e.Item.Name, StringComparer.OrdinalIgnoreCase)
            .Select(e => e.Item);

    /// <summary>A weapon's family ("Assault rifle") under its name; other kinds keep their folder.</summary>
    protected override string? GroupLabel(ModuleItemViewModel item) => item.Asset.Kind == ModdableKind.Weapon
        ? Localization.Loc.T(FamilyKey(WeaponFamilies.FamilyOf(TemplateLeaf(item), item.Asset.Category)))
        : null;

    private static string TemplateLeaf(ModuleItemViewModel item) => ModuleItemViewModel.ShortName(item.CloneOf ?? item.PackagePath);

    /// <summary>The string key of a family's name (<c>Weapons.Family.AssaultRifle</c>).</summary>
    internal static string FamilyKey(WeaponFamily family) => "Weapons.Family." + family;

    /// <inheritdoc />
    protected override IReadOnlyList<ModuleFilter> BuildFilters(IReadOnlyList<ModuleItemViewModel> items)
    {
        var filters = new List<ModuleFilter> { new(Localization.Loc.T("Module.Filter.All"), null, null) };
        foreach (var (kind, label) in new[]
                 {
                     (ModdableKind.Weapon, Localization.Loc.T("Module.Filter.Weapons")), (ModdableKind.Magazine, Localization.Loc.T("Module.Filter.Magazines")),
                     (ModdableKind.Attachment, Localization.Loc.T("Module.Filter.Attachments")),
                     (ModdableKind.Ammo, Localization.Loc.T("Module.Kind.Ammo")), (ModdableKind.Projectile, Localization.Loc.T("Module.Filter.Projectiles")),
                 })
        {
            if (items.Any(i => i.Asset.Kind == kind))
            {
                filters.Add(new ModuleFilter(label, kind, null));
            }

            if (kind == ModdableKind.Weapon && items.Any(i => i.Asset.Category == ModdableAssets.MeleeCategory))
            {
                filters.Add(new ModuleFilter(Localization.Loc.T("Module.Filter.Melee"), kind, ModdableAssets.MeleeCategory));
            }
        }

        return filters;
    }
}

/// <summary>
/// Items module (CwHedgehog: "duplicate some in-game items, such as copper coins; at the moment only weapons can be
/// duplicated"): every other inventory item of the game files (coins, medicine, food, resources, clothes …; the weapon
/// attachments are on the Weapons page) with its stored values (name, description, weight, stack or uses, inventory size, spawn rarity, trade
/// row …); tune them or clone one under a new name that <c>#SpawnItem</c> finds, with its own class, entity setup and
/// registry records, exactly as the Weapons page clones a weapon.
/// </summary>
public sealed class ItemsPageViewModel : ModulePageViewModel
{
    private static readonly HashSet<string> KeyNames = new(StringComparer.Ordinal)
    {
        "Caption", "Description", "Weight", "MaxQuantity", "GridInventoryRowSpan", "GridInventoryColumnSpan", "MaxHealth",
        "ShelfLife", "_rarity", "_isIgnoredBySpawners", "_noiseLevel", "_damageOverTime",
        "Urban", "Rural", "Industrial", "Police", "MilitaryBasic", "MilitaryMedium", "MilitaryAdvanced", "MilitaryWW2", "Sport", "Market", "GasStation",
        "BasePurchasePrice", "BaseSalePrice", "RequiredFamePoints", "CanBePurchasedByPlayer", "CanBeSoldByPlayer", "MaxAmountPurchasedAtOnce",

        // What a bag, a vest or clothes with pockets hold (r40, Discord unknownskill: "changing a backpack, how much size it
        // has inside, load capacity"): its grid inventory (InheritedValues.SubobjectNative).
        "NumRows", "NumColumns", "MaxContainedWeight", "HasContainedWeightLimit",
    };

    /// <summary>Creates the page.</summary>
    public ItemsPageViewModel(AppServices services, Action? openSetup = null)
        : base(services, openSetup, "items", "Items", "Tune any inventory item or clone it under a new name", [ModdableKind.Item])
    {
    }

    /// <inheritdoc />
    protected override IReadOnlySet<string> KeyStats => KeyNames;

    /// <inheritdoc />
    protected override string ValuesNoteFor(ModuleItemViewModel item, ModulePart part, IReadOnlyList<ScumStudio.Modding.Tuning.Tunable> values) =>
        values.Any(v => v.Name == "NumRows" && v.ExportClass == "EntityGridInventoryComponentSetup") ? Localization.Loc.T("Module.Note.Container") : string.Empty;

    /// <inheritdoc />
    protected override IReadOnlyList<ModuleFilter> BuildFilters(IReadOnlyList<ModuleItemViewModel> items) =>
        new[] { new ModuleFilter(Localization.Loc.T("Module.Filter.All"), null, null) }
            .Concat(items.Select(i => i.Asset.Category).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)
                .Select(c => new ModuleFilter(c, ModdableKind.Item, c)))
            .ToList();
}
