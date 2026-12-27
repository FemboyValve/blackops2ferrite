using System.Buffers.Binary;
using System.Text;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// Client sound script builtins (t6mp client_functions / client_methods, ghidra_data_definitions.cpp:114906-114926 and
// :115128). Each handler is transcribed from the retail body named in its banner; the SND_COMMAND each one queues is
// applied by its consumer (SND_CommandProcess 007cdd00, source_part123.cpp:2568-2775) on the same state owner.
// ============================================================================
internal static class T6ClientSoundScriptBuiltins
{
    internal static void Register()
    {
        // ===== t6mp 007bf420 (body 0047bd80): CScr_GetAliasName(index) — getsoundname =====
        // Scr_AddString(SND_AliasByIndex(Scr_GetInt(0))->name). Past the last alias SND_AliasByIndex returns NULL and retail
        // dereferences it.
        GscNatives.Register(0x007bf420, (GscBuiltinFunction)(instance =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007bf420);
            uint index = unchecked((uint)GscVm.Scr_GetInt(instance, 0));
            string name = Session(world)?.AliasNameByIndex(index) ?? throw new GscTrapException(0x0047bd80,
                $"getsoundname({index}): SND_AliasByIndex returned NULL and CScr_GetAliasName dereferences it");
            GscVm.Scr_AddString(instance, Encoding.Latin1.GetBytes(name));
        }));
        // ===== t6mp 007bf450 (body 0047bdb0): CScr_GetAliasCount — getsoundcount =====
        // Scr_AddInt(SND_AliasCount()): the alias lists of every registered bank.
        GscNatives.Register(0x007bf450, (GscBuiltinFunction)(instance =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007bf450);
            GscVm.Scr_AddInt(instance, unchecked((int)(Session(world)?.AliasCount() ?? 0)));
        }));
        // ===== t6mp 007bf470 (body 0047bdd0): CScr_IsAliasLoop(name) — issoundloop =====
        // With g_snd.init and a non-empty name: the looping flag (flags0 bit 0) of the list's head alias; else 0.
        GscNatives.Register(0x007bf470, (GscBuiltinFunction)(instance =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007bf470);
            byte[] name = Text(instance, 0);
            int loop = 0;
            if (world.AudioContext.SoundInitialized && name.Length != 0 && name[0] != 0 && Session(world) is { } session)
                loop = session.IsAliasLoop(T6SndEmitterCommands.HashName(name));
            GscVm.Scr_AddInt(instance, loop);
        }));
        // ===== t6mp 007bf490 (body 0047be60): CScr_StopLocalSound(localClientNum, name) — stoplocalsound =====
        // CScr_GetLocalClientNum(0), then for a non-zero alias hash SND_COMMAND_STOP_ALIAS (StopSoundAliasesOnEnt) on
        // CG_SndEntHandle(localClientNum, cg->nextSnap->ps.clientNum), queued only with g_snd.init.
        GscNatives.Register(0x007bf490, (GscBuiltinFunction)(instance =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007bf490);
            if (!T6ClientEntityQueryBuiltins.LocalClient(instance)) return;
            uint alias = T6SndEmitterCommands.HashName(Text(instance, 1));
            if (alias == 0) return;
            var snap = world.Engine.cgArray?.nextSnap ?? throw new GscTrapException(0x0047be60,
                "stoplocalsound reads cg->nextSnap->ps.clientNum before the first snapshot");
            var owner = world.AudioContext;
            if (!owner.SoundInitialized) return;
            owner.StopEntityAliasHandler?.Invoke(snap.ps.clientNum, alias);
        }));
        // ===== t6mp 007bf4f0 (body 0047bee0): CScr_SoundTimescale(scale) — soundtimescale =====
        // With g_snd.init, SND_COMMAND_SCRIPT_TIMESCALE: g_snd.scriptTimescale = the float (source_part123.cpp:2709-2714).
        GscNatives.Register(0x007bf4f0, (GscBuiltinFunction)(instance =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007bf4f0);
            float scale = (float)GscVm.Scr_GetFloat(instance, 0);
            if (!world.AudioContext.SoundInitialized || Session(world) is not { } session) return;
            session.SetScriptTimescale(scale);
        }));
        // ===== t6mp 007bf2e0 (body 0047ba80): CScr_SoundSetMusicState(name) — soundsetmusicstate =====
        // With g_snd.init, SND_COMMAND_SET_MUSIC_STATE: g_snd.musicRequestedState = SND_HashName(name)
        // (source_part123.cpp:2748-2750). The music state machine that consumes the request is not in the recovered t6mp.
        GscNatives.Register(0x007bf2e0, (GscBuiltinFunction)(instance =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007bf2e0);
            byte[] name = Text(instance, 0);
            if (!world.AudioContext.SoundInitialized || Session(world) is not { } session) return;
            uint state = T6SndEmitterCommands.HashName(name);
            session.SetMusicRequestedState(state);
        }));
        // ===== t6mp 007bed90 (body 00478be0): CScr_SetSoundEntContext(type, value) — setsoundentcontext =====
        // SND_SetEntContext(CG_SndEntHandle(client, entnum), type, value) (007ccba0, snd_public_async.cpp:540-570): nothing
        // without g_snd.init; a non-zero value that is not a valid context of the type prints "SOUND: Unknown sound context
        // value %s for type %s" and queues nothing; otherwise SND_COMMAND_SET_ENT_CONTEXT -> SNDL_SetEntContext (007cb260).
        GscNatives.Register(0x007bed90, (GscBuiltinMethod)((instance, reference) =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007bed90);
            if (reference.client != 0)
                throw new GscTrapException(0x00478be0, "setsoundentcontext: CG_SndEntHandle has no other local client");
            uint valueString = GscVm.Scr_GetConstString(instance, 1), typeString = GscVm.Scr_GetConstString(instance, 0);
            byte[] value = valueString == 0 ? [] : instance.sl.SL_ConvertToString(valueString).ToArray();
            byte[] type = typeString == 0 ? [] : instance.sl.SL_ConvertToString(typeString).ToArray();
            var owner = world.AudioContext;
            if (!owner.SoundInitialized || Session(world) is not { } session) return;
            uint typeHash = T6SndEmitterCommands.HashName(type), valueHash = T6SndEmitterCommands.HashName(value);
            if (valueHash != 0 && !session.IsValidContext(typeHash, valueHash))
            {
                if (instance.host is T6ClientScriptHost host)
                    host.Com_PrintMessage(0xe, $"SOUND: Unknown sound context value {CString(value, valueString)} for type " +
                        $"{CString(type, typeString)}\n", 3);
                return;
            }
            int entnum = reference.entnum;
            if (!HasEntState(world, entnum)) return;
            int slot = entnum & 0xfff;
            // SND_FindEntState (007cd270, snd_public_async.cpp:200-203): a slot above 0x700 is ERR_DROP.
            if (slot > 0x700)
                throw new GscTrapException(0x007cd270, "Com_Error(ERR_DROP): Invalid sound handle");
            var handler = owner.SetEntContextHandler ?? throw new GscTrapException(0x007ccba0,
                "initialized source entity context requires its shared sound command consumer");
            handler(slot, typeHash, valueHash);   // SNDL_SetEntContext: entContexts[slot].contexts[0] for a slot below 0x700
        }));
    }

    // ===== CG_SndEntHandle (t6mp 0049dd80, cg_sound.cpp:1026-1056) as SND_FindEntState (007cd270) reads it =====
    // The handle has no entity sound state (no context lane) for the slots 0xfff / 0xffe and with bit 0x80000, which
    // CG_SndEntHandle sets for ENTITYNUM_WORLD (0x3fe) and for an eType above 0x14 (the event entities). The eType is the
    // centity's nextState; an entity this client never received is the zeroed centity (eType 0).
    static bool HasEntState(T6ClientScriptWorld world, int entnum)
    {
        int slot = entnum & 0xfff;
        if (slot is 0xfff or 0xffe || entnum == 0x3fe) return false;
        byte[]? image = world.FakeEntities.FindEntity(entnum)?.Image ?? world.FindPacketEntity(entnum)?.Image;
        int eType = image == null ? 0 : BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.eType));
        return eType <= 0x14;
    }

    // printf("%s") of a script const string: NULL prints "(null)" (MSVC CRT).
    static string CString(byte[] text, uint id) => id == 0 ? "(null)" : Encoding.Latin1.GetString(text).TrimEnd('\0');

    static T6SndDatabaseSession? Session(T6ClientScriptWorld world) =>
        T6SndDatabaseSession.TryGet(world.Game.Database, out var session) ? session : null;

    static byte[] Text(GscInstance instance, uint index)
    {
        uint id = GscVm.Scr_GetConstString(instance, index);
        return id == 0 ? [] : instance.sl.SL_ConvertToString(id).ToArray();
    }
}
