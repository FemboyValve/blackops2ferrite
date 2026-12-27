using System.Buffers.Binary;
using System.Security.Cryptography;

namespace T6.Game;

/// <summary>
/// DIAGNOSTIC (not retail): the behaviour fingerprint of a deterministic headless match. It hashes game STATE per server
/// frame and no log text, so a lane that adds faithful state, a log line or a PORT-OMITTED note elsewhere does not move
/// it, while anything that changes what players and bots do does.
///
/// Definition v2 (v1 hashed the cgame holdrand_d631f8 instead of G_irand's holdrand; v2 baselines differ from v1),
/// per server frame, little endian, in this order: level.time; both random generators (G_irand's
/// GscRandom.holdrand and the shared anim/gameplay animHoldrand_); the number of entities in use; then per client slot: client_t.state, and for a slot
/// whose entity is in use with a client: health, r.currentOrigin, r.currentAngles, and of its playerState commandTime,
/// pm_type, origin, velocity, eFlags, the predictable / unpredictable / entity event sequences, weapon, weaponstate,
/// weaponstateLeft, viewangles and stats[0..3], then its clientState team and score block; then per missile entity
/// (eType 4) in use: its number and r.currentOrigin. Floats are hashed as their bits.
/// </summary>
internal sealed class T6MatchStateHash
{
    internal const int Version = 2;
    readonly IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    readonly byte[] word = new byte[4];
    internal int Frames { get; private set; }

    void Add(int value) { BinaryPrimitives.WriteInt32LittleEndian(word, value); hash.AppendData(word); }
    void Add(uint value) => Add(unchecked((int)value));

    /// <summary>The state of <paramref name="game"/> after one server frame.</summary>
    internal void Frame(T6ServerGame game)
    {
        ++Frames;
        game.AppendMatchState(this);
    }

    internal void Words(params ReadOnlySpan<int> values) { foreach (int value in values) Add(value); }
    internal void Words(params ReadOnlySpan<uint> values) { foreach (uint value in values) Add(value); }
    internal void Bytes(ReadOnlySpan<byte> bytes) => hash.AppendData(bytes);

    /// <summary>The fingerprint of every frame so far (the hash goes on).</summary>
    internal string Current() => Convert.ToHexStringLower(hash.GetCurrentHash())[..16];
}

internal sealed partial class T6ServerGame
{
    internal void AppendMatchState(T6MatchStateHash h)
    {
        int inUse = 0;
        for (int i = 0; i < level_num_entities; ++i)
            if (mem.U8(T6GameMemory.Ent(i) + GE.r_inuse) != 0) ++inUse;
        h.Words(level_time, inUse);
        // v2: G_irand's stream (GscRandom.holdrand) and the shared anim/gameplay stream. holdrand_d631f8 (the cgame word the
        // client mixer lights advance) left this hash: it is client-advanced, so it is in T6ClientStateHash.
        h.Words(T6.Content.Gsc.GscRandom.State, animHoldrand_);
        for (int slot = 0; slot < level_maxclients; ++slot)
        {
            uint ent = T6GameMemory.Ent(slot);
            h.Words(slot, (int)svs_clients[slot].state);
            uint client = mem.U32(ent + GE.client);
            if (mem.U8(ent + GE.r_inuse) == 0 || client == 0) continue;
            h.Words(mem.I32(ent + GE.health));
            h.Bytes(mem.Bytes(ent + GE.r_currentOrigin, 12));
            h.Bytes(mem.Bytes(ent + GE.r_currentAngles, 12));
            h.Words(mem.I32(client + GL.playerState_s.commandTime), mem.I32(client + GL.playerState_s.pm_type));
            h.Bytes(mem.Bytes(client + GL.playerState_s.origin, 12));
            h.Bytes(mem.Bytes(client + GL.playerState_s.velocity, 12));
            h.Words(mem.U32(client + GL.playerState_s.eFlags), mem.U16(client + GL.playerState_s.predictableEventSequence),
                mem.U16(client + GL.playerState_s.unpredictableEventSequence), mem.U32(client + GL.playerState_s.entityEventSequence),
                mem.U32(client + GL.playerState_s.weapon), mem.U32(client + GL.playerState_s.weaponstate),
                mem.U32(client + GL.playerState_s.weaponstateLeft));
            h.Bytes(mem.Bytes(client + GL.playerState_s.viewangles, 12));
            h.Bytes(mem.Bytes(client + GL.playerState_s.stats, 16));
            uint state = client + (uint)GC.sess_cs;
            h.Words(mem.I32(state + GL.clientState_s.team));
            h.Bytes(mem.Bytes(state + GL.clientState_s.score, GL.clientState_s.clientUIVisibilityFlags - GL.clientState_s.score));
        }
        for (int i = level_maxclients; i < level_num_entities; ++i)
        {
            uint ent = T6GameMemory.Ent(i);
            if (mem.U8(ent + GE.r_inuse) == 0 || mem.I16(ent + GE.s_eType) != 4) continue;
            h.Words(i);
            h.Bytes(mem.Bytes(ent + GE.r_currentOrigin, 12));
        }
    }
}
