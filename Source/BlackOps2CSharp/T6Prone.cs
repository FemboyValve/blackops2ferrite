using System;

namespace T6.Game;

/// <summary>
/// Source-backed, game-specific pieces of the T6 prone path. These do not activate prone:
/// BG_CheckProne's body/slope traces must be ported before CanEnterProne's callback can be supplied.
/// </summary>
internal static class T6Prone
{
    internal const int StandingViewHeight = 60;
    internal const int CrouchViewHeight = 40;
    internal const int ProneViewHeight = 11;
    internal enum HeightTransition { CrouchProne, CrouchStand, ProneCrouch, StandCrouch }

    // viewLerp_* in the initialized server data image, offsets 0x00bb4d40,
    // 0x00bb4cf8, 0x00bb4d98, 0x00bb4cb0 respectively. The final -1 entry is
    // the retail sentinel and is not a keyframe.
    static readonly (int Fraction, float Percent)[] CrouchProne =
        [(0, 1f), (11, .931f), (22, .759f), (34, .483f), (45, .172f),
         (50, .138f), (55, .172f), (70, .241f), (90, .207f), (100, 0f), (-1, 0f)];
    static readonly (int Fraction, float Percent)[] CrouchStand =
        [(0, 0f), (5, .025f), (10, .075f), (20, .2f), (70, .8f),
         (96, .925f), (99, .975f), (100, 1f), (-1, 0f)];
    static readonly (int Fraction, float Percent)[] ProneCrouch =
        [(0, 0f), (5, -.034f), (30, .345f), (50, .483f), (67, .69f),
         (83, .79f), (100, 1f), (-1, 0f)];
    static readonly (int Fraction, float Percent)[] StandCrouch =
        [(0, 1f), (1, .975f), (4, .925f), (30, .8f), (80, .2f),
         (90, .075f), (95, .025f), (100, 0f), (-1, 0f)];

    // PM_ViewHeightTableLerp, source_part100.cpp server 0x0084add0.
    // Preserve the source's lower endpoint, exact-key and sentinel behavior.
    internal static ReadOnlySpan<(int Fraction, float Percent)> Waypoints(HeightTransition transition) =>
        transition switch
        {
            HeightTransition.CrouchProne => CrouchProne,
            HeightTransition.CrouchStand => CrouchStand,
            HeightTransition.ProneCrouch => ProneCrouch,
            HeightTransition.StandCrouch => StandCrouch,
            _ => throw new ArgumentOutOfRangeException(nameof(transition))
        };

    internal static float ViewHeightTableLerp(int fraction, HeightTransition transition)
    {
        ReadOnlySpan<(int Fraction, float Percent)> table = Waypoints(transition);
        int low = transition is HeightTransition.CrouchProne or HeightTransition.ProneCrouch
            ? ProneViewHeight : CrouchViewHeight;
        int high = transition is HeightTransition.CrouchProne or HeightTransition.ProneCrouch
            ? CrouchViewHeight : StandingViewHeight;
        if (fraction == 0)
            return low;
        float range = high - low;
        int index = 1;
        while (true)
        {
            if (table[index].Fraction == fraction)
                return table[index].Percent * range + low;
            if (fraction <= table[index].Fraction)
                break;
            index++;
            if (table[index].Fraction == -1)
                return low;
        }
        float t = (float)(fraction - table[index - 1].Fraction) /
            (table[index].Fraction - table[index - 1].Fraction);
        return (t * (table[index].Percent - table[index - 1].Percent) +
            table[index - 1].Percent) * range + low;
    }

    // PlayerProneAllowed, bg_pmove.obj server 0x0084b390. The callback represents the
    // full BG_CheckProne(..., false, true, true, PCT_CLIENT, ...) call, not a capsule overlap.
    internal static bool CanEnterProne(bool weaponBlocksProne, bool alreadyProne,
        bool grounded, int waterLevel, Func<bool> checkProne)
    {
        if (weaponBlocksProne)
            return false;
        if (alreadyProne)
            return true;
        return grounded && waterLevel < 1 && checkProne();
    }

    // PM_GetEffectiveStance, bg_pmove.obj server 0x008470a0.
    // 0 = standing, 1 = prone, 2 = crouched.
    internal static int EffectiveStance(int viewHeightTarget, int waterLevel)
    {
        if (viewHeightTarget != 22)
            return viewHeightTarget == CrouchViewHeight ? 2 : (viewHeightTarget == ProneViewHeight ? 1 : 0);
        if (waterLevel > 2)
            return 0;
        return waterLevel == 0 ? 1 : 2;
    }

    // PM_GetViewHeightLerp, source_part99.cpp server 0x0084ae80. A zero return
    // means this is not the requested transition, rather than a completed lerp. The "from the standing view height"
    // transition test compares with the player_standingViewHeight dvar (server 0x0084aeb2..0x0084aebe, t6mp 0x00943f1e inlined
    // into PM_CmdScaleForStance), not the 60 default. t6mp inlines the call and divides by the duration except for the
    // prone transition (600 ms), which it multiplies by the float reciprocal 0x3ada740e (t6mp 0x00943e9a); the server divides.
    internal static float ViewHeightLerp(int fromHeight, int toHeight, int targetHeight,
        bool lerpDown, int lerpStartTime, int commandTime, int standingViewHeight)
    {
        if (lerpStartTime == 0 || toHeight != targetHeight)
            return 0f;
        if (toHeight == CrouchViewHeight &&
            !(fromHeight == ProneViewHeight && !lerpDown) &&
            (fromHeight != standingViewHeight || !lerpDown))
            return 0f;
        int duration = targetHeight == ProneViewHeight ? 600 :
            targetHeight == CrouchViewHeight ? (lerpDown ? 200 : 400) : 200;
        int elapsed = unchecked(commandTime - lerpStartTime);
        float fraction = T6Arithmetic.IsClient && targetHeight == ProneViewHeight
            ? (float)elapsed * BitConverter.UInt32BitsToSingle(0x3ada740e) // 1/600 (t6mp 0x00beb314)
            : (float)elapsed / duration;
        return Math.Clamp(fraction, 0f, 1f);
    }

    // PM_CmdScaleForStance, source_part99.cpp server 0x008473c0.
    // The retail data image stores MIN_EDGE_RATIO_STICK = 0.15f; the crouch
    // factor is literal 0x3f266666 (0.649999976f).
    internal static float SpeedFactor(bool sliding, int effectiveStance, float crouchToProne,
        float proneToCrouch)
    {
        const float prone = 0.15f;
        const float crouch = 0.6499999761581421f;
        if (sliding)
            return 1f;
        if (crouchToProne != 0f)
            return (1f - crouchToProne) * crouch + crouchToProne * prone;
        if (proneToCrouch != 0f)
            return (1f - proneToCrouch) * prone + proneToCrouch * crouch;
        return effectiveStance == 1 ? prone : effectiveStance == 2 ? crouch : 1f;
    }

    // PM_GetWaterLevel (server 0x0084ac10). These initialized-data values are
    // 0.05, 0.4, 38, 0.75, 0.9 and 1.0 of the 60-unit standing view height.
    internal static int WaterLevel(float originZ, float waterHeight)
    {
        float depth = waterHeight - originZ;
        if (60f <= depth) return 6;
        if (54f <= depth) return 5;
        if (45f <= depth) return 4;
        if (38f <= depth) return 3;
        if (24f <= depth) return 2;
        if (3f <= depth) return 1;
        return 0;
    }


    // PM_UpdatePronePitch's 70-degrees-per-second wrapped approach.
    internal static float UpdatePitch(float current, float target, float frameTime)
    {
        float turns = (target - current) * (1f / 360f);
        float delta = T6Angles.WrapSignedTurns(turns);
        if (delta != 0f)
        {
            float limit = frameTime * 70f;
            current += MathF.Abs(delta) <= limit ? delta : MathF.CopySign(limit, delta);
            turns = current * (1f / 360f);
            current = T6Angles.WrapSignedTurns(turns);
        }
        return current;
    }
}

/// <summary>
/// PM_ViewHeightAdjust (bg_pmove, server 0x0084af40): moves ps.viewHeightCurrent toward ps.viewHeightTarget. A stance target
/// (prone 11, crouch 40, standing) runs a timed lerp over the retail waypoint tables (600 ms into prone, 400 / 200 ms
/// between crouch and standing, 200 ms out of the others), reversing it in place when the target flips mid-lerp; any other
/// target slides at 180 units per second. It works on the playerState fields (viewHeightLerpTime / Target / Down) directly,
/// so the stance code and the movement scale share one state.
/// </summary>
internal static class T6ViewHeightAdjust
{
    internal static void Adjust(T6Pmove pm, T6Pml pml)
    {
        T6PlayerState ps = pm.Ps;
        int standing = pm.Dvars.PlayerStandingViewHeight;
        int commandTime = pm.Cmd.ServerTime;
        int target = ps.ViewHeightTarget;
        if (target == 0 || ps.ViewHeightCurrent == 0f)
        {
            ps.ViewHeightCurrent = ps.PmType == (int)T6PmType.Spectator ? 0f : target;
            return;
        }
        if (ps.ViewHeightCurrent == (float)target && ps.ViewHeightLerpTime == 0)
            return;

        // bg_ads: lowering the view while aiming kicks the aim spread scale to its maximum.
        if (pm.Dvars.BgAds && ps.ViewHeightCurrent > (float)target)
            ps.AimSpreadScale = 255f;

        if (target != T6Prone.ProneViewHeight && target != T6Prone.CrouchViewHeight && target != standing)
        {
            // Not a stance height: slide at 180 units per second.
            ps.ViewHeightLerpTime = 0;
            float amount = pml.Frametime * 180f;
            float height = (float)target;
            if (height > ps.ViewHeightCurrent)
            {
                ps.ViewHeightCurrent = amount + ps.ViewHeightCurrent;
                if (!(ps.ViewHeightCurrent < height))
                    ps.ViewHeightCurrent = height;
            }
            else
            {
                ps.ViewHeightCurrent -= amount;
                if (!(height < ps.ViewHeightCurrent))
                    ps.ViewHeightCurrent = height;
            }
            return;
        }

        int fraction = 0;
        if (ps.ViewHeightLerpTime != 0)
        {
            int duration = LerpDuration(ps.ViewHeightLerpTarget, ps.ViewHeightLerpDown != 0);
            fraction = unchecked((commandTime - ps.ViewHeightLerpTime) * 100) / duration;
            if (fraction < 0)
                fraction = 0;
            if (fraction < 100)
                ps.ViewHeightCurrent = HeightAtFraction(ps, fraction, standing);
            else
            {
                fraction = 100;
                if (ps.PmType == (int)T6PmType.LastStandTransition)
                    ps.PmType = (int)T6PmType.Normal;
                ps.ViewHeightCurrent = ps.ViewHeightLerpTarget;
                ps.ViewHeightLerpTime = 0;
            }
        }

        if (ps.ViewHeightLerpTime == 0)
        {
            // No lerp running: start one toward the target when the height is not there yet.
            float current = ps.ViewHeightCurrent;
            if (current == (float)target)
                return;
            ps.ViewHeightLerpTime = commandTime;
            if (target == T6Prone.ProneViewHeight)
            {
                ps.ViewHeightLerpDown = 1;
                ps.ViewHeightLerpTarget = current > T6Prone.CrouchViewHeight ? T6Prone.CrouchViewHeight : T6Prone.ProneViewHeight;
                return;
            }
            if (target == T6Prone.CrouchViewHeight)
            {
                ps.ViewHeightLerpDown = current > (float)target ? 1 : 0;
                ps.ViewHeightLerpTarget = T6Prone.CrouchViewHeight;
                return;
            }
            ps.ViewHeightLerpDown = 0;
            ps.ViewHeightLerpTarget = T6Prone.CrouchViewHeight > current ? T6Prone.CrouchViewHeight : standing;
            return;
        }

        // A lerp is running: a target on the other side of its end reverses it in place.
        int oldTarget = ps.ViewHeightLerpTarget;
        if (target == oldTarget)
            return;
        bool down = ps.ViewHeightLerpDown != 0;
        if (target < oldTarget ? down : !down)
            return;
        int remaining = 100 - fraction;
        down = !down;
        ps.ViewHeightLerpDown = down ? 1 : 0;
        if (down)
        {
            if (oldTarget == standing)
                ps.ViewHeightLerpTarget = T6Prone.CrouchViewHeight;
            else if (oldTarget == T6Prone.CrouchViewHeight)
                ps.ViewHeightLerpTarget = T6Prone.ProneViewHeight;
        }
        else if (oldTarget == T6Prone.ProneViewHeight)
            ps.ViewHeightLerpTarget = T6Prone.CrouchViewHeight;
        else if (oldTarget == T6Prone.CrouchViewHeight)
            ps.ViewHeightLerpTarget = standing;
        if (remaining == 100)
        {
            ps.ViewHeightCurrent = ps.ViewHeightLerpTarget;
            ps.ViewHeightLerpTime = 0;
            return;
        }
        int newDuration = LerpDuration(ps.ViewHeightLerpTarget, down);
        ps.ViewHeightLerpTime = commandTime - (int)((float)remaining * 0.01f * newDuration);
    }

    // PM_GetViewHeightLerpTime (0x0084adb0) with the prone case the callers test first: 600 into prone, 400 / 200 for
    // a crouch target by direction, 200 otherwise.
    internal static int LerpDuration(int lerpTarget, bool down) =>
        lerpTarget == T6Prone.ProneViewHeight ? 600 : lerpTarget == T6Prone.CrouchViewHeight ? (down ? 200 : 400) : 200;

    static float HeightAtFraction(T6PlayerState ps, int fraction, int standing)
    {
        int lerpTarget = ps.ViewHeightLerpTarget;
        T6Prone.HeightTransition transition = lerpTarget == T6Prone.ProneViewHeight
            ? T6Prone.HeightTransition.CrouchProne
            : lerpTarget == T6Prone.CrouchViewHeight
                ? (ps.ViewHeightLerpDown != 0 ? T6Prone.HeightTransition.StandCrouch : T6Prone.HeightTransition.ProneCrouch)
                : T6Prone.HeightTransition.CrouchStand;
        return T6Prone.ViewHeightTableLerp(fraction, transition);
    }
}
