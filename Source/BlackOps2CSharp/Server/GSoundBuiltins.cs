using T6.Content;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// The sound and rumble builtins (Docs/T6SoundFxPort.md). The SERVER side of retail audio is bookkeeping only: a sound is an event
// entity (G_TempEntity + G_Sound / G_SoundAtPosition) or entity state (loopSoundId / loopSoundFade) carrying the alias HASH
// (SND_HashName, t6mp 00654b90: no configstring), a local sound a server command to the client ('B' / 'C'), a rumble an event
// carrying a rumble configstring index (G_RumbleIndex, 00444ba0). The client plays them (CG_EntityEvent, t6mp 004ef450).
// Every handler is transcribed from t6mp (the address is in its banner).
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>The longest fade playloopsound / stoploopsound accept, in seconds (comiss against 00bfcf68 = 32.0).</summary>
    const float LoopSoundMaxFadeSeconds = 32.0f;

    /// <summary>Milliseconds per second as the fade scale: playloopsound multiplies by 00c163dc (1000.0), stoploopsound by 00c2e030
    /// (-1000.0: a negative fade is a fade OUT).</summary>
    const float LoopSoundFadeInScale = 1000.0f, LoopSoundFadeOutScale = -1000.0f;

    /// <summary>How long a stopped loop sound keeps broadcasting so the clients see the fade-out (stoploopsound 0084a35c: level.time +
    /// 0x12c).</summary>
    const int LoopSoundStopBroadcastMilliseconds = 300;

    /// <summary>The server-side configstring index of the first tag name (G_TagIndex 006199e0: CS_TAGS 0xa41, 63 entries).</summary>
    const int CS_TAGS = 0xa41, MaxTagNames = 0x40;

    /// <summary>ENTITYNUM_NONE (0x3fe): the "owner" of a sound that has no entity (G_SoundAtPosition 004051ec).</summary>
    const ushort EntityNumNone = 0x3fe;

    /// <summary>The one registration the server builtin table calls for the sound, rumble, FX, camera and screen-effect builtins.</summary>
    void RegisterSoundFxBuiltins()
    {
        RegisterSoundBuiltins();
        RegisterScreenEffectBuiltins();
        RegisterFxBuiltins();
    }

    void RegisterSoundBuiltins()
    {
        Method(0x00849e50, (g, e) => g.ScrCmd_PlaySound(e));                                    // playsound, playsoundasmaster (one handler)
        Method(0x00849e90, (g, e) => g.ScrCmd_PlaySoundWithNotify(e));
        Method(0x00849f00, (g, e) => g.ScrCmd_PlaySoundOnTag(e));
        Method(0x0084a0d0, (g, e) => g.ScrCmd_PlayBattleChatterToTeam(e));
        Method(0x00842de0, (g, e) => g.ScrCmd_PlaySoundToPlayer(e));
        Method(0x0084a270, (g, e) => g.ScrCmd_PlayLoopSound(e));
        Method(0x0084a340, (g, e) => g.ScrCmd_StopLoopSound(e));
        Method(0x0084a400, (g, e) => g.ScrCmd_StopSounds(e));
        Method(0x00828240, (g, e) => g.PlayerCmd_PlayLocalSound(e, T6EffectCommands.PlayLocalSound));
        Method(0x00828300, (g, e) => g.PlayerCmd_PlayLocalSound(e, T6EffectCommands.StopLocalSound));
        Fn(0x008412f0, g => g.GScr_PlaySoundAtPosition());
        Fn(0x00849e30, g => g.GScr_SoundGetPlaybackTime());
        Fn(0x00849e00, g => g.GScr_SoundExists());
        Method(0x0084a4c0, (g, e) => g.ScrCmd_PlayRumbleOnEntity(e, T6Event.EV_PLAY_RUMBLE_ON_ENT));
        Method(0x0084a520, (g, e) => g.ScrCmd_PlayRumbleOnEntity(e, T6Event.EV_PLAY_RUMBLELOOP_ON_ENT));
        Method(0x0084a540, (g, e) => g.ScrCmd_StopRumble(e));
        Fn(0x00853d10, g => g.GScr_PlayRumbleOnPosition(T6Event.EV_PLAY_RUMBLE_ON_POS));
        Fn(0x00853d20, g => g.GScr_PlayRumbleOnPosition(T6Event.EV_PLAY_RUMBLELOOP_ON_POS));
        Fn(0x00853d30, g => g.GScr_StopAllRumbles());
        RegisterSoundScriptBuiltins();   // GSoundScriptBuiltins.cs: soundfade, the common getweaponprojexplosionsound
    }

    // ===== t6mp 00654b90 through 00651f20: the alias hash of parameter 0 =====
    uint SoundAliasParam(uint index) => T6SndHash.SND_HashName(B(ParamString(index)));

    // ===== t6mp 006199e0: G_TagIndex(name) =====
    // The tag name's slot among configstrings 0xa41.. (63 slots, lowercase match), created when missing; "" is 0.
    public int G_TagIndex(string name) => G_FindConfigstringIndex(name, CS_TAGS, MaxTagNames, true, null);

    // ===== t6mp 004057e0: G_Sound(ent, soundId, 0, tagIndex) =====
    // Nothing for sound id 0. Else an EV_SOUND_ALIAS temp entity at the entity's origin, broadcast, carrying the alias hash
    // (s.loopSoundId, +0x84), the entity number (s.otherEntityNum, +0xde) and the tag index (+0xa0); returned.
    public uint G_Sound(uint ent, uint soundId, int tagIndex)
    {
        if (soundId == 0)
            return 0;
        Span<float> origin = stackalloc float[3];
        for (uint i = 0; i < 3; ++i)
            origin[(int)i] = mem.F32(ent + GE.r_currentOrigin + i * 4);
        uint temp = G_TempEntity(origin, T6Event.EV_SOUND_ALIAS);
        mem.U8(temp + GE.r_svFlags) |= T6SvFlags.Broadcast;
        mem.U32(temp + GL.entityState_s.loopSoundId) = soundId;
        mem.U16(temp + GL.entityState_s.otherEntityNum) = (ushort)mem.I32(ent + GE.s_number);
        mem.I32(temp + GL.entityState_s.un3) = tagIndex;
        return temp;
    }

    // ===== t6mp 004051d0: G_SoundAtPosition(origin, soundId) =====
    public uint G_SoundAtPosition(ReadOnlySpan<float> origin, uint soundId)
    {
        if (soundId == 0)
            return 0;
        uint temp = G_TempEntity(origin, T6Event.EV_SOUND_ALIAS);
        mem.U8(temp + GE.r_svFlags) |= T6SvFlags.Broadcast;
        mem.U32(temp + GL.entityState_s.loopSoundId) = soundId;
        mem.U16(temp + GL.entityState_s.otherEntityNum) = EntityNumNone;
        return temp;
    }

    // entityState_s.clientMask (+0xbc): the clients that must NOT process the event (bit set = hidden from that client).
    void EventHideFromAll(uint temp) => mem.U32(temp + GL.entityState_s.clientMask) = 0xffffffffu;

    void EventShowToClient(uint temp, int clientNum) =>
        mem.U32(temp + GL.entityState_s.clientMask + (uint)(clientNum >> 5) * 4) &= ~(1u << (clientNum & 0x1f));

    // ===== t6mp 00849e50: playsound(alias) / playsoundasmaster(alias) =====
    // The alias hash, then the event entity at the entity's origin.
    void ScrCmd_PlaySound(scr_entref_t entref)
    {
        uint soundId = SoundAliasParam(0);
        G_Sound(EntityOfEntref(entref), soundId, 0);
    }

    // ===== t6zm 008489b0 / t6mp 00849e90: playsoundwithnotify(alias [, notify]) =====
    // Both products use the same handler contract; builtin keys retain the MP addresses.
    void ScrCmd_PlaySoundWithNotify(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        uint alias = GscVm.Scr_GetNumParam(inst) >= 1 ? SoundAliasParam(0) : 0;
        ushort notify = GscVm.Scr_GetNumParam(inst) >= 2 ? (ushort)GscVm.Scr_GetConstString(inst, 1) : (ushort)0;
        if (ent != 0 && alias != 0) G_PlaySoundAliasWithNotify(ent, alias, notify);
    }

    // ===== t6zm 004d22b0 / t6mp 00547f00 =====
    // This producer does not set SVF_BROADCAST (unlike G_Sound). A notify sound is
    // event 5, carrying the alias and owner entity so the actual client playback
    // owner can report its length with "sl". Registration itself queries no bank.
    public uint G_PlaySoundAliasWithNotify(uint ent, uint alias, ushort notify)
    {
        uint temp = 0;
        if (alias != 0)
        {
            Span<float> origin = stackalloc float[3];
            for (uint i = 0; i < 3; ++i) origin[(int)i] = mem.F32(ent + GE.r_currentOrigin + i * 4);
            temp = G_TempEntity(origin, notify != 0 ? T6Event.EV_SOUND_ALIAS_NOTIFY : T6Event.EV_SOUND_ALIAS);
            mem.U32(temp + GL.entityState_s.loopSoundId) = alias;
            mem.U16(temp + GL.entityState_s.otherEntityNum) = (ushort)mem.I32(ent + GE.s_number);
            mem.I32(temp + GL.entityState_s.un3) = 0;
        }
        if (notify != 0) G_RegisterSoundWait(ent, alias, notify);
        return temp;
    }

    // ===== t6zm 0085c580 / t6mp 0085d850 =====
    // Keep the incoming string alive while notifying a replaced wait. The frame
    // owner in GMain consumes duration=-1 using retail's 5000 ms timeout, unless
    // a real client reports a longer duration. No completion is emitted here
    // except the retail replacement notification for an existing wait.
    void G_RegisterSoundWait(uint ent, uint alias, ushort notify)
    {
        uint wait = ent + (uint)GL.gentity_t.snd_wait;
        ushort retained = 0;
        sl.Scr_SetString(ref retained, notify);
        try
        {
            ushort previous = mem.U16(wait);
            if (previous != 0)
            {
                GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, previous, 0);
                if (mem.U8(wait + 8) == 0)
                {
                    sl.Scr_SetString(ref retained, 0);
                    string targetname = mem.U16(ent + GE.targetname) == 0 ? "<undefined>" : S(sl.SL_ConvertToString(mem.U16(ent + GE.targetname)));
                    GscVm.Scr_Error(inst, T6Printf.Format(
                        "issued a second playsound with notification string before the first finished on entity %i classname %s targetname %s location %g %g %g old string %s at time %i new string %s at time %i\n",
                        mem.I32(ent + GE.s_number), S(sl.SL_ConvertToString(mem.U16(ent + GE.classname))), targetname,
                        (double)mem.F32(ent + GE.r_currentOrigin), (double)mem.F32(ent + GE.r_currentOrigin + 4), (double)mem.F32(ent + GE.r_currentOrigin + 8),
                        S(sl.SL_ConvertToString(mem.U16(wait))), mem.I32(wait + 0xc), S(sl.SL_ConvertToString(notify)), level_time), false);
                }
            }
            sl.Scr_SetString(ref mem.U16(wait), retained);
        }
        finally { sl.Scr_SetString(ref retained, 0); }
        mem.U32(wait + 4) = alias;
        mem.U8(wait + 8) = 1;
        mem.I32(wait + 0xc) = svs_time;
        mem.I32(wait + 0x10) = -1;
    }

    // ===== t6mp Cmd_SetSoundLength_f (004779c0); server reference 0058c980 =====
    // Only a greater duration updates the wait and restarts its baseline. Retail
    // accepts the entity number and integer duration, without alias fabrication.
    void Cmd_SetSoundLength_f(string[] args)
    {
        if (args.Length != 3)
            throw Com_Error(1, $"\u0015'sl' client command received with {args.Length} parameters instead of 3");
        uint entity = unchecked((uint)Atoi(args[1]));
        if (entity >= 0x400)
            throw Com_Error(1, $"\u0015'sl' client command received with entnum {unchecked((int)entity)}");
        int duration = Atoi(args[2]);
        uint wait = T6GameMemory.Ent((int)entity) + (uint)GL.gentity_t.snd_wait;
        if (mem.I32(wait + 0x10) < duration)
        {
            mem.I32(wait + 0x10) = duration;
            mem.I32(wait + 0xc) = svs_time;
        }
    }

    // ===== t6mp 00849f00: playsoundontag(alias [, tag]) =====
    // The entity, the hash of parameter 0 (none without parameters: nothing plays), and with a second parameter the lowercase tag name:
    // a non-empty one must exist on the entity's model (the server DObj's bone lookup, 00678630: "tag '%s' does not exist on entity with
    // model '%s'" on parameter 1), its index is the tag's configstring (G_TagIndex).
    void ScrCmd_PlaySoundOnTag(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        uint soundId = 0;
        int tagIndex = 0;
        if (GscVm.Scr_GetNumParam(inst) >= 1)
            soundId = SoundAliasParam(0);
        if (GscVm.Scr_GetNumParam(inst) >= 2)
        {
            ushort tag = (ushort)GscVm.Scr_GetConstLowercaseString(inst, 1);
            if (tag != scr_const["tag_origin"])
                CheckEntityTag(ent, tag, 1);
            tagIndex = G_TagIndex(S(sl.SL_ConvertToString(tag)));
        }
        if (ent != 0 && soundId != 0)
            G_Sound(ent, soundId, tagIndex);
    }

    // (tag_origin, scr_const member 137 / t6mp 024e569a, is never checked: every entity has it.)
    // The tag-exists check the tag-linked effects share (playsoundontag 00849f4c..00849faa, playfxontag 00850cb3..00850d07): the server DObj
    // of the entity must have the bone, else the parameter error "tag '%s' does not exist on entity with model '%s'" (the DObj debug dump
    // 00693940 only prints under a dvar).
    void CheckEntityTag(uint ent, ushort tagName, uint paramIndex)
    {
        if (SV_DObjGetBoneIndex(ent, tagName) >= 0)
            return;
        string model = SV_GetConfigstring(0x436 + mem.U16(ent + GE.model));                      // 006440c0: CS_MODELS + model index
        GscVm.Scr_ParamError(inst, paramIndex, $"tag '{S(sl.SL_ConvertToString(tagName))}' does not exist on entity with model '{model}'");
    }

    // ===== t6mp 00678630: SV_DObjGetBoneIndex(ent, tagName) =====
    // The entity's server DObj (Com_GetServerDObj 00459e30; none: -1), then
    // DObjGetBoneIndex's first matching name across the authored model list.
    int SV_DObjGetBoneIndex(uint ent, ushort tagName)
    {
        var dobj = Com_GetServerDObj(mem.I32(ent + GE.s_number));
        if (dobj is null || tagName == 0) return -1;
        string name = S(sl.SL_ConvertToString(tagName));
        int offset = 0;
        foreach (uint header in dobj.Models)
        {
            var model = PoseSampler.Model(header);
            int index = model.Bones.FindIndex(b => b.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (index >= 0) return offset + index;
            offset += model.Bones.Count;
        }
        return -1;
    }

    // DObj's bone index spans the model list. Player poses already include the authored
    // parent-model/tag transforms; nonanimated entity models use their authored bind pose.
    T6DObjAnimMat ServerDObjBoneSample(uint ent, int index)
    {
        var dobj = Com_GetServerDObj(mem.I32(ent + GE.s_number))
            ?? throw Trap(0x00631b30, "G_CalcTagParentAxis: a linked tag has no server DObj.");
        if (mem.U32(ent + GE.client) != 0) UpdatePlayerPose(ent, dobj);
        var poses = PlayerDObjRawPoses(dobj);
        for (int modelIndex = 0; modelIndex < dobj.Models.Length; ++modelIndex)
        {
            var model = PoseSampler.Model(dobj.Models[modelIndex]);
            if (index < model.Bones.Count)
            {
                if (index < 0) break;
                return poses[modelIndex][index];
            }
            index -= model.Bones.Count;
        }
        throw Trap(0x00631b30, "G_CalcTagParentAxis: linked bone index is outside the server DObj.");
    }

    // ===== t6mp 0084a0d0: playbattlechattertoteam(alias, alias2, team [, excludedPlayer]) =====
    // An EV_SOUND_BATTLECHAT_ALIAS temp entity at the entity's origin carrying both alias hashes (+0x84, +0xa0); every client is hidden
    // from it (clientMask = all) except the clients on the team. The optional fourth parameter must be a player (nothing else reads it).
    void ScrCmd_PlayBattleChatterToTeam(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        Span<float> origin = stackalloc float[3];
        for (uint i = 0; i < 3; ++i)
            origin[(int)i] = mem.F32(ent + GE.r_currentOrigin + i * 4);
        uint temp = G_TempEntity(origin, T6Event.EV_SOUND_BATTLECHAT_ALIAS);
        mem.U8(temp + GE.r_svFlags) |= T6SvFlags.Broadcast;
        mem.U32(temp + GL.entityState_s.loopSoundId) = SoundAliasParam(0);
        mem.U32(temp + GL.entityState_s.un3) = SoundAliasParam(1);
        int team = Scr_GetTeam(2);
        if (GscVm.Scr_GetNumParam(inst) >= 4)
        {
            uint excluded = Scr_GetEntity(3);
            if (mem.U32(excluded + GE.client) == 0)
                GscVm.Scr_ObjectError(inst, $"entity {mem.I32(excluded + GE.s_number)} is not a player");
        }
        EventHideFromAll(temp);
        for (int i = 0; i < level_maxclients; ++i)
        {
            uint other = T6GameMemory.Ent(i);
            if (mem.U8(other + GE.r_inuse) != 0 && mem.I32(mem.U32(other + GE.client) + ClientSessTeam) == team)
                EventShowToClient(temp, mem.I32(other + GE.s_number));
        }
    }

    // ===== t6mp 00842de0: playsoundtoplayer(alias, player) =====
    // Parameter 1 must be a player; the sound is the ordinary G_Sound event hidden from every client but that player.
    void ScrCmd_PlaySoundToPlayer(scr_entref_t entref)
    {
        uint player = Scr_GetEntity(1);
        if (mem.U32(player + GE.client) == 0)
            GscVm.Scr_ObjectError(inst, $"entity {mem.I32(player + GE.s_number)} is not a player");
        uint ent = EntityOfEntref(entref);
        uint temp = G_Sound(ent, SoundAliasParam(0), 0);
        if (temp != 0)
        {
            EventHideFromAll(temp);
            EventShowToClient(temp, mem.I32(player + GE.s_number));
        }
    }

    // ===== t6mp 0084a270: playloopsound(alias [, fadeSeconds]) =====
    // The entity is made visible (SVF_NOCLIENT cleared), its broadcast time -1 (always), s.loopSoundId the alias hash and
    // s.loopSoundFade the fade in milliseconds (truncated; 0 without the second parameter). A fade outside 0..32 seconds is a parameter
    // error on parameter 1.
    void ScrCmd_PlayLoopSound(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        mem.U8(ent + GE.r_svFlags) &= unchecked((byte)~T6SvFlags.NoClient);
        mem.I32(ent + GL.gentity_t.r + (uint)GL.entityShared_t.broadcastTime) = -1;
        mem.U32(ent + GL.entityState_s.loopSoundId) = SoundAliasParam(0);
        int fade = 0;
        if (GscVm.Scr_GetNumParam(inst) == 2)
        {
            float seconds = (float)GscVm.Scr_GetFloat(inst, 1);
            if (0.0f > seconds || seconds > LoopSoundMaxFadeSeconds)
                GscVm.Scr_ParamError(inst, 1, T6Printf.Format("playloopsound: invalid fade value %f. it must be between 0 and 32 seconds.", (double)seconds));
            fade = T6PmoveMath.Cvttss2si(seconds * LoopSoundFadeInScale);
        }
        mem.U16(ent + GL.entityState_s.loopSoundFade) = (ushort)fade;
    }

    // ===== t6mp 0084a340: stoploopsound([fadeSeconds]) =====
    // The entity keeps broadcasting for 300 ms. Without a parameter the loop id is cleared and the fade is 0; with one the loop stays and
    // the fade is the NEGATIVE milliseconds (a fade out), the same 0..32 s check on parameter 0.
    void ScrCmd_StopLoopSound(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        mem.I32(ent + GL.gentity_t.r + (uint)GL.entityShared_t.broadcastTime) = level_time + LoopSoundStopBroadcastMilliseconds;
        if (GscVm.Scr_GetNumParam(inst) == 0)
        {
            mem.U32(ent + GL.entityState_s.loopSoundId) = 0;
            mem.U16(ent + GL.entityState_s.loopSoundFade) = 0;
            return;
        }
        float seconds = (float)GscVm.Scr_GetFloat(inst, 0);
        if (0.0f > seconds || seconds > LoopSoundMaxFadeSeconds)
            GscVm.Scr_ParamError(inst, 0, T6Printf.Format("stoploopsound: invalid fade value %f. it must be between 0 and 32 seconds.", (double)seconds));
        mem.U16(ent + GL.entityState_s.loopSoundFade) = (ushort)T6PmoveMath.Cvttss2si(seconds * LoopSoundFadeOutScale);
    }

    // ===== t6mp 0084a400: stopsounds() =====
    void ScrCmd_StopSounds(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        mem.U8(ent + GE.r_svFlags) &= unchecked((byte)~T6SvFlags.NoClient);
        G_AddEvent(ent, T6Event.EV_STOPSOUNDS, 0);
    }

    // ===== t6mp 00828240 / 00828300: playlocalsound(alias) / stoplocalsound(alias) =====
    // The player prologue; the server command "<'B' | 'C'> <alias hash>" to that client, and with g_broadcastLocalSound also to every
    // spectator following it (G_SpectatorsSendServerCommand, 005e2090).
    void PlayerCmd_PlayLocalSound(scr_entref_t entref, int command)
    {
        PlayerOfEntref(entref);
        string text = $"{CommandChar(command)} {(int)SoundAliasParam(0)}";
        SV_GameSendServerCommand(entref.entnum, 0, text);
        if (DvarBoolOrFalse("g_broadcastLocalSound"))
            SendToSpectatorsOf(entref.entnum, 0, text);
    }

    // ===== t6mp 008412f0: playsoundatposition(alias, origin) =====
    // The origin must lie in the map's network range (Vec3InMapRange, else the script error of Scr_MapRangeError), then a sound event
    // there with no owner entity.
    void GScr_PlaySoundAtPosition()
    {
        Span<float> origin = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 1, origin);
        if (!Vec3InMapRange(origin))
            Scr_MapRangeError("sound", origin);
        G_SoundAtPosition(origin, SoundAliasParam(0));
    }

    // ===== t6mp 00849e30: soundgetplaybacktime(alias) =====
    // Scr_AddInt(SND_GetPlaybackTime(name)) (004796a0): the longest playback time, in milliseconds, of the sounds of the alias's
    // list (streamed + 500, resident + 250; 0 for a variant without an asset), or -1 when there is no list. The list comes from the
    // process's loaded sound banks (SND_BankAliasLookup 00913ea0 walks the bank table at 02eeaf10), which only a client with a sound
    // system fills (SND_ShouldInit): a listen host answers from the client's banks, a dedicated server -1 for every alias.
    // ISoundAliasDatabase is the seam; T6SndProcessAliases (the default) answers from the database's T6SndDatabaseSession.
    void GScr_SoundGetPlaybackTime() =>
        GscVm.Scr_AddInt(inst, SoundAliases.GetPlaybackTimeMilliseconds(SoundAliasParam(0)));

    // ===== t6mp 00849e00 (t6zm 00848920, body t6zm 004c7510; recovered server ScrCmd_SoundExists 005d15a0): soundexists(alias) =====
    // Scr_AddInt(1) when the sound system is initialised (SND_IsInit, t6zm 00602ec0), the alias name is non-empty and the loaded banks hold a
    // list for its hash (SND_HashName 004e8fa0 non-zero, SND_BankAliasLookup 009120e0 non-null with a non-zero count at +0xc); else 0.
    // Like soundgetplaybacktime the banks are the process's sound system's, reached through ISoundAliasDatabase: a listen host
    // answers from its client's loaded banks, a server without a sound system (dedicated) 0 for every alias. Reached by
    // _zm_spawner::get_number_variants (the announcer / player VO variant count, Z-05a power-ups).
    void GScr_SoundExists()
    {
        byte[] name = B(ParamString(0));
        bool exists = name.Length != 0 && T6SndHash.SND_HashName(name) is var hash && hash != 0 && SoundAliases.HasAliasList(hash);
        GscVm.Scr_AddInt(inst, exists ? 1 : 0);
    }

    /// <summary>The sound alias database the server game queries (soundgetplaybacktime, soundexists). Default: the process's sound
    /// banks of this game's zone database (<see cref="T6SndProcessAliases"/>): retail's server and client share one g_sb.</summary>
    public ISoundAliasDatabase SoundAliases { get => soundAliases ??= new T6SndProcessAliases(Database); set => soundAliases = value; }
    ISoundAliasDatabase? soundAliases;

    // ===== t6mp 0084a4c0 / 0084a520: playrumbleonentity(name) / playrumblelooponentity(name) =====
    // The entity, the rumble's configstring index (G_RumbleIndex: an unknown name is the parameter error "unknown rumble name '%s'"), the
    // entity made visible; the loop form raises the looped-rumble eFlag (on the client's playerState, else the entity state) first; then
    // the event with the index as its parameter.
    void ScrCmd_PlayRumbleOnEntity(scr_entref_t entref, int ev)
    {
        uint ent = EntityOfEntref(entref);
        int index = RumbleIndexParam();
        mem.U8(ent + GE.r_svFlags) &= unchecked((byte)~T6SvFlags.NoClient);
        if (ev == T6Event.EV_PLAY_RUMBLELOOP_ON_ENT)
            EntityEFlags(ent) |= T6EffectEFlags.RumbleLoop;
        G_AddEvent(ent, ev, index);
    }

    // ===== t6mp 0084a540: stoprumble(name) =====
    void ScrCmd_StopRumble(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        int index = RumbleIndexParam();
        mem.U8(ent + GE.r_svFlags) &= unchecked((byte)~T6SvFlags.NoClient);
        EntityEFlags(ent) &= ~T6EffectEFlags.RumbleLoop;
        G_AddEvent(ent, T6Event.EV_STOP_RUMBLE, index);
    }

    // Parameter 0 as a rumble: G_RumbleIndex of the name; index 0 is the parameter error "unknown rumble name '%s'" (0084a4ea).
    int RumbleIndexParam()
    {
        string name = ParamString(0);
        int index = G_RumbleIndex(name);
        if (index == 0)
            GscVm.Scr_ParamError(inst, 0, $"unknown rumble name '{name}'");
        return index;
    }

    // The eFlags the rumble / ghost builtins set: the client's playerState (+0xfc) when the entity has a client, else the entity state's
    // lerp eFlags (+4).
    ref uint EntityEFlags(uint ent)
    {
        uint client = mem.U32(ent + GE.client);
        return ref client != 0 ? ref mem.U32(client + GL.playerState_s.eFlags) : ref mem.U32(ent + GE.s_eFlags);
    }

    // ===== t6mp 00853d10 / 00853d20 (body 00853ca0): playrumbleonposition(name, origin) / playrumbleloopatposition(name, origin) =====
    // The rumble index (parameter error for an unknown name), the origin from parameter 1, an event temp entity there whose s.eventParm
    // is the rumble index.
    void GScr_PlayRumbleOnPosition(int ev)
    {
        int index = RumbleIndexParam();
        Span<float> origin = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 1, origin);
        uint temp = G_TempEntity(origin, ev);
        mem.I32(temp + GL.entityState_s.eventParm) = index;
    }

    // ===== t6mp 00853d30 (t6zm 008528a0): stopallrumbles() =====
    // An EV_STOP_ALL_RUMBLES temp entity at the origin (0, 0, 0) whose s.eventParm is 0.
    void GScr_StopAllRumbles()
    {
        uint temp = G_TempEntity([0f, 0f, 0f], T6Event.EV_STOP_ALL_RUMBLES);
        mem.I32(temp + GL.entityState_s.eventParm) = 0;
    }

    // ===== t6mp 00623a60 (body 009403a0): Vec3InMapRange(origin) =====
    // The origin, truncated per axis, against the map centre (setmapcenter's 0x292a4f0) +/- 32768 on x and y and +/- 65536 on z (each
    // bound the float sum truncated to an integer).
    const float MapRangeHalfExtentXY = 32768.0f, MapRangeHalfExtentZ = 65536.0f;

    bool Vec3InMapRange(ReadOnlySpan<float> origin)
    {
        static bool Within(float value, float center, float half) =>
            T6PmoveMath.Cvttss2si(value) <= T6PmoveMath.Cvttss2si(center + half) && T6PmoveMath.Cvttss2si(value) >= T6PmoveMath.Cvttss2si(center - half);
        return Within(origin[2], mapCenterBounds[2], MapRangeHalfExtentZ)
            && Within(origin[0], mapCenterBounds[0], MapRangeHalfExtentXY)
            && Within(origin[1], mapCenterBounds[1], MapRangeHalfExtentXY);
    }

    // ===== t6mp 004ef350: the out-of-range script error =====
    // "Trying to spawn <what> at position (x, y, z) will place it outside of map ranges that can be sent across the network.\n Which
    // given a map center (..) should be between (..) to (..)\n". The printed bounds are the centre -/+ 16384 on x and y and -/+ 32768 on z
    // (the message's own constants, 00bf8bc0 / 00c3c878; they are not the limits Vec3InMapRange tests).
    void Scr_MapRangeError(string what, ReadOnlySpan<float> origin)
    {
        const float PrintedHalfXY = 16384.0f, PrintedHalfZ = 32768.0f;
        float cx = mapCenterBounds[0], cy = mapCenterBounds[1], cz = mapCenterBounds[2];
        GscVm.Scr_Error(inst, T6Printf.Format(
            "Trying to spawn %s at position (%0.2f, %0.2f, %0.2f) will place it outside of map ranges that can be sent across the network.\n Which given a map center (%0.2f, %0.2f, %0.2f) should be between (%0.2f, %0.2f, %0.2f) to (%0.2f, %0.2f, %0.2f)\n",
            what, (double)origin[0], (double)origin[1], (double)origin[2], (double)cx, (double)cy, (double)cz,
            (double)(cx - PrintedHalfXY), (double)(cy - PrintedHalfXY), (double)(cz - PrintedHalfZ),
            (double)(cx + PrintedHalfXY), (double)(cy + PrintedHalfXY), (double)(cz + PrintedHalfZ)), false);
    }
}

/// <summary>The sound alias lookups the server game needs from a sound system (t6mp SND_GetAliasPlaybackTime 004796a0).</summary>
internal interface ISoundAliasDatabase
{
    /// <summary>The longest playback time in milliseconds of the sounds of the alias with this SND_HashName hash; -1 when the alias
    /// has no list in the loaded sound banks.</summary>
    int GetPlaybackTimeMilliseconds(uint aliasHash);

    /// <summary>True when the sound system is initialised and the loaded sound banks hold a non-empty alias list for this
    /// SND_HashName hash (t6zm SND_IsInit and SND_BankAliasLookup 009120e0 with a non-zero count: soundexists).</summary>
    bool HasAliasList(uint aliasHash);
}

/// <summary>The process's sound banks: retail's g_sb is one per process, so a listen host's server reads the banks its client's
/// sound system registered for the shared zone database (<see cref="T6SndDatabaseSession"/>, present only when SND_ShouldInit).
/// Without that session (dedicated, -nosnd, a remote session) the bank table is empty: -1 / no list, as <see cref="NoSoundAliasDatabase"/>.</summary>
internal sealed class T6SndProcessAliases(T6.Content.Loader.XAssetDatabase database) : ISoundAliasDatabase
{
    public int GetPlaybackTimeMilliseconds(uint aliasHash) =>
        T6SndDatabaseSession.TryGet(database, out var session) && session != null ? session.GetAliasPlaybackTime(aliasHash) : -1;

    public bool HasAliasList(uint aliasHash) =>
        T6SndDatabaseSession.TryGet(database, out var session) && session != null && session.FindAliasList(aliasHash);
}

/// <summary>No sound banks are loaded (the state of a server without a sound system: the bank table at t6mp 02eeaf10 is empty, so
/// SND_FindAliasList finds no list and SND_GetAliasPlaybackTime returns -1).</summary>
internal sealed class NoSoundAliasDatabase : ISoundAliasDatabase
{
    public static readonly NoSoundAliasDatabase Instance = new();

    public int GetPlaybackTimeMilliseconds(uint aliasHash) => -1;

    public bool HasAliasList(uint aliasHash) => false;
}
