using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// The camera, screen-effect and vision builtins (Docs/T6SoundFxPort.md). Their server side is player state the client reads
// (playerState dof / poison / eFlags2 / otherFlags members) or a server command to the client ("X ..." camera, "(" blur, "W" burn,
// "o" vision set, "s" reset fov), exactly as t6mp builds them; the client's reaction (cgame) is a later task. Each handler is
// transcribed from t6mp (the address is in its banner).
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>The camera command's mode argument ("X &lt;mode&gt; ..."): activate 0/1, position 2 / 4 (vector / entity), look-at 8 / 16
    /// (vector / entity), look-at cleared 32 (cameraactivate 008229d6, camerasetposition 00822b21 / 00822b4d, camerasetlookat
    /// 00822c33 / 00822c63 / 00822c89).</summary>
    const int CameraModePosition = 2, CameraModePositionEntity = 4, CameraModeLookAt = 8, CameraModeLookAtEntity = 0x10, CameraModeLookAtClear = 0x20;

    /// <summary>The time the burn / blur / vision builtins treat as the default or minimum: a vision set's default transition is a second
    /// (setvisionsetforplayer 00844c3e: 0x3e8).</summary>
    const int DefaultVisionSetMilliseconds = 1000;

    /// <summary>The server command type of the player-directed effect commands (the reliable-in-order channel: 6b2920's type argument 1).</summary>
    const int ServerCommandTypeReliable = 1;

    /// <summary>setdepthoffield's near blur lies in [4, 10] (comiss against 00c01024 / 00c6c030; the error prints those bounds).</summary>
    const float DepthOfFieldNearBlurMin = 4.0f, DepthOfFieldNearBlurMax = 10.0f;

    /// <summary>The scale of the viewkick damage: (damage * maxHealth + 50) / 100 (0x32, magic divide 0x51eb851f at 00852cd0..00852cef).</summary>
    const int ViewKickRoundingBias = 0x32, ViewKickDivisor = 100;

    void RegisterScreenEffectBuiltins()
    {
        Method(0x00822970, (g, e) => g.PlayerCmd_CameraActivate(e));
        Method(0x00822a00, (g, e) => g.PlayerCmd_CameraSetPosition(e));
        Method(0x00822b80, (g, e) => g.PlayerCmd_CameraSetLookAt(e));
        Method(0x008255b0, (g, e) => g.PlayerCmd_GetPlayerCameraPos(e));
        Method(0x0058cb00, (g, e) => g.ScrCmd_Ghost(e));
        Method(0x006e7b10, (g, e) => g.ScrCmd_GhostInDemo(e));
        Method(0x006add80, (g, e) => g.ScrCmd_ShowInDemo(e));
        Method(0x00845240, (g, e) => g.PlayerCmd_ResetFov(e));
        Method(0x00855b80, (g, e) => g.GScr_SetBlur(e));
        Method(0x008447f0, (g, e) => g.GScr_StartFadingBlur(e));
        Method(0x0084ecd0, (g, e) => g.GScr_SetBurn(e));
        Method(0x0084ede0, (g, e) => g.GScr_SetElectrified(e));
        Method(0x0084ed70, (g, e) => g.GScr_SetWorldFogActiveBank(e));
        Method(0x0084ef70, (g, e) => g.GScr_StartTanning(e));
        Method(0x0084f030, (g, e) => g.GScr_StopBurning(e));
        Method(0x00850200, (g, e) => g.GScr_SetPoisoned(e, 1));
        Method(0x00850260, (g, e) => g.GScr_SetPoisoned(e, 0));
        Method(0x00843180, (g, e) => g.ScrCmd_SetDrawInfrared(e));
        Method(0x00844d00, (g, e) => g.ScrCmd_SetPlayerOtherFlag(e, T6VisionFlags.InfraredVision));
        Method(0x00844c80, (g, e) => g.ScrCmd_SetPlayerOtherFlag(e, T6VisionFlags.ServerVisionSet));
        Method(0x00844bb0, (g, e) => g.ScrCmd_SetVisionSetForPlayer(e));
        Method(0x00852cb0, (g, e) => g.GScr_ViewKick(e));
        Method(0x008529c0, (g, e) => g.GScr_SetDepthOfField(e));
        Fn(0x00852540, g => g.GScr_Earthquake());
        Fn(0x00842220, g => g.GScr_ClientExploder(false));
        Fn(0x00842250, g => g.GScr_ClientExploder(true));
        Method(0x00909d50, (g, e) => g.ScrCmd_SetFlashBanged(e));
        Method(0x00909e40, (g, e) => g.ScrCmd_GetFlashBangedStrength(e));
    }

    // ===== t6mp 00842220 / 00842250: activateclientexploder(id) / deactivateclientexploder(id) =====
    // The command ": <id>" (the id negated to deactivate) to every client on the reliable channel; the client runs its exploder script.
    void GScr_ClientExploder(bool deactivate)
    {
        int id = GscVm.Scr_GetInt(inst, 0);
        SV_GameSendServerCommand(-1, ServerCommandTypeReliable, T6Printf.Format("%c %i", T6EffectCommands.ClientExploder, deactivate ? -id : id));
    }

    // The actor prologue of the flash methods (00909d5f..00909d85, 00909e4d..00909e71): a class other than 0, or an entity without an actor, is the object
    // error "not an actor".
    uint ActorOfEntref(scr_entref_t entref)
    {
        uint actor = entref.classnum == 0 ? mem.U32(T6GameMemory.Ent(entref.entnum) + GL.gentity_t.actor) : 0;
        if (actor == 0)
            GscVm.Scr_ObjectError(inst, "not an actor");
        return actor;
    }

    // ===== t6mp 00909d50: setflashbanged(on [, strength]) =====
    // An actor method (the dogs): Actor_SetFlashed (004735c0). Actors are not ported, so no entity has one and the prologue's error is the only outcome.
    void ScrCmd_SetFlashBanged(scr_entref_t entref)
    {
        ActorOfEntref(entref);
        throw Trap(0x004735c0, "setflashbanged: Actor_SetFlashed needs actors, which are not ported");
    }

    // ===== t6mp 00909e40: getflashbangedstrength() =====
    // The actor's flash strength (+0xb0c) as a float; the actor prologue as above (no actors: the error).
    void ScrCmd_GetFlashBangedStrength(scr_entref_t entref)
    {
        uint actor = ActorOfEntref(entref);
        GscVm.Scr_AddFloat(inst, mem.F32(actor + 0xb0c));
    }

    // ===== the camera commands (t6mp 00822970 / 00822a00 / 00822b80) =====
    // The player prologue, then "X <mode> ..." to the client's s.clientNum on the reliable channel.
    void SendCameraCommand(uint ent, string text) =>
        SV_GameSendServerCommand(mem.U8(ent + GE.s_clientNum), ServerCommandTypeReliable, text);

    // cameraactivate(bool): "X 0" / "X 1".
    void PlayerCmd_CameraActivate(scr_entref_t entref)
    {
        uint ent = PlayerOfEntref(entref);
        int activate = GscVm.Scr_GetInt(inst, 0) != 0 ? 1 : 0;
        SendCameraCommand(ent, T6Printf.Format("%c %i", T6EffectCommands.Camera, activate));
    }

    // camerasetposition(origin | entity [, angles]): a vector parameter is "X 2 ox oy oz ax ay az" (angles 0 0 0 unless a vector second
    // parameter), an entity "X 4 <entity number>".
    void PlayerCmd_CameraSetPosition(scr_entref_t entref)
    {
        uint ent = PlayerOfEntref(entref);
        if (GscVm.Scr_GetType(inst, 0) == VarType.VAR_VECTOR)
        {
            Span<float> origin = stackalloc float[3];
            Span<float> angles = stackalloc float[3];
            GscVm.Scr_GetVector(inst, 0, origin);
            if (GscVm.Scr_GetNumParam(inst) > 1 && GscVm.Scr_GetType(inst, 1) == VarType.VAR_VECTOR)
                GscVm.Scr_GetVector(inst, 1, angles);
            SendCameraCommand(ent, T6Printf.Format("%c %i %f %f %f %f %f %f", T6EffectCommands.Camera, CameraModePosition,
                origin[0], origin[1], origin[2], angles[0], angles[1], angles[2]));
            return;
        }
        uint target = Scr_GetEntity(0);
        SendCameraCommand(ent, T6Printf.Format("%c %i %i", T6EffectCommands.Camera, CameraModePositionEntity, mem.I32(target + GE.s_number)));
    }

    // camerasetlookat([origin | entity]): no parameter "X 32", a vector "X 8 x y z", an entity "X 16 <entity number>".
    void PlayerCmd_CameraSetLookAt(scr_entref_t entref)
    {
        uint ent = PlayerOfEntref(entref);
        if (GscVm.Scr_GetNumParam(inst) == 0)
        {
            SendCameraCommand(ent, T6Printf.Format("%c %i", T6EffectCommands.Camera, CameraModeLookAtClear));
            return;
        }
        if (GscVm.Scr_GetType(inst, 0) == VarType.VAR_VECTOR)
        {
            Span<float> at = stackalloc float[3];
            GscVm.Scr_GetVector(inst, 0, at);
            SendCameraCommand(ent, T6Printf.Format("%c %i %f %f %f", T6EffectCommands.Camera, CameraModeLookAt, at[0], at[1], at[2]));
            return;
        }
        uint target = Scr_GetEntity(0);
        SendCameraCommand(ent, T6Printf.Format("%c %i %i", T6EffectCommands.Camera, CameraModeLookAtEntity, mem.I32(target + GE.s_number)));
    }

    // ===== t6mp 008255b0: getplayercamerapos() =====
    // G_GetPlayerViewOrigin of the player's playerState (00469d00; its tag / vehicle forms are the existing loud traps).
    void PlayerCmd_GetPlayerCameraPos(scr_entref_t entref)
    {
        uint ent = PlayerOfEntref(entref);
        var position = G_GetPlayerViewOrigin(mem.U32(ent + GE.client));
        GscVm.Scr_AddVector(inst, [position.X, position.Y, position.Z]);
    }

    // ===== t6mp 0058cb00: ghost() =====
    // The ghost eFlag on the entity state and, with a client, on its playerState.
    void ScrCmd_Ghost(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        mem.U32(ent + GE.s_eFlags) |= T6EffectEFlags.Ghost;
        uint client = mem.U32(ent + GE.client);
        if (client != 0)
            mem.U32(client + GL.playerState_s.eFlags) |= T6EffectEFlags.Ghost;
    }

    // ===== retail 005d3410 (t6mp 006e7b10): ghostindemo() =====
    void ScrCmd_GhostInDemo(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        mem.U32(ent + GE.s_lerp + GL.LerpEntityState.eFlags2) |= 0x20000u;
        uint client = mem.U32(ent + GE.client);
        if (client != 0)
            mem.U32(client + GL.playerState_s.eFlags2) |= 0x20000u;
    }

    // ===== retail 005d3480 (t6mp 006add80): showindemo() =====
    void ScrCmd_ShowInDemo(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        mem.U32(ent + GE.s_lerp + GL.LerpEntityState.eFlags2) &= ~0x20000u;
        uint client = mem.U32(ent + GE.client);
        if (client != 0)
            mem.U32(client + GL.playerState_s.eFlags2) &= ~0x20000u;
    }

    // ===== t6mp 00845240: resetfov() =====
    // No entity check at all: the command "s" to the client numbered like the entity reference.
    void PlayerCmd_ResetFov(scr_entref_t entref) =>
        SV_GameSendServerCommand(entref.entnum, ServerCommandTypeReliable, T6Printf.Format("%c", T6EffectCommands.ResetFov));

    // The invalid-client check setblur / setburn share (00855bfd..00855c28, 0084ed23..0084ed4e): the entity must be in use and a client,
    // else the script error "<name>() called on an invalid client entity.\n". Returns the client number.
    int ValidClientEntityNumber(scr_entref_t entref, string builtin)
    {
        uint ent = EntityOfEntref(entref);
        if (ent != 0 && mem.U8(ent + GE.r_inuse) != 0 && mem.U32(ent + GE.client) != 0)
            return mem.I32(ent + GE.s_number);
        GscVm.Scr_Error(inst, $"{builtin}() called on an invalid client entity.\n", false);
        return -1;
    }

    // ===== t6mp 00855b80: setblur(blur, seconds) =====
    // The time (param 1) and the blur (param 0) are range checked ("Time must be positive" is reported on parameter 1 and
    // "Blur value must be greater than 0" on parameter 0); the command "( <ms> <blur> 0 1" goes to the client.
    void GScr_SetBlur(scr_entref_t entref)
    {
        float blur = (float)GscVm.Scr_GetFloat(inst, 0);
        float seconds = (float)GscVm.Scr_GetFloat(inst, 1);
        if (0.0f > seconds)
            GscVm.Scr_ParamError(inst, 1, "Time must be positive");
        int milliseconds = T6PmoveMath.Cvttss2si(seconds * PlayerScriptBits.MillisecondsPerSecond);
        if (0.0f > blur)
            GscVm.Scr_ParamError(inst, 0, "Blur value must be greater than 0");
        int client = ValidClientEntityNumber(entref, "setblur");
        SV_GameSendServerCommand(client, ServerCommandTypeReliable,
            T6Printf.Format("%c %i %f %i %i", T6EffectCommands.SetBlur, milliseconds, (double)blur, 0, 1));
    }

    // ===== t6mp 008447f0 (t6zm 00842b20): startfadingblur(blur, seconds) =====
    // setblur's checks in the same order (and its invalid-client message, "setblur() called on an invalid client
    // entity."); the command "d <ms> <blur>" (CG_StartFadingBlurServerCommand) goes to the client.
    void GScr_StartFadingBlur(scr_entref_t entref)
    {
        float blur = (float)GscVm.Scr_GetFloat(inst, 0);
        float seconds = (float)GscVm.Scr_GetFloat(inst, 1);
        if (0.0f > seconds)
            GscVm.Scr_ParamError(inst, 1, "Time must be positive");
        int milliseconds = T6PmoveMath.Cvttss2si(seconds * PlayerScriptBits.MillisecondsPerSecond);
        if (0.0f > blur)
            GscVm.Scr_ParamError(inst, 0, "Blur value must be greater than 0");
        int client = ValidClientEntityNumber(entref, "setblur");
        SV_GameSendServerCommand(client, ServerCommandTypeReliable, T6Printf.Format("%c %i %f", 0x64, milliseconds, (double)blur));
    }

    // ===== t6mp 0084ecd0: setburn(seconds) =====
    // "Time must be positive" is reported on parameter 1 (retail's own index); the command "W <ms>".
    void GScr_SetBurn(scr_entref_t entref)
    {
        float seconds = (float)GscVm.Scr_GetFloat(inst, 0);
        if (0.0f > seconds)
            GscVm.Scr_ParamError(inst, 1, "Time must be positive");
        int milliseconds = T6PmoveMath.Cvttss2si(seconds * PlayerScriptBits.MillisecondsPerSecond);
        int client = ValidClientEntityNumber(entref, "setburn");
        SV_GameSendServerCommand(client, ServerCommandTypeReliable, T6Printf.Format("%c %i", T6EffectCommands.SetBurn, milliseconds));
    }

    // ===== retail 005daf40 (t6mp 0084ede0): setelectrified(seconds) =====
    void GScr_SetElectrified(scr_entref_t entref)
    {
        float seconds = (float)GscVm.Scr_GetFloat(inst, 0);
        if (0.0f > seconds)
            GscVm.Scr_ParamError(inst, 1, "Time must be positive");
        int milliseconds = T6PmoveMath.Cvttss2si(seconds * PlayerScriptBits.MillisecondsPerSecond);
        int client = ValidClientEntityNumber(entref, "setelectrified");
        SV_GameSendServerCommand(client, ServerCommandTypeReliable, T6Printf.Format("%c %i", (int)'Y', milliseconds));
    }

    // ===== t6mp 0084ed70 (t6zm 0084d8a0, the same body): setworldfogactivebank(bank) =====
    // Scr_GetInt(0) first, then the invalid-client check (its own name in the message, 0bd1878); the command "r <bank>"
    // (CG_DeployServerCommand 'r': refdef.worldFogMode).
    void GScr_SetWorldFogActiveBank(scr_entref_t entref)
    {
        int bank = GscVm.Scr_GetInt(inst, 0);
        int client = ValidClientEntityNumber(entref, "setworldfogactivebank");
        SV_GameSendServerCommand(client, ServerCommandTypeReliable, T6Printf.Format("%c %i", T6EffectCommands.SetWorldFogActiveBank, bank));
    }

    // eFlags2 of the entity: the client's playerState (+0x100) when it has one, else the entity state (+8).
    ref uint EntityEFlags2(uint ent)
    {
        uint client = mem.U32(ent + GE.client);
        return ref client != 0 ? ref mem.U32(client + GL.playerState_s.eFlags2) : ref mem.U32(ent + GE.s_lerp + (uint)GL.LerpEntityState.eFlags2);
    }

    // ===== t6mp 0084ef70 / 0084f030: starttanning() / stopburning() =====
    void GScr_StartTanning(scr_entref_t entref) => EntityEFlags2(EntityOfEntref(entref)) |= T6EffectEFlags2.Tanning;

    void GScr_StopBurning(scr_entref_t entref) => EntityEFlags2(EntityOfEntref(entref)) &= ~T6EffectEFlags2.Tanning;

    // ===== t6mp 00850200 / 00850260: startpoisoning() / stoppoisoning() =====
    // ps.poisoned = 1 / 0 for a client; any other entity is the script error "USAGE: Must be called on a client\n".
    void GScr_SetPoisoned(scr_entref_t entref, int poisoned)
    {
        uint ent = EntityOfEntref(entref);
        uint client = mem.U32(ent + GE.client);
        if (client == 0)
            GscVm.Scr_Error(inst, "USAGE: Must be called on a client\n", false);
        mem.I32(client + GL.playerState_s.poisoned) = poisoned;
    }

    // ===== t6mp 00843180: setdrawinfrared(bool) =====
    // Any entity (the class check only): eFlags2 of the entity state gains / loses the draw-infrared bit.
    void ScrCmd_SetDrawInfrared(scr_entref_t entref)
    {
        if (entref.classnum != 0)
            GscVm.Scr_ObjectError(inst, "not an entity");
        uint ent = T6GameMemory.Ent(entref.entnum);
        uint flags = mem.U32(ent + GE.s_lerp + (uint)GL.LerpEntityState.eFlags2);
        flags = GscVm.Scr_GetInt(inst, 0) != 0 ? flags | T6EffectEFlags2.DrawInfrared : flags & ~T6EffectEFlags2.DrawInfrared;
        mem.U32(ent + GE.s_lerp + (uint)GL.LerpEntityState.eFlags2) = flags;
    }

    // ===== t6mp 00844d00 / 00844c80: setinfraredvision(bool) / useservervisionset(bool) =====
    // The player prologue; playerState.otherFlags gains / loses the bit.
    void ScrCmd_SetPlayerOtherFlag(scr_entref_t entref, uint flag)
    {
        uint ent = PlayerOfEntref(entref);
        bool on = GscVm.Scr_GetInt(inst, 0) != 0;
        uint client = mem.U32(ent + GE.client);
        if (on)
            mem.U32(client + GL.playerState_s.otherFlags) |= flag;
        else
            mem.U32(client + GL.playerState_s.otherFlags) &= ~flag;
    }

    // ===== t6mp 00844bb0: setvisionsetforplayer(name [, seconds]) =====
    // The player prologue; one parameter is a second, two are seconds * 1000 (x87 product, truncated), any other count the script
    // error "Incorrect number of parameters.\n" (0 ms); the command "o <name> <ms>".
    void ScrCmd_SetVisionSetForPlayer(scr_entref_t entref)
    {
        uint ent = PlayerOfEntref(entref);
        int milliseconds;
        switch (GscVm.Scr_GetNumParam(inst))
        {
            case 1:
                milliseconds = DefaultVisionSetMilliseconds;
                break;
            case 2:
                milliseconds = T6PmoveMath.Ftol(GscVm.Scr_GetFloat(inst, 1) * PlayerScriptBits.MillisecondsPerSecond);                     // _ftol2 (00a74ee0): the indefinite for NaN / overflow
                break;
            default:
                GscVm.Scr_Error(inst, "Incorrect number of parameters.\n", false);
                milliseconds = 0;
                break;
        }
        string name = ParamString(0);
        SendCameraCommand(ent, T6Printf.Format("%c %s %d", T6EffectCommands.SetVisionSetForPlayer, name, milliseconds));
    }

    // ===== t6mp 00852cb0: viewkick(damage, origin) =====
    // The strict player prologue. client.damage_blood = (damage * maxHealth + 50) / 100 (a negative result is the script error
    // "viewkick: damage %g < 0\n" with parameter 0 as a float); client.damage_from = the player's origin minus the parameter.
    void GScr_ViewKick(scr_entref_t entref)
    {
        uint ent = StrictPlayerOfEntref(entref);
        uint client = mem.U32(ent + GE.client);
        int damage = GscVm.Scr_GetInt(inst, 0);
        int scaled = unchecked(damage * mem.I32(ent + GE.maxHealth) + ViewKickRoundingBias) / ViewKickDivisor;
        mem.I32(client + (uint)GC.AfterSess(GL.gclient_t.damage_blood)) = scaled;
        if (scaled < 0)
            GscVm.Scr_Error(inst, T6Printf.Format("viewkick: damage %g < 0\n", GscVm.Scr_GetFloat(inst, 0)), false);
        Span<float> origin = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 1, origin);
        uint from = client + (uint)GC.AfterSess(GL.gclient_t.damage_from);
        for (uint i = 0; i < 3; ++i)
            mem.F32(from + i * 4) = mem.F32(client + GL.playerState_s.origin + i * 4) - origin[(int)i];
    }

    // ===== t6mp 008529c0: setdepthoffield(nearStart, nearEnd, farStart, farEnd, nearBlur, farBlur) =====
    // The strict player prologue; six floats. Range errors on their own parameter: the four distances >= 0, the near blur in [4, 10],
    // the far blur in [0, near blur]. A near start at or beyond the near end disables the near field (both 0). A far field with a
    // non-zero blur needs far start >= near end (the possibly zeroed one); a far start at or beyond the far end, or a zero far blur,
    // disables the far field (both 0). The six values go to the playerState (dofNearStart .. dofFarBlur).
    void GScr_SetDepthOfField(scr_entref_t entref)
    {
        uint ent = StrictPlayerOfEntref(entref);
        float nearStart = (float)GscVm.Scr_GetFloat(inst, 0);
        float nearEnd = (float)GscVm.Scr_GetFloat(inst, 1);
        float farStart = (float)GscVm.Scr_GetFloat(inst, 2);
        float farEnd = (float)GscVm.Scr_GetFloat(inst, 3);
        float nearBlur = (float)GscVm.Scr_GetFloat(inst, 4);
        float farBlur = (float)GscVm.Scr_GetFloat(inst, 5);
        if (0.0f > nearStart)
            GscVm.Scr_ParamError(inst, 0, "near start must be >= 0");
        if (0.0f > nearEnd)
            GscVm.Scr_ParamError(inst, 1, "near end must be >= 0");
        if (0.0f > farStart)
            GscVm.Scr_ParamError(inst, 2, "far start must be >= 0");
        if (0.0f > farEnd)
            GscVm.Scr_ParamError(inst, 3, "far end must be >= 0");
        if (DepthOfFieldNearBlurMin > nearBlur || nearBlur > DepthOfFieldNearBlurMax)
            GscVm.Scr_ParamError(inst, 4, T6Printf.Format("near blur should be between %g and %g", (double)DepthOfFieldNearBlurMin, (double)DepthOfFieldNearBlurMax));
        if (0.0f > farBlur || farBlur > nearBlur)
            GscVm.Scr_ParamError(inst, 5, T6Printf.Format("far blur should be >= %g and <= near blur", 0.0));
        if (nearStart >= nearEnd)
            nearStart = nearEnd = 0.0f;
        if (farStart >= farEnd || farBlur == 0.0f)
        {
            farStart = farEnd = 0.0f;
        }
        else if (nearEnd > farStart)
        {
            GscVm.Scr_ParamError(inst, 2, "far start must be >= near end, or far depth of field should be disabled with far start >= far end or far blur == 0");
        }
        uint client = mem.U32(ent + GE.client);
        mem.F32(client + GL.playerState_s.dofNearStart) = nearStart;
        mem.F32(client + GL.playerState_s.dofNearEnd) = nearEnd;
        mem.F32(client + GL.playerState_s.dofFarStart) = farStart;
        mem.F32(client + GL.playerState_s.dofFarEnd) = farEnd;
        mem.F32(client + GL.playerState_s.dofNearBlur) = nearBlur;
        mem.F32(client + GL.playerState_s.dofFarBlur) = farBlur;
    }

    // ===== t6mp 00852540: earthquake(scale, seconds, origin, radius [, player]) =====
    // scale and radius must be positive (parameters 0 and 3), the duration (seconds * 1000, rounded to the nearest integer) positive
    // (parameter 1). An EV_EARTHQUAKE temp entity at the origin carries scale, radius and duration in the lerp union; with a player
    // parameter the event is hidden from every client but that player.
    void GScr_Earthquake()
    {
        float scale = (float)GscVm.Scr_GetFloat(inst, 0);
        float product = (float)(GscVm.Scr_GetFloat(inst, 1) * PlayerScriptBits.MillisecondsPerSecond);
        int duration = (int)Math.Round(product + FloatToIntRoundingBias, MidpointRounding.ToEven);
        Span<float> origin = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 2, origin);
        float radius = (float)GscVm.Scr_GetFloat(inst, 3);
        if (!(0.0f < scale) && !float.IsNaN(scale))
            GscVm.Scr_ParamError(inst, 0, "Scale must be greater than 0");
        if (duration <= 0)
            GscVm.Scr_ParamError(inst, 1, "duration must be greater than 0");
        if (!(0.0f < radius) && !float.IsNaN(radius))
            GscVm.Scr_ParamError(inst, 3, "Radius must be greater than 0");
        uint player = GscVm.Scr_GetNumParam(inst) >= 5 ? Scr_GetEntity(4) : 0;
        uint temp = G_TempEntity(origin, T6Event.EV_EARTHQUAKE);
        uint payload = temp + GE.s_lerp + (uint)GL.LerpEntityState.u;
        mem.F32(payload) = scale;
        mem.F32(payload + 4) = radius;
        mem.I32(payload + 8) = duration;
        if (player != 0 && mem.U32(player + GE.client) != 0)
        {
            EventHideFromAll(temp);
            EventShowToClient(temp, mem.I32(mem.U32(player + GE.client) + GL.playerState_s.clientNum));
        }
    }
}
