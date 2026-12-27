namespace T6.Game;

/// <summary>
/// The WeaponVariantDef / WeaponDef fields that the movement code reads through bg_weaponVariantDefs.
/// Layout offsets (WeaponDef): offhandSlot +0x64, moveSpeedScale +0x588, adsMoveSpeedScale +0x58c,
/// sprintDurationScale +0x590, mountableWeapon +0x578, bHasBayonet +0x64e, blocksProne +0x694, bUseAsMelee +0x750.
/// WeaponVariantDef.perks is +0x248 (Plugins/T6Content/Source/T6Content/Loader/Layout.g.cs).
/// </summary>
internal readonly record struct T6MoveWeaponDef(
    float MoveSpeedScale,
    float AdsMoveSpeedScale,
    float SprintDurationScale,
    int OffhandSlot,
    bool BlocksProne,
    bool HasBayonet,
    bool UseAsMelee,
    bool MountableWeapon,
    uint VariantPerks0,
    uint VariantPerks1)
{
    /// <summary>weapDef->weapType (+0x1c): PM_ShouldFlinch skips type 8.</summary>
    public int WeaponType { get; init; }

    /// <summary>OFFHAND_SLOT_EQUIPMENT (PM_SprintStartInterferingButtons: cmp [weapDef+0x64], 3).</summary>
    public const int OffhandSlotEquipment = 3;

    /// <summary>
    /// defaultweapon_mp: the weapon BG_ClearWeaponDef installs at index 0 (BG_LoadDefaultWeaponVariantDef_FastFile,
    /// the ASSET_TYPE_WEAPON default asset). The values were read from the retail common_mp zone through the
    /// T6Content XAssetDatabase (LoadMpResidentZones, FindXAssetHeader(Weapon, "defaultweapon_mp"), fields at the
    /// Layout offsets above). All three speed scales are 1.0 (0x3f800000), offhandSlot is 0, blocksProne,
    /// bHasBayonet, bUseAsMelee and mountableWeapon are 0, and the variant perks are 0/0. As a cross-check, the same read gives
    /// dsr50_mp moveSpeedScale 0.95 and lsat_mp 0.9/0.8.
    /// </summary>
    public static readonly T6MoveWeaponDef DefaultWeaponMp = new(1.0f, 1.0f, 1.0f, 0, false, false, false, false, 0, 0)
    {
        DuckedSprintCycleScale = 0.0f,
        SprintCycleScale = 1.0f,
        DtpCycleScale = 1.0f,
    };

    /// <summary>weapDef->fDuckedSprintCycleScale (+0x278): BG_CalcBob's bob cycle scale while sprinting ducked.</summary>
    public float DuckedSprintCycleScale { get; init; }

    /// <summary>weapDef->fSprintCycleScale (+0x29c): BG_CalcBob's bob cycle scale while sprinting (and swimming).</summary>
    public float SprintCycleScale { get; init; }

    /// <summary>weapDef->fDtpCycleScale (+0x2f0): BG_CalcBob's bob cycle scale during a dive.</summary>
    public float DtpCycleScale { get; init; }
}

/// <summary>
/// The bg_weaponVariantDefs reads of the movement code: the three accessors every bg_pmove / bg_weapons helper below goes through.
/// The pmove hooks (the walk code) and the move environment (PM_Footsteps) both carry them.
/// </summary>
internal interface IT6MoveWeaponDefs
{
    /// <summary>bg_weaponVariantDefs[weaponData &amp; 0xff] and its weapDef, the fields movement reads.</summary>
    T6MoveWeaponDef WeaponDef(uint weaponData);
    /// <summary>variant->attachments[index] (index 1..63) of weaponData's variant.</summary>
    T6MoveWeaponAttachment WeaponAttachment(uint weaponData, uint index);
    /// <summary>bg_weaponAttachmentDefault.</summary>
    T6MoveWeaponAttachment DefaultWeaponAttachment();
}

/// <summary>A WeaponAttachment's movement-relevant fields: perks (+0xfc), adsMoveSpeedScale (+0x9c) and bUseAsMelee (+0x30).</summary>
internal readonly record struct T6MoveWeaponAttachment(uint Perks0, uint Perks1, float AdsMoveSpeedScale)
{
    /// <summary>A NULL variant attachment pointer: BG_GetWeaponAttachments returns it and callers end their loop here.</summary>
    public bool IsNull { get; init; }

    /// <summary>attachment->bUseAsMelee (+0x30): BG_IsUseAsMeleeWeapon ORs it over the weapon's attachments.</summary>
    public bool UseAsMelee { get; init; }
}

