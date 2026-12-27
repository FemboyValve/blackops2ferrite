using System.Buffers.Binary;
using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

// The entity loop sound of the client scripts: nextState.loopSoundId / loopSoundFade as CScr_PlayLoopSoundOnEntity
// (t6mp 007be990), CScr_StopLoopSoundOnEntity (007beb80), CScr_IsPlayingLoopSound (007becd0) and CScr_SetLoopState
// (007bedd0) leave them, and their frame in CG_ProcessFakeEntity (CG_PumpEntityLoopSound 0049e1c0, then the fade of a
// stopping loop). Every sound submission is behind g_snd.init: T6ClientAudioContext answers the uninitialised device
// as retail does, and names the missing command consumer for an initialised one.
internal sealed partial class T6ClientScriptWorld
{
    static bool NotFinite(float value) => (BitConverter.SingleToUInt32Bits(value) & 0x7f800000) == 0x7f800000;
    // CVTTSS2SI (the indefinite integer out of range), then the low word.
    static short LoopFade(float milliseconds) => unchecked((short)(!float.IsFinite(milliseconds) ||
        milliseconds < int.MinValue || milliseconds >= 2147483648f ? int.MinValue : (int)milliseconds));

    // ===== CScr_PlayLoopSoundOnEntity (t6mp 007be990): (alias [, fade seconds]) =====
    // The alias is stored before the fade is validated. The result is CG_PlaySoundWithHandle's playback id.
    internal void PlayLoopSound(GscInstance instance, scr_entref_t reference)
    {
        if (T6ClientEntityQueryBuiltins.Centity(instance, this, reference, 0x007be990) is not { } image) return;
        uint name = GscVm.Scr_GetConstString(instance, 0);
        // cent->pose.origin: a client script entity's own pose, any other centity's evaluated one.
        Vector3 origin = FakeEntities.FindEntity(reference.entnum) is { } fake ? fake.Origin : AudioContext.SoundPose(reference.entnum);
        if (NotFinite(origin.X) || NotFinite(origin.Y) || NotFinite(origin.Z))
        {
            string text = name == 0 ? "(null)" : System.Text.Encoding.Latin1.GetString(instance.sl.SL_ConvertToString(name)).TrimEnd('\0');
            GscVm.Scr_ParamError(instance, 0, $"playloopsound: entity {reference.entnum} had NaN position {text}");
            return;
        }
        uint alias = T6SndEmitterCommands.HashName(name == 0 ? ReadOnlySpan<byte>.Empty : instance.sl.SL_ConvertToString(name));
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(GL.entityState_s.loopSoundId), alias);
        FindCGameModelEntity(reference.entnum)?.Touch();
        float milliseconds = 0f;
        if (instance.gScrVmPub.outparamcount == 2)
        {
            float seconds = (float)GscVm.Scr_GetFloat(instance, 1);
            if (seconds < 0f || 32f < seconds)
            {
                GscVm.Scr_ParamError(instance, 1, T6Printf.Format(
                    "playloopsound: invalid fade value %f. it must be between 0 and 32 seconds.", (double)seconds));
                return;
            }
            milliseconds = seconds * 1000f;
        }
        short fade = LoopFade(milliseconds);
        BinaryPrimitives.WriteInt16LittleEndian(image.AsSpan(GL.entityState_s.loopSoundFade), fade);
        FindCGameModelEntity(reference.entnum)?.Touch();
        GscVm.Scr_AddInt(instance, AudioContext.PlayOneShot(new(reference.client, reference.entnum, alias, origin, fade, 1f)));
    }

    // ===== CScr_StopLoopSoundOnEntity (t6mp 007beb80): ([fade seconds]) =====
    // Without a fade the loop ends here. With one the id stays and the fade is stored negative (seconds * -1000): the
    // entity's frame counts it up and ends the loop; CG_PlaySound submits the fade-out to the device.
    internal void StopLoopSound(GscInstance instance, scr_entref_t reference)
    {
        if (T6ClientEntityQueryBuiltins.Centity(instance, this, reference, 0x007beb80) is not { } image) return;
        if (BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(GL.entityState_s.loopSoundId)) == 0) return;
        float milliseconds = 0f;
        if (instance.gScrVmPub.outparamcount == 0)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(GL.entityState_s.loopSoundId), 0);
            FindCGameModelEntity(reference.entnum)?.Touch();
        }
        else
        {
            float seconds = (float)GscVm.Scr_GetFloat(instance, 0);
            if (seconds < 0f || 32f < seconds)
            {
                GscVm.Scr_ParamError(instance, 0, T6Printf.Format(
                    "stoploopsound: invalid fade value %f. it must be between 0 and 32 seconds.", (double)seconds));
                return;
            }
            milliseconds = seconds * -1000f;
        }
        BinaryPrimitives.WriteInt16LittleEndian(image.AsSpan(GL.entityState_s.loopSoundFade), LoopFade(milliseconds));
        FindCGameModelEntity(reference.entnum)?.Touch();
        // CG_PlaySound: SND_PlayInternal of a nonzero id.
        if (BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(GL.entityState_s.loopSoundId)) != 0)
            AudioContext.RequirePublisher(0x007beb80);
        AudioContext.StopEntityLoopHandler?.Invoke(reference.entnum,
            BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(GL.entityState_s.loopSoundId)), LoopFade(milliseconds));
    }

    // ===== CScr_IsPlayingLoopSound (t6mp 007becd0) =====
    internal void IsPlayingLoopSound(GscInstance instance, scr_entref_t reference)
    {
        if (T6ClientEntityQueryBuiltins.Centity(instance, this, reference, 0x007becd0) is not { } image) return;
        GscVm.Scr_AddInt(instance, BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(GL.entityState_s.loopSoundId)) != 0 ? 1 : 0);
    }

    // ===== CScr_SetLoopState (t6mp 007bedd0): (alias, attenuation, pitch [, attenuation rate [, pitch rate]]) =====
    // SND_COMMAND_SET_LOOP_STATE for the entity's sound handle; the rates default to -1.
    internal void SetLoopState(GscInstance instance, scr_entref_t reference)
    {
        if (reference.classnum != 0) { GscVm.Scr_Error(instance, "not an entity", false); return; }
        if (reference.client != 0) throw new GscTrapException(0x007bedd0, "setloopstate has no local-client owner.");
        uint aliasId = GscVm.Scr_GetConstString(instance, 0);
        float attenuation = (float)GscVm.Scr_GetFloat(instance, 1);
        float pitch = (float)GscVm.Scr_GetFloat(instance, 2);
        uint count = instance.gScrVmPub.outparamcount;
        float attenRate = -1f, pitchRate = -1f;
        if (count >= 4)
        {
            attenRate = (float)GscVm.Scr_GetFloat(instance, 3);
            if (NotFinite(attenRate))
            {
                GscVm.Scr_ParamError(instance, 0, "attenuationRate cannot be NAN.");
                return;
            }
        }
        if (count >= 5)
        {
            pitchRate = (float)GscVm.Scr_GetFloat(instance, 4);
            if (NotFinite(pitchRate))
            {
                GscVm.Scr_ParamError(instance, 0, "pitchRate cannot be NAN.");
                return;
            }
        }
        AudioContext.RequirePublisher(0x007bedd0);
        uint aliasHash = T6SndEmitterCommands.HashName(aliasId == 0 ? ReadOnlySpan<byte>.Empty : instance.sl.SL_ConvertToString(aliasId));
        AudioContext.SetLoopStateHandler?.Invoke(reference.entnum, aliasHash, attenuation, pitch, attenRate, pitchRate);
    }

    // ===== CG_ProcessFakeEntity (00437410), the loop sound of the entity's frame =====
    // CG_PumpEntityLoopSound (0049e1c0) records (id, sound handle, pose origin, fade) for CG_FlushLoops (0049e150),
    // whose SND_COMMAND_PLAY_LOOPS exists only with g_snd.init. A negative fade (a stopping loop) then counts up by
    // cg.frametime (the cgame clock's advance CG_UpdateEntInfo measured this frame), and the loop ends when it reaches 0.
    partial void PumpClientEntityLoopSound(int number, Entity entity, ClientCent cent)
    {
        byte[] image = entity.Image;
        uint loopId = BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(GL.entityState_s.loopSoundId));
        if (loopId == 0) return;
        AudioContext.RequirePublisher(0x0049e1c0);
        short fade = BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.loopSoundFade));
        Vector3 loopOrigin = FakeEntities.FindEntity(number) is { } fakeLoop ? fakeLoop.Origin : AudioContext.SoundPose(number);
        AudioContext.PumpEntityLoopHandler?.Invoke(number, loopId, loopOrigin, fade);
        if (fade >= 0) return;
        fade = unchecked((short)((short)xanimFrametime + fade));
        BinaryPrimitives.WriteInt16LittleEndian(image.AsSpan(GL.entityState_s.loopSoundFade), fade);
        if (fade < 0) { entity.Touch(); return; }
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(GL.entityState_s.loopSoundId), 0);
        BinaryPrimitives.WriteInt16LittleEndian(image.AsSpan(GL.entityState_s.loopSoundFade), 0);
        AudioContext.StopEntityLoopHandler?.Invoke(number, 0, 0);
        entity.Touch();
    }
}

internal static class T6ClientScriptLoopSoundBuiltins
{
    internal static void Register()
    {
        Method(0x007be990, (world, instance, reference) => world.PlayLoopSound(instance, reference));
        Method(0x007beb80, (world, instance, reference) => world.StopLoopSound(instance, reference));
        Method(0x007becd0, (world, instance, reference) => world.IsPlayingLoopSound(instance, reference));
        Method(0x007bedd0, (world, instance, reference) => world.SetLoopState(instance, reference));
    }

    static void Method(uint address, Action<T6ClientScriptWorld, GscInstance, scr_entref_t> body) =>
        GscNatives.Register(address, (GscBuiltinMethod)((instance, reference) =>
            body(T6ClientEntityQueryBuiltins.World(instance, address), instance, reference)));
}
