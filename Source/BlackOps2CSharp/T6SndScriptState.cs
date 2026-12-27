namespace T6.Game;

// ============================================================================
// The g_snd state the client sound script builtins write and the bank queries they read (t6mp):
//   g_snd.scriptTimescale      SND_COMMAND_SCRIPT_TIMESCALE (SND_CommandProcess 007cde78, source_part123.cpp:2709-2714)
//   g_snd.timescale            SND_Update's filter (snd.cpp:2759-2762), read by SND_GetPitch (007c2fe0, snd.cpp:980-982)
//   g_snd.musicRequestedState  SND_COMMAND_SET_MUSIC_STATE (source_part123.cpp:2748-2750)
//   SND_AliasCount / SND_AliasByIndex (007c60a0 / 007c6100, snd_bank.cpp:37-90) over g_sb.banks[32]
// The lifetime is g_snd's: SND_Init (snd_init_client.cpp:241) zeroes it once per process, SNDL_GameReset
// (snd_local.cpp:145-160) does not clear scriptTimescale or musicRequestedState.
// ============================================================================
internal sealed partial class T6SndDatabaseSession
{
    // g_snd.entContexts is owned by the playback engine (T6ClientAudioEngine.Ambient.cs: SetEntContext / the variant selection).

    // SNDL_Update's one-time init (snd_local.cpp:239) sets scriptTimescale = 1.0 before the first frame runs; SND_Init's
    // 0.0 (snd_init_client.cpp:255) is never observable by a script.
    float scriptTimescale = 1.0f;
    // SND_Init (snd_init_client.cpp:254): g_snd.timescale = 1.0.
    float timescale = 1.0f;
    uint musicRequestedState;

    /// <summary>g_snd.scriptTimescale (soundtimescale).</summary>
    internal float ScriptTimescale { get { lock (gate) return scriptTimescale; } }
    /// <summary>g_snd.timescale, the filtered sound time scale SND_GetPitch applies to aliases with flags0 bit 8.</summary>
    internal float Timescale { get { lock (gate) return timescale; } }
    /// <summary>g_snd.musicRequestedState (soundsetmusicstate). Nothing in the recovered t6mp reads it back: the music state
    /// machine that would consume it is not in the reference.</summary>
    internal uint MusicRequestedState { get { lock (gate) return musicRequestedState; } }

    // ===== t6mp 007cde78: SND_CommandProcess case SND_COMMAND_SCRIPT_TIMESCALE =====
    // The float is copied as is (movss), NaN and infinities included.
    internal void SetScriptTimescale(float value)
    {
        lock (gate) scriptTimescale = value;
    }

    // ===== t6mp SND_CommandProcess case SND_COMMAND_SET_MUSIC_STATE (source_part123.cpp:2748-2750) =====
    internal void SetMusicRequestedState(uint state)
    {
        lock (gate) musicRequestedState = state;
    }

    // ===== SND_Update (snd.cpp:2759-2762): the per-frame time scale filter =====
    // timescale = (gameState.timescale * scriptTimescale + (1 - scriptTimescale)) * 0.07 + timescale * 0.93
    // (DCONSTsnd_timescale_filter 00aba2c0 = 0.07, ___real_3f6e147b = 0.93). gameState.timescale is
    // Com_GetTimescaleForSnd (common.cpp:472), pushed by SND_COMMAND_SET_GAME_STATE every client frame.
    internal const float TimescaleFilter = 0.07f;
    internal const float TimescaleDecay = 0.93f; // ___real_3f6e147b
    internal void UpdateTimescale(float gameTimescale)
    {
        lock (gate) timescale = FilterTimescale(timescale, gameTimescale, scriptTimescale);
    }
    internal static float FilterTimescale(float previous, float gameTimescale, float scriptTimescale) =>
        (gameTimescale * scriptTimescale + (1.0f - scriptTimescale)) * TimescaleFilter + previous * TimescaleDecay;

    // ===== t6mp 007c9940: SND_IsValidContext(type, value) =====
    // A driver-globals context of that type lists the value among its eight values. Retail dereferences
    // g_snd.global_constants unchecked; without driver globals no context is valid here.
    internal bool IsValidContext(uint type, uint value)
    {
        var driver = ResolveDriverGlobals();
        if (driver == null) return false;
        foreach (var context in driver.Contexts)
            if (context.Type == type)
                for (int i = 0; i < Math.Min(8, context.Values.Count); ++i)
                    if (context.Values[i] == value) return true;
        return false;
    }

    // ===== t6mp 007c60a0: SND_AliasCount =====
    // The sum of aliasCount (SndBank +4) over the registered banks of g_sb.banks[32].
    internal uint AliasCount()
    {
        lock (gate)
        {
            uint count = 0;
            foreach (var bank in Registry.Slots)
                if (bank != null) count = unchecked(count + bank.Memory.U32(bank.Header + 4));
            return count;
        }
    }

    // ===== t6mp 007c6100: SND_AliasByIndex(index) -> list->name =====
    // The index runs over the banks in slot order; the list is bank->alias + (index - the counts before it) (20-byte
    // SndAliasList, name at +0). Null past the last alias (CScr_GetAliasName then dereferences it).
    internal string? AliasNameByIndex(uint index)
    {
        lock (gate)
        {
            uint before = 0;
            foreach (var bank in Registry.Slots)
            {
                if (bank == null) continue;
                uint total = unchecked(bank.Memory.U32(bank.Header + 4) + before);
                if (index < total)
                {
                    uint list = checked(bank.Memory.U32(bank.Header + 8) + (index - before) * 20u);
                    uint name = bank.Memory.U32(list);
                    return name == 0 ? "" : bank.Memory.CString(name);
                }
                before = total;
            }
            return null;
        }
    }

    // ===== CScr_IsAliasLoop's lookup (t6mp 0047bdd0 body): SND_BankAliasLookup(id), then head->flags0 & 1 =====
    // 0 for hash 0 and for a missing or empty list (the caller tests g_snd.init first).
    internal int IsAliasLoop(uint id)
    {
        lock (gate)
        {
            if (id == 0) return 0;
            if (Registry.Alias(id) is not { } found) return 0;
            var (bank, list) = found;
            if (bank.Memory.U32(list + 12) == 0) return 0;
            uint head = bank.Memory.U32(list + 8);
            return (int)(bank.Memory.U32(head + 24) & 1);   // SndAlias.flags0 (+0x18)
        }
    }
}
