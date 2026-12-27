using T6.Content.Hks;

namespace T6.Content.LuiCod;

internal sealed partial class LuiCodCgame
{
    /// <summary>cg.hudElemSound[32] (hudElemSoundInfo_t.lastPlayedTime, ghidra_types.h:90414 / :90765): the last time a hud
    /// elem's pulse text effect played its sound, indexed by hudelem_s.soundID. CG_Init's memset of cg zeroes it.</summary>
    public readonly int[] hudElemSound = new int[32];
}

internal sealed partial class LuiCodHudDraw
{
    static readonly byte[] PulseTextType = "uin_pulse_text_type"u8.ToArray();
    static readonly byte[] PulseTextDelete = "uin_pulse_text_delete"u8.ToArray();

    // ===== DrawHudElemString's pulse sounds (server 00443500, source_part47.cpp:2232-2244) =====
    // With an effect birth time (clamped to timeNow), CL_PlayTextFXPulseSounds(lcn, timeNow, SEH_PrintStrlen(text), birth,
    // fxLetterTime, fxDecayStartTime, &cg.hudElemSound[soundID].lastPlayedTime). Retail indexes hudElemSound unchecked.
    void PlayHudElemPulseSounds(int localClientNum, LuiCodCgHudElem cghe, LuiCodHudElem he, byte[] text, int fxBirthTime)
    {
        if (fxBirthTime == 0) return;
        LuiCodCgame cg = engine_.cgArray ?? throw new HksTrapException(0x00443500, "DrawHudElemString: cgArray is NULL");
        if (he.soundID >= cg.hudElemSound.Length)
            throw new HksTrapException(0x00443500, $"DrawHudElemString: hudElemSound[{he.soundID}] is past cg.hudElemSound[32]");
        CL_PlayTextFXPulseSounds(engine_.UIPlaySound, localClientNum, cghe.timeNow, SEH_PrintStrlen(text), fxBirthTime, he.fxLetterTime,
            he.fxDecayStartTime, ref cg.hudElemSound[he.soundID]);
    }

    // ===== CL_PlayTextFXPulseSounds (cl_console.cpp:140-169) =====
    // elapsed = time - birth; the typing span is strLength * letterTime and the decay starts no earlier than it. Before the
    // decay, every new letter (elapsed / letterTime letters typed since the keeper) plays "uin_pulse_text_type"; once
    // decaying, one "uin_pulse_text_delete" when the keeper predates the decay start. Both are SND_Play(name, 0, (lcn & 3)
    // << 17 | 0x80fff, NULL, NULL): the UI sound entity, as UI_PlaySound's (the port's UI sound sink) without the fade-in.
    internal static void CL_PlayTextFXPulseSounds(Action<int, byte[]?>? play, int localClientNum, int currentTime, int strLength, int fxBirthTime,
        int fxLetterTime, int fxDecayStartTime, ref int soundTimeKeeper)
    {
        int elapsed = unchecked(currentTime - fxBirthTime);
        int typing = unchecked(strLength * fxLetterTime);
        if (fxDecayStartTime < typing) fxDecayStartTime = typing;
        if (elapsed < 0) return;
        if (fxDecayStartTime < elapsed)
        {
            if (unchecked(soundTimeKeeper - fxBirthTime) < fxDecayStartTime)
            {
                play?.Invoke(localClientNum, PulseTextDelete);
                soundTimeKeeper = currentTime;
            }
        }
        else if (elapsed < typing && unchecked(soundTimeKeeper - fxBirthTime) < elapsed / fxLetterTime * fxLetterTime)
        {
            play?.Invoke(localClientNum, PulseTextType);
            soundTimeKeeper = currentTime;
        }
    }

    // ===== SEH_PrintStrlen (006a1a80, stringed_hooks.cpp:337-384) =====
    // The printed length: UTF-8 lead bytes 0xc0 / 0xe0 take 2 / 3 bytes as one character; '^' followed by a digit (not '^')
    // is a colour code (skipped with its digit), any other '^' counts; '\n' and '\r' do not count.
    internal static int SEH_PrintStrlen(ReadOnlySpan<byte> text)
    {
        int length = 0, at = 0;
        while (at < text.Length && text[at] != 0)
        {
            byte lead = text[at];
            uint character = lead;
            int size = 1;
            if ((lead & 0x80) != 0)
            {
                if ((lead & 0xe0) == 0xc0)
                {
                    size = 2;
                    character = (uint)(lead & 0x1f) << 6 | (uint)(Byte(text, at + 1) & 0x3f);
                }
                else if ((lead & 0xf0) == 0xe0)
                {
                    size = 3;
                    character = ((uint)(lead & 0xf) << 6 | (uint)(Byte(text, at + 1) & 0x3f)) << 6 | (uint)(Byte(text, at + 2) & 0x3f);
                }
            }
            at += size;
            if (character == 0x5e)
            {
                byte next = Byte(text, at);
                if (next == 0x5e || (sbyte)next < '0' || (sbyte)next > '9') ++length;
                else ++at;
            }
            else if (character != 10 && character != 13) ++length;
        }
        return length;
    }

    static byte Byte(ReadOnlySpan<byte> text, int index) => index < text.Length ? text[index] : (byte)0;
}
