namespace T6.Game;

// g_snd.entContexts: the per-entity context lane SND_SetEntContext writes (CG_SoundUpdateAmbient's room contexts, e.g.
// ringoff_plr on the local player) and alias variant selection reads.
internal sealed partial class T6ClientAudioEngine
{
    // g_snd.entContexts[0x700].contexts[0]: only lane 0 is ever written (SNDL_SetEntContext 007cb260). Retail never clears
    // the table (SNDL_GameReset 007caed0 clears currentContexts only); it lives with the sound system, as here.
    readonly uint[] entityContexts = new uint[0x700];

    // ===== 007ccc30: SND_SetEntContext(handle, type, value) -> SND_COMMAND_SET_ENT_CONTEXT -> SNDL_SetEntContext =====
    // A non-zero value must be one of the eight values of a driver-globals context of that type (SND_IsValidContext
    // 007c9940); false leaves the lane (the caller prints the error). An entity of 0x700 or above has no lane.
    internal bool SetEntContext(int entity, uint type, uint value)
    {
        if (!IsAvailable || disposed) return true;
        if (value != 0)
        {
            var driver = session.ResolveDriverGlobals();
            bool valid = false;
            if (driver != null)
                foreach (var context in driver.Contexts)
                    if (context.Type == type)
                        for (int i = 0; i < Math.Min(8, context.Values.Count) && !valid; ++i)
                            valid = context.Values[i] == value;
            if (!valid) return false;
        }
        if ((uint)entity < 0x700)
            lock (gate) entityContexts[entity] = value;
        return true;
    }

    // CG_PlaySound(lcn, entity, origin NULL, 0, false, volume, alias) of an entity (the compass radar ping, whose volume
    // falls off with the icon distance): the entity sound PlayEntitySoundAlias plays, at that volume.
    internal void PlayEntitySoundAlias(int entity, byte[]? aliasBytes, float volume)
    {
        if (!IsAvailable || disposed || aliasBytes is null || aliasBytes.Length == 0) return;
        uint hash = T6SndEmitterCommands.HashName(aliasBytes);
        if (hash == 0) return;
        PlayAliasHash(hash, entity, System.Numerics.Vector3.Zero, volume, force2D: true, followEntity: false, isUi: false, depth: 0);
    }

    // SND_FindAliasVariant (snd.cpp 1215-1240) of an entity sound reads entContexts[handle & 0xfff].contexts[0] against
    // every variant's contextValue, whatever its type. The selection owner reads a lane per driver context type, so the
    // lane-0 value fills every lane. A zero lane only repeats the `contextValue == 0` arm, so the world handle keeps
    // selections of entities without a context exactly as they were.
    uint EntityContextHandleLocked(uint entity, Span<uint> lanes)
    {
        if (entity >= 0x700 || entityContexts[entity] == 0) return 0x80fff;
        lanes.Fill(entityContexts[entity]);
        return entity;
    }
}
