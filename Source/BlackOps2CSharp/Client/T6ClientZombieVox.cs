using System.Text;

namespace T6.Game;

internal sealed partial class T6ClientScriptWorld
{
    static uint zombieSprintId, zombieSprintLoudId;

    // ===== t6mp 0049fc40: CG_StopZombieVoxSounds(localClientNum, entnum) (cg_sound.cpp:1731-1772) =====
    // The function statics sprintId / sprintLoudId = SND_HashName("zmb_vocals_zombie_sprint" / "..._sprint_loud"), then with
    // g_snd.init SND_COMMAND_STOP_ALIAS of each on CG_SndEntHandle(lcn, entnum) & 0xfe5fffff | 0x400000 (the handle's team
    // bits forced to the zombie team the vocals were started with). The port's sound entity is the entity number alone (no
    // team bits), so the stop targets that entity's voices of the two aliases.
    // The caller is CG_SetNextSnap (cg_snapshot_mp.cpp:427-432) with cg_entities[clientIndex].nextState.number: the slot's
    // own number once the client's centity was ever received. A never-received centity is the zeroed one (number 0); the port
    // keeps no centity for it and passes the client index, so that case stops the aliases on the client's entity, not entity 0.
    internal void StopZombieVoxSounds(int clientIndex)
    {
        if (zombieSprintId == 0) zombieSprintId = T6SndEmitterCommands.HashName(Encoding.Latin1.GetBytes("zmb_vocals_zombie_sprint"));
        if (zombieSprintLoudId == 0) zombieSprintLoudId = T6SndEmitterCommands.HashName(Encoding.Latin1.GetBytes("zmb_vocals_zombie_sprint_loud"));
        if (!AudioContext.SoundInitialized) return;
        AudioContext.StopEntityAliasHandler?.Invoke(clientIndex, zombieSprintId);
        AudioContext.StopEntityAliasHandler?.Invoke(clientIndex, zombieSprintLoudId);
    }
}
