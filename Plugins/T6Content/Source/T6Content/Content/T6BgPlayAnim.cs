namespace T6.Content;

// BG_PlayAnim (0082ddb0), BG_ExecuteCommand (0082e190) and the pmove-side entry points BG_AnimScriptAnimation (0082e310) /
// BG_AnimScriptEvent (0082e450): choosing a script command (T6AnimScriptSelect) and writing the result into the playerState's
// legs / torso animation state. Reference: Game/Shared/src/BG/bg_animation.cpp. The client then renders the playerState's
// animation numbers through the anim tree (BG_PlayerAnimation, not here).

/// <summary>The playerState_s animation members BG_PlayAnim reads and writes.</summary>
public interface IT6AnimPlayerState
{
    /// <summary>ps->legsAnim / torsoAnim: the animation index in the low bits, bit 0x400 the restart toggle.</summary>
    int LegsAnim { get; set; }
    int TorsoAnim { get; set; }
    int LegsAnimDuration { get; set; }
    int TorsoAnimDuration { get; set; }
    int LegsTimer { get; set; }
    int TorsoTimer { get; set; }
    /// <summary>ps->moveType: BG_AnimScriptAnimation records the movement type it ran.</summary>
    int MoveType { get; set; }
}

/// <summary>The dvars and callbacks BG_PlayAnim / BG_ExecuteCommand consult.</summary>
public sealed class T6AnimPlayEnvironment
{
    /// <summary><c>bg_forceDurationOverride</c> (default -1).</summary>
    public int ForceDurationOverride { get; init; } = -1;
    /// <summary><c>bg_forceAnimOverrideTimerCheck</c> (default false).</summary>
    public bool ForceAnimOverrideTimerCheck { get; init; }
    /// <summary><c>bg_playerAnimStanceAllowMovementInteruptTime</c> (default 200).</summary>
    public int StanceAllowMovementInterruptTime { get; init; } = 200;
    /// <summary>The script command's sound alias is played by the host (the retail <c>playSoundAlias(clientNum, alias)</c> callback).</summary>
    public Action<int, string>? PlaySoundAlias { get; init; }
}

public static class T6BgPlayAnim
{
    // scriptAnimBodyParts_t.
    const int BodyLegs = 1, BodyTorso = 2, BodyBoth = 3;
    // Retail rounds a "no animation" slot to this many milliseconds of slack when it derives a duration (BG_ExecuteCommand adds 0x32).
    const int DurationSlack = 0x32;
    // animation_s.flags tested here beyond the ones the script parse sets (T6AnimScriptBuilder.Flag*).
    const uint FlagSetTimer = 0x200;
    // ps->legsAnim / torsoAnim: the animation number mask and the restart toggle bit.
    const int AnimNumberMask = ~0x400, AnimToggleBit = 0x400;
    // bg_maxWeaponAnimScale (server 00ab6f3c = 0.66f) and the clamp BG_AnimScriptEvent applies: 1 +- maxScale.
    const float MaxWeaponAnimScale = 0.66f, ScaleLow = 0.34f, ScaleHigh = 1.66f;

    /// <summary>BG_PlayAnim: returns the duration when the legs animation changed, else -1.</summary>
    public static int PlayAnim(IT6AnimPlayerState ps, T6AnimScriptData data, T6AnimPlayEnvironment env, int animNum, int bodyPart,
        int forceDuration, int setTimer, int isContinue, int force)
    {
        T6AnimEntry anim = data.Animations[animNum];
        bool legsChanged = false;
        float rate = anim.ForceAnimRate;
        if (rate <= 0f)
            rate = 1f;
        if (env.ForceDurationOverride >= 1)
            forceDuration = env.ForceDurationOverride;
        int duration = forceDuration == 0
            ? (int)((float)anim.Duration / rate) + DurationSlack
            : (int)((float)forceDuration / rate);

        if (bodyPart is BodyLegs or BodyBoth)
        {
            int legs = ps.LegsAnim & AnimNumberMask;
            bool skip = false;
            if (force == 0 && legs != animNum)
            {
                if (env.ForceAnimOverrideTimerCheck && ps.LegsTimer >= DurationSlack)
                {
                    skip = true; // LAB_0082dfc9 with force == 0
                }
                else
                {
                    T6AnimEntry current = data.Animations[legs];
                    if ((current.Flags & T6AnimScriptBuilder.FlagAllowMovementInterrupt) != 0 && (anim.MoveSpeed != 0f || anim.RotSpeed != 0f))
                    {
                        bool keep = false;
                        if (env.StanceAllowMovementInterruptTime != 0)
                        {
                            int limit = ps.LegsAnimDuration - env.StanceAllowMovementInterruptTime;
                            if (limit < DurationSlack)
                                limit = DurationSlack;
                            keep = limit <= ps.LegsTimer;
                        }
                        if (!keep)
                            force = 1;
                    }
                }
            }
            // LAB_0082dfc0: a running timer blocks the change unless it is forced.
            if (!skip && ps.LegsTimer > DurationSlack - 1 && force == 0)
                skip = true;
            if (!skip)
            {
                int timer;
                if (isContinue == 0 || legs != animNum)
                {
                    legsChanged = true;
                    ps.LegsAnimDuration = duration;
                    ps.LegsAnim = (~ps.LegsAnim & AnimToggleBit) | (ushort)animNum;
                    timer = setTimer;
                }
                else if (setTimer == 0)
                {
                    timer = 0;
                }
                else
                {
                    timer = (int)(anim.Flags & FlagSetTimer);
                }
                if (timer != 0)
                    ps.LegsTimer = duration;
            }
            if (bodyPart != BodyBoth)
                return legsChanged ? duration : -1;
            animNum = 0;
            anim = data.Animations[animNum];
        }
        else if (bodyPart != BodyTorso)
        {
            return -1;
        }

        int torso = ps.TorsoAnim & AnimNumberMask;
        bool torsoSkip = false;
        if (force == 0 && torso != animNum)
        {
            if (env.ForceAnimOverrideTimerCheck && ps.TorsoTimer >= DurationSlack)
            {
                torsoSkip = force == 0; // LAB_0082e0f6
            }
            else
            {
                if (bodyPart == BodyTorso && (data.Animations[torso].Flags & T6AnimScriptBuilder.FlagReloadAnim) != 0 &&
                    (anim.Flags & T6AnimScriptBuilder.FlagAllowReloadInterrupt) != 0)
                    force = 1;
                if (ps.TorsoTimer > DurationSlack - 1 && force == 0)
                    torsoSkip = true;
            }
        }
        else if (ps.TorsoTimer > DurationSlack - 1 && force == 0)
        {
            torsoSkip = true;
        }
        if (!torsoSkip)
        {
            if (isContinue == 0 || torso != animNum)
            {
                ps.TorsoAnim = (~ps.TorsoAnim & AnimToggleBit) | (ushort)animNum;
                if (setTimer != 0)
                    ps.TorsoTimer = duration;
                ps.TorsoAnimDuration = duration;
            }
            else if (setTimer != 0 && (anim.Flags & FlagSetTimer) != 0)
            {
                ps.TorsoTimer = duration;
            }
        }
        return legsChanged ? duration : -1;
    }

    /// <summary>BG_ExecuteCommand: plays a script command's body parts; returns the forced duration when a legs / both part changed.</summary>
    public static int ExecuteCommand(IT6AnimPlayerState ps, int clientNum, T6AnimScriptData data, T6AnimPlayEnvironment env,
        T6AnimScriptCommand command, int setTimer, int isContinue, int force)
    {
        int forceDuration = -1;
        bool changed = false;
        int DurationOf(int animIndex, int part)
        {
            T6AnimEntry anim = data.Animations[animIndex];
            return ((anim.Flags & T6AnimScriptBuilder.FlagDuration16) == 0 ? command.AnimDuration[part] : anim.Duration) + DurationSlack;
        }
        short first = command.BodyPart[0];
        if (first != 0)
        {
            int animNum = command.AnimIndex[0];
            forceDuration = DurationOf(animNum, 0);
            int result = PlayAnim(ps, data, env, animNum, first, forceDuration, setTimer, isContinue, force);
            if (first is 1 or 3)
                changed = result >= 0;
        }
        short second = command.BodyPart[1];
        if (second != 0)
        {
            // Retail reads the first part's flags / duration here (command->animIndex[0]) for the second part's forced duration.
            forceDuration = DurationOf(command.AnimIndex[0], 0);
            int result = PlayAnim(ps, data, env, command.AnimIndex[1], second, forceDuration, setTimer, isContinue, force);
            if (command.BodyPart[0] is 1 or 3)
                changed = result >= 0;
        }
        if (command.SoundAlias is { } alias)
            env.PlaySoundAlias?.Invoke(clientNum, alias);
        return changed ? forceDuration : -1;
    }

    /// <summary>
    /// BG_AnimScriptAnimation: the script's choice for a movement type played into the playerState. Returns 1 when the animation
    /// changed, 0 when the command did not change one, -1 when nothing was chosen.
    /// </summary>
    public static int AnimScriptAnimation(IT6AnimPlayerState ps, T6AnimPmoveInput pm, T6AnimScriptData data,
        T6AnimClientConditions conditions, IT6AnimEvalEnvironment evalEnvironment, T6AnimPlayEnvironment env, int moveType, int force)
    {
        T6AnimScriptCommand? command = T6AnimScriptSelect.Animation(data, conditions, pm, evalEnvironment, moveType);
        if (command is null)
            return -1;
        ps.MoveType = moveType;
        return ExecuteCommand(ps, pm.ClientNum, data, env, command, 0, 1, force) != -1 ? 1 : 0;
    }

    /// <summary>
    /// BG_AnimScriptEvent: the script's choice for an event; first scales the chosen command's animations to the weapon time
    /// (flags weaponTimeScale / weaponDelayScale), then plays it. Returns the forced duration, or -1.
    /// </summary>
    public static int AnimScriptEvent(IT6AnimPlayerState ps, T6AnimPmoveInput pm, T6AnimScriptData data, T6AnimClientConditions conditions,
        IT6AnimEvalEnvironment evalEnvironment, T6AnimPlayEnvironment env, int scriptEvent, int isContinue, int force, ref uint holdrand)
    {
        T6AnimScriptCommand? command = T6AnimScriptSelect.Event(data, conditions, pm, evalEnvironment, scriptEvent, ref holdrand);
        if (command is null)
            return -1;
        // Both animation slots of the command (retail walks animIndex[0..1], even an unused second slot, which is animation 0).
        for (int part = 0; part < 2; ++part)
        {
            T6AnimEntry anim = data.Animations[command.AnimIndex[part]];
            int time;
            if ((anim.Flags & T6AnimScriptBuilder.FlagWeaponTimeScale) != 0)
                time = pm.WeaponTime;
            else if ((anim.Flags & T6AnimScriptBuilder.FlagWeaponDelayScale) != 0)
                time = pm.WeaponDelay;
            else
                continue;
            float scale = (float)anim.Duration / time;
            float delta = scale - 1f;
            if (MaxWeaponAnimScale < MathF.Abs(delta))
                scale = delta > 0 ? ScaleHigh : ScaleLow;
            anim.ForceAnimRate = scale;
        }
        return ExecuteCommand(ps, pm.ClientNum, data, env, command, 1, isContinue, force);
    }
}
