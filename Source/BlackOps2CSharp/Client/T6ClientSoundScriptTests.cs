using System.Numerics;
using System.Text;
using T6.Content;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

// The client sound script state and the retail sound queues of T6ClientSoundScriptBuiltins.cs, T6SndScriptState.cs,
// T6ClientAudioEngine.BattleChatter.cs and GHudPulseTextSounds.cs.
internal static class T6ClientSoundScriptTests
{
    // CG_PlayBattleChatter (00456260) / CG_CheckBattleChatter (004562f0) over cg_BattleChatters[8].
    [HudSuite("client-battle-chatter")]
    static void BattleChatter(T6HudRig rig)
    {
        var playing = new HashSet<int>();
        var plays = new List<(int Entity, Vector3 Origin, uint Alias)>();
        int nextId = 100;
        var queue = new T6ClientBattleChatters(playing.Contains, (entity, origin, alias) =>
        {
            plays.Add((entity, origin, alias)); playing.Add(++nextId); return nextId;
        });
        queue.Play(0, 7, new(1, 2, 3), 0x11, 0x22);
        rig.Check(plays.Count == 1 && plays[0] == (7, new Vector3(1, 2, 3), 0x11u), "the first alias plays at once on the entity and origin");
        rig.Check(queue[0].WhichSoundIsPlaying == 1 && queue[0].CurrentPlayingSound == 101 && queue[0].SecondAlias == 0x22,
            "the second alias waits in record 0 (state 1) on the first's playback id");
        queue.Check();
        rig.CheckEqual(plays.Count, 1, "while the first playback is in g_snd.playbacks nothing more plays");
        playing.Remove(101);
        queue.Check();
        rig.Check(plays.Count == 2 && plays[1] == (7, new Vector3(1, 2, 3), 0x22u) && queue[0].WhichSoundIsPlaying == 2 &&
            queue[0].CurrentPlayingSound == 102, "the frame after the first ends the second plays at the queued origin (state 2)");
        queue.Check();
        rig.CheckEqual(queue[0].WhichSoundIsPlaying, (byte)2, "state 2 holds while the second plays");
        playing.Remove(102);
        queue.Check();
        rig.CheckEqual(queue[0].WhichSoundIsPlaying, (byte)0, "the record frees once the second playback is gone");

        // A missing first alias is playback -1 (CG_PlaySoundWithHandle 0049e000): the second still queues and plays next frame.
        queue.Play(0, 3, Vector3.Zero, 0, 0x33);
        rig.Check(plays.Count == 2 && queue[0].WhichSoundIsPlaying == 1 && queue[0].CurrentPlayingSound == -1,
            "first alias 0 plays nothing and queues the second on playback -1");
        queue.Check();
        rig.Check(plays.Count == 3 && plays[2].Alias == 0x33, "playback -1 is not in g_snd.playbacks: the second plays at the next check");
        queue.Clear();

        // No second alias queues nothing; a ninth queued chatter is dropped.
        queue.Play(0, 1, Vector3.Zero, 0x44, 0);
        rig.CheckEqual(queue[0].WhichSoundIsPlaying, (byte)0, "no second alias leaves the records free");
        for (int i = 0; i < T6ClientBattleChatters.Count + 1; ++i) queue.Play(0, i, Vector3.Zero, 0x50, (uint)(0x60 + i));
        rig.Check(Enumerable.Range(0, T6ClientBattleChatters.Count).All(i => queue[i].WhichSoundIsPlaying == 1 && queue[i].SecondAlias == 0x60 + i),
            "eight chatters take the eight records in order; the ninth finds none free and is dropped");
        queue.Clear();
        rig.Check(Enumerable.Range(0, T6ClientBattleChatters.Count).All(i => queue[i].WhichSoundIsPlaying == 0 && queue[i].SecondAlias == 0),
            "CG_Init's memset clears every record");
    }

    // CL_PlayTextFXPulseSounds (cl_console.cpp:140-169), SEH_PrintStrlen (006a1a80) and the soundtimescale filter (snd.cpp:2759).
    [HudSuite("client-sound-script-state")]
    static void ScriptState(T6HudRig rig)
    {
        var played = new List<string>();
        void Play(int lcn, byte[]? alias) => played.Add($"{lcn}:{Encoding.Latin1.GetString(alias!)}");
        int keeper = 0;
        // Three letters at 100 ms each from birth 1000; the decay starts at 500.
        foreach (int time in new[] { 999, 1000, 1050, 1100, 1250, 1300, 1450, 1600, 1700 })
            LuiCodHudDraw.CL_PlayTextFXPulseSounds(Play, 0, time, 3, 1000, 100, 500, ref keeper);
        rig.CheckEqual(string.Join(",", played), "0:uin_pulse_text_type,0:uin_pulse_text_type,0:uin_pulse_text_type,0:uin_pulse_text_delete",
            "one type sound per letter typed (elapsed 0, 100, 200), nothing between typing and decay, one delete once decaying");
        rig.CheckEqual(keeper, 1600, "the keeper is the time of the last sound");
        played.Clear(); keeper = 0;
        LuiCodHudDraw.CL_PlayTextFXPulseSounds(Play, 0, 1200, 2, 1000, 100, 50, ref keeper);
        rig.CheckEqual(played.Count, 0, "a decay start below the typing span is raised to it: at elapsed 200 neither typing nor decaying");
        LuiCodHudDraw.CL_PlayTextFXPulseSounds(Play, 0, 1201, 2, 1000, 100, 50, ref keeper);
        rig.CheckEqual(string.Join(",", played), "0:uin_pulse_text_delete", "past the raised decay start the delete sound plays");

        rig.CheckEqual(LuiCodHudDraw.SEH_PrintStrlen("^1ab^^c\n\0zz"u8), 5, "colour codes and newlines do not count; '^^' counts the first '^'; the terminator ends it");
        rig.CheckEqual(LuiCodHudDraw.SEH_PrintStrlen([0xc3, 0xa9, 0xe2, 0x82, 0xac, (byte)'x']), 3, "UTF-8 two- and three-byte sequences are one character each");
        rig.CheckEqual(LuiCodHudDraw.SEH_PrintStrlen("^"u8), 1, "a trailing '^' counts");

        rig.CheckEqual(T6SndDatabaseSession.FilterTimescale(1f, 0.5f, 1f), 0.5f * 0.07f + 1f * 0.93f,
            "scriptTimescale 1: the game time scale feeds the filter (0.07 new, 0.93 kept)");
        rig.CheckEqual(T6SndDatabaseSession.FilterTimescale(1f, 0.25f, 0f), 1f * 0.07f + 1f * 0.93f,
            "scriptTimescale 0: the sound time scale ignores the game's");
    }

    // SND_AliasCount (007c60a0) / SND_AliasByIndex (007c6100) / CScr_IsAliasLoop's lookup over the startup zones' banks,
    // compared with an independent capture of every registered bank (T6SndBank.Capture).
    [HudSuite("client-sound-alias-index")]
    static void AliasIndex(T6HudRig rig)
    {
        string install = rig.Game.Database.InstallRoot;
        string language = T6ContentPlugin.LocalizationLanguage(install, out _) ?? "english";
        using var database = new XAssetDatabase(install, language, T6ModeProfile.Multiplayer);
        using var sound = new T6SndClientLifetime(database, dedicated: 0, noSound: false);
        database.LoadStartupZones();
        var session = sound.Session!;
        var lists = session.Registry.Slots.Where(bank => bank != null)
            .SelectMany(bank => T6SndBank.Capture(bank!.Memory, bank.Header, new HashSet<uint>()).Aliases).ToArray();
        rig.Check(lists.Length != 0, $"the startup zones register sound banks ({session.Registry.BankCount})");
        rig.CheckEqual(session.AliasCount(), (uint)lists.Length, "getsoundcount is the alias lists of every registered bank");
        foreach (int index in new[] { 0, lists.Length / 2, lists.Length - 1 })
            rig.CheckEqual(session.AliasNameByIndex((uint)index), lists[index].Name, $"getsoundname({index}) walks the banks in slot order");
        rig.Check(session.AliasNameByIndex((uint)lists.Length) == null, "past the last alias SND_AliasByIndex is NULL");

        var unique = lists.GroupBy(list => list.Id).Where(group => group.Count() == 1).Select(group => group.First())
            .Where(list => list.Variants.Count != 0).ToArray();
        var loop = unique.FirstOrDefault(list => (list.Variants[0].Flags0 & 1) != 0);
        var oneShot = unique.FirstOrDefault(list => (list.Variants[0].Flags0 & 1) == 0);
        if (loop != null)
            rig.CheckEqual(session.IsAliasLoop(T6SndEmitterCommands.HashName(Encoding.Latin1.GetBytes(loop.Name))), 1, $"issoundloop({loop.Name}) is its head's flags0 bit 0");
        if (oneShot != null)
            rig.CheckEqual(session.IsAliasLoop(T6SndEmitterCommands.HashName(Encoding.Latin1.GetBytes(oneShot.Name))), 0, $"issoundloop({oneShot.Name}) of a one-shot is 0");
        rig.Check(loop != null && oneShot != null, "the startup banks have both a looping and a one-shot alias list");
        rig.CheckEqual(session.IsAliasLoop(T6SndEmitterCommands.HashName("no_such_alias_sound_script"u8)), 0, "a missing alias is 0");
    }
}
