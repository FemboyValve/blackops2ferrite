using System.Numerics;

namespace T6.Game;

// ============================================================================
// cg_BattleChatters[8] (BattleChatterParams, 0x20 bytes: WhichSoundIsPlaying +0, SecondAlias +4, EntityNum +8,
// LocalClientNum +0xc, CurrentPlayingSound +0x10, SndOrigin +0x14; ghidra_types.h:31300): the second alias of an
// EV_SOUND_BATTLECHATTER waits here until the first one's playback ends.
//   CG_PlayBattleChatter  t6mp 00456260 (cg_main_mp.cpp:1236-1265): plays the first alias, queues the second in the first
//                         free record (state 1, the first's playback id); none free drops it.
//   CG_CheckBattleChatter t6mp 004562f0 (cg_main_mp.cpp:142-190), once per CG_DrawActiveFrame (cg_view_mp.cpp:589):
//                         state 1 whose playback id no g_snd.playbacks record holds plays the second alias (state 2, its id);
//                         state 2 whose playback is gone frees the record (state 0).
//   CG_Init               t6mp cg_main_mp.cpp:480 clears all eight.
// ============================================================================
internal sealed class T6ClientBattleChatters(Func<int, bool> isPlaying, Func<int, Vector3, uint, int> play)
{
    internal sealed class Params
    {
        public byte WhichSoundIsPlaying;
        public uint SecondAlias;
        public int EntityNum;
        public int LocalClientNum;
        public int CurrentPlayingSound;
        public Vector3 SndOrigin;
    }

    internal const int Count = 8;
    readonly Params[] records = Enumerable.Range(0, Count).Select(_ => new Params()).ToArray();
    readonly object gate = new();

    internal Params this[int index] => records[index];

    // ===== t6mp 00456260: CG_PlayBattleChatter(localClientNum, entitynum, origin, firstSoundAlias, secondSoundAlias) =====
    // The first alias plays through CG_PlaySoundWithHandle(lcn, entitynum, origin, 0, 1.0f, id) (0049e000: -1 for id 0).
    internal void Play(int localClientNum, int entity, Vector3 origin, uint firstAlias, uint secondAlias)
    {
        int first = firstAlias == 0 ? -1 : play(entity, origin, firstAlias);
        if (secondAlias == 0) return;
        lock (gate)
        {
            foreach (var record in records)
            {
                if (record.WhichSoundIsPlaying != 0) continue;
                record.CurrentPlayingSound = first;
                record.EntityNum = entity;
                record.WhichSoundIsPlaying = 1;
                record.LocalClientNum = localClientNum;
                record.SecondAlias = secondAlias;
                record.SndOrigin = origin;
                return;
            }
        }
    }

    // ===== t6mp 004562f0: CG_CheckBattleChatter =====
    // "Playing" is the retail test: some g_snd.playbacks record holds the id (T6SndPlaybackState).
    internal void Check()
    {
        lock (gate)
        {
            foreach (var record in records)
            {
                if (record.WhichSoundIsPlaying == 0) continue;
                bool playing = isPlaying(record.CurrentPlayingSound);
                if (record.WhichSoundIsPlaying == 1)
                {
                    if (playing) continue;
                    record.CurrentPlayingSound = record.SecondAlias == 0 ? -1 : play(record.EntityNum, record.SndOrigin, record.SecondAlias);
                    record.WhichSoundIsPlaying = 2;
                }
                else if (!playing)
                    record.WhichSoundIsPlaying = 0;
            }
        }
    }

    // CG_Init's memset(cg_BattleChatters, 0, 0x100) (cg_main_mp.cpp:480).
    internal void Clear()
    {
        lock (gate)
            foreach (var record in records)
            {
                record.WhichSoundIsPlaying = 0; record.SecondAlias = 0; record.EntityNum = 0;
                record.LocalClientNum = 0; record.CurrentPlayingSound = 0; record.SndOrigin = default;
            }
    }
}

internal sealed partial class T6ClientAudioEngine
{
    T6ClientBattleChatters? battleChatters;
    T6ClientBattleChatters BattleChatters => battleChatters ??= new(id => session.Playbacks.IsPlaying(id),
        (entity, origin, alias) => PlayAliasHash(alias, entity, origin, 1f, force2D: false,
            followEntity: entity is >= 0 and < 1024, isUi: false, depth: 0));

    internal void PlayBattleChatter(int entity, Vector3 origin, uint firstAlias, uint secondAlias)
    {
        if (!IsAvailable || disposed) return;
        BattleChatters.Play(0, entity, origin, firstAlias, secondAlias);   // the port's single local client
    }

    void CheckBattleChatter() => BattleChatters.Check();
    // The cgame owner's teardown stands for the next CG_Init's memset.
    void ClearBattleChatters() => BattleChatters.Clear();
}
