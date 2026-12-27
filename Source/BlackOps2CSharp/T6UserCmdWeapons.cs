namespace T6.Game;

/// <summary>
/// The usercmd_s members the weapon code reads besides the movement subset (T6PmoveState.cs): the offhand weapon the
/// client selected, the last weapon alt-mode switch, the last input (which hand the fire button selects for dual wield)
/// and the airburst mark distance. Offsets are usercmd_s (server GameLayout).
/// </summary>
internal sealed partial class T6UserCmd
{
    public uint OffHandWeapon;               // +28
    public uint LastWeaponAltModeSwitch;     // +32
    public int LastInput;                    // +66 (retail short)
    public int AirburstMarkDistance;         // +64 (retail short)
    public int MeleeChargeDist;              // +54 (retail uchar)
    // Client0081f854/0081f86c: signed shorts at usercmd+0x30/+0x32.
    public short DamageKickPitch, DamageKickRoll;

    internal T6UserCmd CopyWeaponFields(T6UserCmd from)
    {
        OffHandWeapon = from.OffHandWeapon;
        LastWeaponAltModeSwitch = from.LastWeaponAltModeSwitch;
        LastInput = from.LastInput;
        AirburstMarkDistance = from.AirburstMarkDistance;
        MeleeChargeDist = from.MeleeChargeDist;
        DamageKickPitch = from.DamageKickPitch;
        DamageKickRoll = from.DamageKickRoll;
        return this;
    }
}

/// <summary>The usercmd_s members of the killstreak location selection (cmd +0x34 / +0x35 selectedLocation, +0x36 selectedYaw).</summary>
internal sealed partial class T6UserCmd
{
    public sbyte SelectedLocationX, SelectedLocationY;
    public byte SelectedYaw;

    internal T6UserCmd CopyLocationFields(T6UserCmd from)
    {
        SelectedLocationX = from.SelectedLocationX;
        SelectedLocationY = from.SelectedLocationY;
        SelectedYaw = from.SelectedYaw;
        return this;
    }
}
