using System.Buffers.Binary;
using T6.Content.Gsc;

namespace T6.Game;

// Paired client wrappers, distinct from the server's entity sound builtins.
internal static class T6ClientAmbientStartupBuiltins
{
    internal static void Register()
    {
        // ===== setglobalfutz: CScr_SetGlobalFutz (server body 0047c3c0, source_part37.cpp 2836) =====
        // SND_SetGlobalFutz(param 0 or NULL, SND_CALL_LOCATION_SCRIPT); a second parameter is accepted and not read.
        Bind(0x007bf7c0, (i, w) => { string? name = Name(i, 0); w.AudioContext.Playback(0x007bf7c0)?.SetGlobalFutz(name, 0); });
        // ===== setambientsnapshot: CScr_SetAmbientSnapshot (server body 0047c350, source_part37.cpp 1060) =====
        // SND_SetDuck(SND_DUCK_CATEGORY_AMBIENT, name, 1.0).
        Bind(0x007bf760, (i, w) => { string? name = Name(i, 0);
            w.AudioContext.Playback(0x007bf760)?.SetDuck((int)T6SndDuckCategory.Ambient, name, 1f); });
        // ===== setambientsidechainduck: CScr_SetAmbientSideChainDuck (server body 0047c390, source_part37.cpp 1041) =====
        Bind(0x007bf7a0, (i, w) => { string? name = Name(i, 0); w.AudioContext.Playback(0x007bf7a0)?.SetSideChainDuck(name); });
        // ===== sethealthsnapshot / setlevelfadesnapshot: CScr_SetHealthSnapshot / CScr_SetLevelFadeSnapshot (server bodies
        // 0047c400 / 0047c480, source_part37.cpp 2877 / 2998) =====
        // (name, amount): the amount (read first) clamped to [0, 1] (NaN takes 1), then SND_SetDuck(HEALTH / LEVELFADE).
        Bind(0x007bf7e0, (i, w) => ScaledDuck(i, w, 0x007bf7e0, T6SndDuckCategory.Health));
        Bind(0x007bf860, (i, w) => ScaledDuck(i, w, 0x007bf860, T6SndDuckCategory.LevelFade));
        Bind(0x007be720, PlayLoop);
        Bind(0x007be850, StopLoop);
    }

    static void Bind(uint address, Action<GscInstance, T6ClientScriptWorld> handler) =>
        GscNatives.Register(address, (GscBuiltinFunction)(instance =>
        {
            var world = (instance.host as T6ClientScriptHost)?.Runtime.World as T6ClientScriptWorld ??
                throw new GscTrapException(address, "ambient sound has no received cgame owner");
            world.RequireGameplayPhase(); handler(instance, world);
        }));
    // The const-string parameter as SND_HashName sees it: NULL (here null) for the empty string id.
    static string? Name(GscInstance instance, uint index)
    {
        uint id = GscVm.Scr_GetConstString(instance, index);
        return id == 0 ? null : System.Text.Encoding.Latin1.GetString(instance.sl.SL_ConvertToString(id)).TrimEnd('\0');
    }
    static void ScaledDuck(GscInstance instance, T6ClientScriptWorld world, uint address, T6SndDuckCategory category)
    {
        float value = (float)GscVm.Scr_GetFloat(instance, 1);
        float amount = 1f;
        if (value - 1f < 0f) amount = value;
        if (0f <= -value) amount = 0f;
        string? name = Name(instance, 0);
        world.AudioContext.Playback(address)?.SetDuck((int)category, name, amount);
    }
    static byte[] Text(GscInstance instance, uint index)
    {
        uint id = GscVm.Scr_GetConstString(instance, index);
        return id == 0 ? [] : instance.sl.SL_ConvertToString(id).ToArray();
    }
    static int LocalClient(GscInstance instance)
    {
        int client = GscVm.Scr_GetInt(instance, 0);
        if (client != 0) GscVm.Scr_Error(instance,
            $"Trying to get a local client index for a client '{client}' that is not a local client.", false);
        return client;
    }
    static T6ClientScriptWorld.Entity Fake(GscInstance instance, T6ClientScriptWorld world)
    {
        LocalClient(instance);
        int slot = GscVm.Scr_GetInt(instance, 1);
        // Native addresses its cgame centity range directly. The managed owner
        // cannot manufacture an incarnation for an unallocated fake entity.
        return world.FakeEntities.FindEntity(unchecked(slot + 1024)) ??
            throw new GscTrapException(0x007be720, "loop sound requires an admitted cgame fake-entity incarnation");
    }
    static void PlayLoop(GscInstance instance, T6ClientScriptWorld world)
    {
        var entity = Fake(instance, world);
        uint alias = T6SndEmitterCommands.HashName(Text(instance, 2));
        // 007be788 writes the alias before validating the optional fade.
        BinaryPrimitives.WriteUInt32LittleEndian(entity.Image.AsSpan(GL.entityState_s.loopSoundId), alias);
        entity.Touch();
        float milliseconds = 0;
        if (GscVm.Scr_GetNumParam(instance) == 4)
        {
            float seconds = (float)GscVm.Scr_GetFloat(instance, 3);
            if (seconds < 0 || seconds > 32)
                GscVm.Scr_ParamError(instance, 3, T6Printf.Format(
                    "playloopsound: invalid fade value %f. it must be between 0 and 32 seconds.", (double)seconds));
            milliseconds = seconds * 1000f;
        }
        BinaryPrimitives.WriteInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.loopSoundFade),
            unchecked((short)Truncate(milliseconds)));
        entity.Touch();
        // Actual SND_PlayWithHandle005e57b0 returns -1 before allocating a
        // playback record when g_snd.init==0. Loop state above still changes.
        world.AudioContext.RequirePublisher(0x007be720);
        GscVm.Scr_AddInt(instance, -1);
    }
    static void StopLoop(GscInstance instance, T6ClientScriptWorld world)
    {
        var entity = Fake(instance, world);
        uint count = GscVm.Scr_GetNumParam(instance);
        float milliseconds = 0;
        if (count == 3)
        {
            // Client uses x87 multiply then FST float, before the range check.
            milliseconds = (float)((double)GscVm.Scr_GetFloat(instance, 2) * 1000.0);
            if (milliseconds < 0 || milliseconds > 32000)
                GscVm.Scr_ParamError(instance, 0, T6Printf.Format(
                    "stoploopsound: invalid fade value %f. it must be between 0 and 32 seconds.", (double)milliseconds));
        }
        // Fade submissions require the real sound consumer even when they
        // merely stop emission. A zero fade writes only the cgame state.
        if (count != 2 && milliseconds != 0) world.AudioContext.RequirePublisher(0x007be850);
        BinaryPrimitives.WriteInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.loopSoundFade), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(entity.Image.AsSpan(GL.entityState_s.loopSoundId), 0);
        entity.Touch();
    }
    // CVTTSS2SI's indefinite integer on NaN/out-of-range, then native low16.
    static int Truncate(float value) => !float.IsFinite(value) || value < int.MinValue || value >= 2147483648f
        ? int.MinValue : (int)value;
}
