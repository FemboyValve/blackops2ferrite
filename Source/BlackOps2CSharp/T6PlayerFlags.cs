namespace T6.Game;

/// <summary>
/// playerState_s.eFlags (+0xfc) bits the movement code reads or writes. Each constant records the routine that uses it;
/// the bit meaning is taken from that use, not from a recovered enum.
/// </summary>
internal static class T6EFlags
{
    /// <summary>PM_CheckDuck's epilogue sets it for a crouched effective stance and clears it otherwise (0x0084c024).</summary>
    public const uint Crouching = 0x4;
    /// <summary>The prone effective stance (0x0084bfef).</summary>
    public const uint ProneStance = 0x8;
    /// <summary>A turret / gunner position that forces prone: PM_CheckDuck 0x0084b81b and PmoveSingle's 0x300 test.</summary>
    public const uint TurretProne = 0x100;
    /// <summary>A turret / gunner position that forces crouch.</summary>
    public const uint TurretCrouch = 0x200;
    /// <summary>The player drives a vehicle (PmoveSingle's vehicle weapon gate; PM_CheckDuck forces the stance flags clear).</summary>
    public const uint Vehicle = 0x4000;
    /// <summary>PM_UpdateLean: the turret / vehicle bits (0x4300) that cancel the button lean.</summary>
    public const uint TurretOrVehicle = 0x4300;
}

/// <summary>playerState_s.eFlags2 (+0x100) bits.</summary>
internal static class T6EFlags2
{
    /// <summary>
    /// Bit 28: PmoveSingle clears velocity and PM_UpdateViewAngles takes the "linked" branch for it; PM_CheckDuck lets a
    /// turret position's stance flags through when it is set. The retail name is not recovered.
    /// </summary>
    public const uint Flag28 = 0x10000000;
}
