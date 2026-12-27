using T6.Content;

namespace T6.Game;

/// <summary>
/// The playerState_s animation members the player animation script writes and reads (BG_PlayAnim, BG_AnimScriptAnimation /
/// Event, the condition evaluators): legs / torso animation numbers and durations, the movement type the script ran, the
/// damage direction and type, the scripted animation. Offsets are playerState_s (server GameLayout, GL.playerState_s); the
/// timers (legsTimer / torsoTimer) are the movement subset's (T6PmoveState.cs).
/// </summary>
internal sealed partial class T6PlayerState : IT6AnimPlayerState
{
    /// <summary>legsAnim (+216, retail short): the animation number in the low bits, bit 0x400 the restart toggle.</summary>
    public int LegsAnim { get; set; }

    /// <summary>torsoAnim (+218, retail short).</summary>
    public int TorsoAnim { get; set; }

    /// <summary>torsoAnimDuration (+224), milliseconds (legsAnimDuration, +220, is the movement subset's: T6PmoveState.cs).</summary>
    public int TorsoAnimDuration { get; set; }

    /// <summary>moveType (+204): the scriptAnimMoveTypes_t BG_AnimScriptAnimation last ran.</summary>
    public int MoveType { get; set; }

    /// <summary>dmgDirection (+236) / dmgType (+240): the last damage, as the damage-direction / type conditions read it.</summary>
    public int DmgDirection { get; set; }
    public int DmgType { get; set; }

    /// <summary>scriptedAnim (+1320) / scriptedAnimTime (+1324): the script-driven animation event (PMF_SCRIPTED_ANIM).</summary>
    public int ScriptedAnim { get; set; }
    public int ScriptedAnimTime { get; set; }

    // IT6AnimPlayerState reads the pmove's timers through these names.
    int IT6AnimPlayerState.LegsTimer { get => LegsTimer; set => LegsTimer = value; }
    int IT6AnimPlayerState.TorsoTimer { get => TorsoTimer; set => TorsoTimer = value; }
}

/// <summary>
/// gclient_t.ps (t6mp layout, ps at offset 0) to and from the animation members of the managed playerState, like the
/// movement and weapon bridges: Load before the managed code, Store after it.
/// </summary>
internal static class T6PlayerStateAnimBridge
{
    internal static void Load(T6GameMemory mem, uint client, T6PlayerState ps) => Sync(mem, client, ps, false);
    internal static void Store(T6GameMemory mem, uint client, T6PlayerState ps) => Sync(mem, client, ps, true);

    static void Sync(T6GameMemory m, uint c, T6PlayerState ps, bool store)
    {
        // The playerState's own widths: legsAnim / torsoAnim are shorts, the rest ints.
        int S16(int value, int offset)
        {
            if (store)
                m.I16(c + (uint)offset) = (short)value;
            else
                value = m.I16(c + (uint)offset);
            return value;
        }
        int I32(int value, int offset)
        {
            if (store)
                m.I32(c + (uint)offset) = value;
            else
                value = m.I32(c + (uint)offset);
            return value;
        }
        ps.LegsAnim = S16(ps.LegsAnim, GL.playerState_s.legsAnim);
        ps.TorsoAnim = S16(ps.TorsoAnim, GL.playerState_s.torsoAnim);
        ps.LegsAnimDuration = I32(ps.LegsAnimDuration, GL.playerState_s.legsAnimDuration);
        ps.TorsoAnimDuration = I32(ps.TorsoAnimDuration, GL.playerState_s.torsoAnimDuration);
        ps.MoveType = I32(ps.MoveType, GL.playerState_s.moveType);
        ps.DmgDirection = I32(ps.DmgDirection, GL.playerState_s.dmgDirection);
        ps.DmgType = I32(ps.DmgType, GL.playerState_s.dmgType);
        ps.ScriptedAnim = I32(ps.ScriptedAnim, GL.playerState_s.scriptedAnim);
        ps.ScriptedAnimTime = I32(ps.ScriptedAnimTime, GL.playerState_s.scriptedAnimTime);
    }
}
