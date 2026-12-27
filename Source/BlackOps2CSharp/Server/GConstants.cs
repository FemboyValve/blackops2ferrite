namespace T6.Game;

// ============================================================================
// Named constants of the server game's player / entity state, one place, each with the t6mp code that defines or
// reads it. Labels come from how the retail code uses the bit (the symbols are not in the binary); where the
// movement lane already names a playerState bit (T6PmFlags, T6PmType, T6ButtonBits) those names are used instead.
// ============================================================================

/// <summary>playerState_s.eFlags / entityState_s.lerp.eFlags bits.</summary>
internal static class EntityFlags
{
    /// <summary>ClientSpawn toggles it (006963f3: eFlags ^= 2) so clients snap instead of interpolating.</summary>
    public const uint Teleport = 0x2;
    /// <summary>PM_CheckDuck (0084c010): the crouch stance, set with pm_flags ducked.</summary>
    public const uint Crouched = 0x4;
    /// <summary>PM_CheckDuck: the prone stance.</summary>
    public const uint Prone = 0x8;
    /// <summary>BG_PlayerStateToEntityState (004ea96e): eFlags | 0x80 when the player has sent no usercmd for a second.</summary>
    public const uint NoRecentCommands = 0x80;
    /// <summary>On a turret (ClientDisconnect 0041f36f, SetClientViewAngle 00563436 with the vehicle bit).</summary>
    public const uint TurretMask = 0x300;
    /// <summary>In a vehicle (ClientThink_real 0043ff09, ClientDisconnect 0041f24a).</summary>
    public const uint InVehicle = 0x4000;
    /// <summary>Vehicle or turret: the view is not the player's own (SetClientViewAngle 00563436).</summary>
    public const uint VehicleOrTurret = InVehicle | TurretMask;
    /// <summary>Set from pm_type >= 10 by BG_PlayerStateToEntityState (004ea996).</summary>
    public const uint DeadBody = 0x40000;
    /// <summary>Set from pm_flags ads by BG_PlayerStateToEntityState (004ea9ac).</summary>
    public const uint AimingDownSights = 0x80000;
    /// <summary>ClientEndFrame clears it once compassPingTime has passed.</summary>
    public const uint CompassPing = 0x400000;
    /// <summary>The bits ClientSpawn keeps across the clear (006962dd: eFlags &amp; 0x100002).</summary>
    public const uint KeptAcrossSpawn = 0x100002;
}

/// <summary>playerState_s.eFlags2 / entityState_s.lerp.eFlags2 bits.</summary>
internal static class EntityFlags2
{
    /// <summary>The player's view / movement is driven by a linked control (velocity zero in PmoveSingle, angles from
    /// currentAngles in ClientThink_real 00440245).</summary>
    public const uint LinkedControl = 0x10000000;
    /// <summary>entity_is_a_mover (0087fa60): the entity is a mover players can stand on.</summary>
    public const uint Mover = 0x80000000;
}

/// <summary>playerState_s.linkFlags bits.</summary>
internal static class LinkFlags
{
    /// <summary>A fixed link: the player is attached and moves with the link (G_RunClient 006ce2b7, ClientEndFrame).</summary>
    public const uint Fixed = 0x4;
}

/// <summary>gentity_t contents and clip masks the server game assigns to players.</summary>
internal static class PlayerCollision
{
    /// <summary>r.contents of a living player (0048a6d0).</summary>
    public const uint BodyContents = 0x2000000;
    /// <summary>The player hull (bg_pmove playerMins / playerMaxs, t6mp 00c8bb5c): -15,-15,0 .. 15,15,70.</summary>
    public const float HalfWidth = 15f, StandingHeight = 70f;
}

/// <summary>playerState_s.pm_flags bits the movement lane has not named.</summary>
internal static class PlayerPmFlags
{
    /// <summary>A shellshock is active (ClientThink_real 0043fe69 clears it when shellshockTime + duration has passed).</summary>
    public const uint Shellshock = 0x10000;
}

/// <summary>usercmd button_bits (two dwords) the server game tests; the movement lane names the others (T6ButtonBits).</summary>
internal static class UserButtons
{
    /// <summary>+use (bit 26) and +activate (bit 28): the pair ClientThink_real keeps in oldbutton_bits only after the
    /// player released them (useButtonDone, 0043fab3 / 0043fada).</summary>
    public const uint UseMask = (1u << 0x1a) | (1u << 0x1c);
    /// <summary>The melee and stance-request bits ClientSpawn clears from the spawn command (00696584: &amp;= 0xff3fffff).</summary>
    public const uint ClearedAtSpawn = 0x00c00000;
    /// <summary>button_bits word 1, bit 13: the offhand double-tap (script notify doubletap_detonate, 0043fb42).</summary>
    public const uint DoubleTapDetonate = 1u << 0xd;
}

/// <summary>entity.handler values the server game sets (pmoveHandlers index of the entity's pmove / event callbacks).</summary>
internal static class EntityHandler
{
    /// <summary>The server's movement handler: Pmove runs with it (ClientThink_real 0043fd11).</summary>
    public const byte ServerPmove = 1;
    /// <summary>A connected player outside a frame's end (ClientSpawn 00696266, ClientEndFrame).</summary>
    public const byte Player = 0x0e;
    /// <summary>A player in ClientEndFrame's animation pass: 0x0d, plus 2 when dead.</summary>
    public const byte PlayerAnimating = 0x0d;
}

/// <summary>Predictable player event numbers the server game reads (playerState_s.predictableEvents).</summary>
internal static class PlayerEvent
{
    public const int FallDamageFirst = 0xa9, FallDamageCount = 0x20;
    public const int ForceCrouch = 9, ReloadStart = 0x16, Reload = 0x17, RaiseRiotshield = 0x32, DeployRiotshield = 0x33, Detonate = 0x6c;
}
