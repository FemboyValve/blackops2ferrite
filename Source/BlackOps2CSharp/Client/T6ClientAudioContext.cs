using System.Buffers.Binary;
using T6.Content.Gsc;

namespace T6.Game;

// Paired client CG_SoundSetAmbientData0069e510 owns 32 full 0xfc records,
// independently of SD_Init. Queue publishers are a separate admission boundary.
internal sealed partial class T6ClientAudioContext(Func<bool> initialized)
{
    internal readonly List<byte[]> Ambient = [];
    internal byte[]? DefaultRoom { get; private set; }
    internal byte[]? RandomPool { get; private set; }
    internal int RandomListHead { get; private set; }
    internal int RandomCount { get; private set; }

    internal void SetAmbient(byte[] definition)
    {
        uint hash = BinaryPrimitives.ReadUInt32LittleEndian(definition.AsSpan(0x74));
        var record = Ambient.FirstOrDefault(item => BinaryPrimitives.ReadUInt32LittleEndian(item.AsSpan(0x74)) == hash);
        if (record == null)
        {
            if (Ambient.Count == 32) return;
            Ambient.Add(record = new byte[0xfc]);
        }
        // Retail copies the two overlapping 64-byte regions in this order.
        Array.Clear(record, 0x24, 0x40);
        Array.Clear(record, 4, 0x40);
        definition.AsSpan(0x24, 0x40).CopyTo(record.AsSpan(0x24));
        definition.AsSpan(4, 0x40).CopyTo(record.AsSpan(4));
        definition.AsSpan(0, 3).CopyTo(record);
        definition.AsSpan(0x74, 4).CopyTo(record.AsSpan(0x74));
        int end = Array.IndexOf(definition, (byte)0, 0x34);
        definition.AsSpan(0x34, end - 0x34 + 1).CopyTo(record.AsSpan(0x34));
        if (record[2] != 0) DefaultRoom = record;
    }

    internal void AllocateRandoms(int count)
    {
        RandomListHead = RandomCount = 0;
        // The original allocates once, then clears the requested byte range.
        // Its unchecked overflow/out-of-capacity memset cannot be reproduced
        // safely; fail explicitly rather than silently growing its first pool.
        if (count < 0 || count > int.MaxValue / 32)
            throw new GscTrapException(0x007bf0d0, "sound random pool byte count exceeds its owned allocation");
        int size = count * 32;
        RandomPool ??= new byte[size];
        if (size > RandomPool.Length)
            throw new GscTrapException(0x007bf0d0, "sound random pool cannot grow after its first source allocation");
        Array.Clear(RandomPool, 0, size);
    }

    internal Action<uint>? PublishCommandHandler { get; set; }
    internal Action<uint, System.Numerics.Vector3>? PlayRandomHandler { get; set; }
    internal Action<int>? StopEntitySoundsHandler { get; set; }
    internal Action<int, uint>? StopEntityAliasHandler { get; set; }
    internal Action<int, uint, short>? StopEntityLoopHandler { get; set; }
    internal Action<int, uint, float, float, float, float>? SetLoopStateHandler { get; set; }
    internal Action<int, uint, System.Numerics.Vector3, short>? PumpEntityLoopHandler { get; set; }
    internal Action<OneShot, Action>? PlayWithNotifyHandler { get; set; }
    internal Action<int, System.Numerics.Vector3, uint, uint>? PlayBattleChatterHandler { get; set; }
    // SND_SetEnvironmentEffects(priority, room, dry, wet, fade seconds) / SND_DeactivateEnvironmentEffects(priority, fade).
    internal Action<int, string, float, float, float>? SetReverbHandler { get; set; }
    internal Action<int, float>? DeactivateReverbHandler { get; set; }
    internal Action<string>? SetGroupSnapshotHandler { get; set; }
    internal Action<System.Numerics.Vector3, System.Numerics.Vector3, string?, string?>? PlayWhizbyHandler { get; set; }

    internal void RequirePublisher(uint address)
    {
        // Real retail helpers return before name hashing/queue admission when
        // g_snd.init is zero. Generic native audio opening does not set it.
        if (initialized())
        {
            if (PublishCommandHandler is { } handler)
            {
                handler(address);
                return;
            }
            throw new GscTrapException(address, "initialized source audio context requires its shared command consumer");
        }
    }
    internal void Clear()
    {
        CaptureEvaluatedSoundPose = null;
        PlayOneShotHandler = null;
        PublishCommandHandler = null;
        PlayRandomHandler = null;
        StopEntitySoundsHandler = null;
        StopEntityAliasHandler = null;
        StopEntityLoopHandler = null;
        SetLoopStateHandler = null;
        PumpEntityLoopHandler = null;
        PlayWithNotifyHandler = null;
        PlayBattleChatterHandler = null;
        SetReverbHandler = null;
        DeactivateReverbHandler = null;
        SetGroupSnapshotHandler = null;
        PlayWhizbyHandler = null;
        PlaybackControl = null;   // T6ClientAudioContext.Playback.cs
        Ambient.Clear(); DefaultRoom = null;
        CurrentAmbientRoom = null; SetEntContextHandler = null; UnknownEntContext = null;   // T6ClientAudioContext.Ambient.cs
        RandomPool = null; RandomListHead = RandomCount = 0;
    }
}

internal sealed partial class T6ClientScriptWorld
{
    T6ClientAudioContext? audioContext;
    internal T6ClientAudioContext AudioContext => audioContext ??= new(() =>
        T6SndDatabaseSession.TryGet(game.Database, out var owner) && owner?.DeviceInitialized == true)
        { ResolvedSoundPose = entity => CentPose(entity).Origin };
    internal void ClearAudioContext() { audioContext?.Clear(); audioContext = null; }
}
