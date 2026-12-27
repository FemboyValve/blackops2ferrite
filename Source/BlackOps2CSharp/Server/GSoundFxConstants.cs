namespace T6.Game;

// ============================================================================
// Named constants of the sound / rumble / FX / screen-effect builtins (Docs/T6SoundFxPort.md). Labels come from how the retail
// code uses a value; the entity-type and event names are the recovered type database's (entityType_t, entity_event_t).
// ============================================================================

/// <summary>entityType_t members the effect builtins create (the recovered enum: ET_GENERAL 0 .. ET_EVENTS 21).</summary>
internal static class T6EntityType
{
    /// <summary>ET_FX: the entity spawnfx creates (Scr_SpawnFX 00850fc0: eType word at +0xd8 = 8).</summary>
    public const ushort Fx = 8;
    /// <summary>ET_LOOP_FX: the entity playloopedfx creates (00850f6b: eType = 9).</summary>
    public const ushort LoopFx = 9;
    /// <summary>ET_GENERAL: a plain entity (triggerfx's check, 00851250: spawnfx's fx entity must be ET_FX).</summary>
    public const ushort General = 0;
}

/// <summary>entityShared_t.svFlags bits the effect builtins read and write.</summary>
internal static class T6SvFlags
{
    /// <summary>SVF_NOCLIENT: the entity is not sent (hide() sets it, GEntityVisibility.cs). playloopsound / stopsounds / the rumble
    /// builtins clear it (and byte [ent + 0xfa], 0xfe) so the entity is visible to the clients again.</summary>
    public const byte NoClient = 0x01;
    /// <summary>SVF_BROADCAST: the entity goes to every client regardless of the PVS (G_Sound 00405805: or byte [ent + 0xfa], 8; the
    /// ET_FX entities too: Scr_SpawnFX 008511ab).</summary>
    public const byte Broadcast = 0x08;
}

/// <summary>playerState_s.eFlags / entityState_s.lerp.eFlags bits the effect builtins set.</summary>
internal static class T6EffectEFlags
{
    /// <summary>The looped-rumble flag (playrumblelooponentity sets it, stoprumble clears it: 0084a48f / 0084a595).</summary>
    public const uint RumbleLoop = 0x1000;
    /// <summary>ghost() (0058cb14: or dword [ent + 4], 0x20; the same bit in the client's playerState).</summary>
    public const uint Ghost = 0x20;
}

/// <summary>playerState_s.eFlags2 / entityState_s.lerp.eFlags2 bits the effect builtins set.</summary>
internal static class T6EffectEFlags2
{
    /// <summary>starttanning / stopburning (0084ef8c / 0084f04c: eFlags2 |= / &amp;= 0x200000).</summary>
    public const uint Tanning = 0x00200000;
    /// <summary>setdrawinfrared (00843180: eFlags2 |= 0x20000000 on any entity).</summary>
    public const uint DrawInfrared = 0x20000000;
}

/// <summary>playerState_s.otherFlags bits the vision builtins set (setinfraredvision 00844d6f, useservervisionset 00844cef).</summary>
internal static class T6VisionFlags
{
    public const uint InfraredVision = 0x1000;
    public const uint ServerVisionSet = 0x0800;
}

/// <summary>The letters of the server commands the client consumes for camera / screen effects (CommandChar). Each is the value pushed
/// before the format string at the address in the builtin's banner; Docs/T6SoundFxPort.md lists the formats.</summary>
internal static class T6EffectCommands
{
    public const int PlayLocalSound = 0x42;       // 'B' playlocalsound 008282a4
    public const int StopLocalSound = 0x43;       // 'C' stoplocalsound 0082835b
    public const int Camera = 0x58;               // 'X' cameraactivate / camerasetposition / camerasetlookat
    public const int ResetFov = 0x73;             // 's' resetfov 00845240
    public const int SetBlur = 0x28;              // '(' setblur 00855c3e
    public const int SetBurn = 0x57;              // 'W' setburn 0084ed4f
    public const int SetWorldFogActiveBank = 0x72; // 'r' setworldfogactivebank 0084edbe
    public const int SetVisionSetForPlayer = 0x6f; // 'o' setvisionsetforplayer 00844c51
    public const int ClientExploder = 0x3a;       // ':' activateclientexploder / deactivateclientexploder 0084222a / 0084225c
}
