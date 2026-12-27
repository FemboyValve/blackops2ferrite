using System.Buffers.Binary;
using T6.Content.Gsc;

namespace T6.Game;

// The ambient halves of the sound context the cgame owns besides the records (T6ClientAudioContext.SetAmbient):
// the room record of the local player's last ambient state, CG_SoundSetAmbientContext's record contexts and the
// SND_SetEntContext publisher CG_SoundUpdateAmbient (T6ClientSoundAmbient.cs) drives.
internal sealed partial class T6ClientAudioContext
{
    /// <summary>The ambient room record of the local player's collider that CG_SoundUpdateAmbient last announced through
    /// soundsetambientstate (null before the first). The port's reverb mapping reads it ahead of the default room.</summary>
    internal byte[]? CurrentAmbientRoom { get; set; }

    /// <summary>SND_SetEntContext (007ccc30) after g_snd.init: (entity, type hash, value hash); false when the value is
    /// not one of the driver globals' values of that type (SND_IsValidContext).</summary>
    internal Func<int, uint, uint, bool>? SetEntContextHandler { get; set; }

    // ===== 007ccc30: SND_SetEntContext(handle, type, value) =====
    // Nothing without g_snd.init. An unknown non-zero value prints "SOUND: Unknown sound context value %X for type %X"
    // and queues nothing; otherwise SND_COMMAND_SET_ENT_CONTEXT stores the value in the entity's context lane 0
    // (SNDL_SetEntContext 007cb260, for an entity below 0x700).
    internal void SetEntContext(int entity, uint type, uint value)
    {
        if (!initialized()) return;
        var handler = SetEntContextHandler ?? throw new GscTrapException(0x007ccc30,
            "initialized source entity context requires its shared sound command consumer");
        if (!handler(entity, type, value))
            UnknownEntContext?.Invoke($"SOUND: Unknown sound context value {value:X} for type {type:X}\n");
    }

    /// <summary>Com_PrintError(0xe, ...) of SND_SetEntContext's unknown value.</summary>
    internal Action<string>? UnknownEntContext { get; set; }

    // ===== 0049f550: CG_SoundSetAmbientContext(nameHash, type, value, all) =====
    // With g_snd.init, every record whose hash is the name's (or every default room record when `all`: the byte at
    // &hash - 0x72, isDefaultRoom +2) whose numContexts
    // is below 16 gets contexts[0] = {SND_HashName(type), SND_HashName(value)}. The recovered body writes the first
    // context and never advances numContexts (0049f5d9..0049f5ec), so a later call replaces the earlier one.
    internal void SetAmbientContext(uint nameHash, ReadOnlySpan<byte> type, ReadOnlySpan<byte> value, bool all)
    {
        if (!initialized()) return;
        uint typeHash = T6SndEmitterCommands.HashName(type);
        uint valueHash = T6SndEmitterCommands.HashName(value);
        foreach (var record in Ambient)
        {
            bool match = (all && record[2] != 0) || nameHash == BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(0x74));
            if (!match || BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(0x78)) >= 0x10) continue;
            BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(0x7c), typeHash);
            BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(0x80), valueHash);
        }
    }
}
