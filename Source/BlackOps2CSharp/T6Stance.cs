namespace T6.Game;

/// <summary>
/// The client's preferred stance (StanceState at clients+0x2bd0). DiveToProne is retail CL_STANCE_DIVE_TO_PRONE (3): prone
/// requested while sprinting, which CL_AddCurrentStanceToCmd sends as the prone buttons plus the dive button.
/// </summary>
internal enum T6Stance { Stand, Prone, Crouch, DiveToProne }

/// <summary>
/// The local-client preferred-stance state written into each usercmd. This mirrors
/// CL_ToggleStance, IN_Stance_Down/Up and CL_StanceButtonUpdate: CTRL toggles prone,
/// while C taps crouch and becomes prone after a 300-ms hold.
/// </summary>
internal sealed class T6ClientStanceInput
{
    const int StanceHoldMilliseconds = 300;
    const int SprintStanceHoldMilliseconds = 200;

    T6Stance stanceAtButtonDown;
    int stanceButtonDownTime;
    bool stanceButtonPending;

    internal T6Stance Preferred { get; private set; }

    // CG_EntityEvent (t6mp 0x004ef7e6/0x004ef80c/0x004ef832) calls CL_SetStance
    // (0x0060f9b0) for the local player's force-stance events. The current input
    // mapping uses togglestance and +stance. The client command bridge also
    // carries direct +prone/+movedown kbutton state to preserve retail's refusal.
    internal void Force(T6Stance stance, bool directStanceHeld = false)
    {
        // CL_SetStance shares CL_ToggleStance's +prone / +movedown held-key refusal.
        if (!directStanceHeld)
            Preferred = stance;
    }

    internal void Reset()
    {
        Preferred = T6Stance.Stand;
        stanceButtonPending = false;
        stanceAtButtonDown = T6Stance.Stand;
        stanceButtonDownTime = 0;
    }

    internal void Update(int timeMilliseconds, bool stanceHeld, bool stancePressed,
        bool stanceReleased, bool togglePronePressed, bool sprinting, bool directStanceHeld = false)
    {
        // cl_input 0x004c9d00: CL_ToggleStance(CL_STANCE_PRONE); while sprinting the request is CL_STANCE_DIVE_TO_PRONE.
        if (togglePronePressed && !directStanceHeld)
        {
            T6Stance request = sprinting ? T6Stance.DiveToProne : T6Stance.Prone;
            Preferred = Preferred != request ? request : T6Stance.Stand;
        }

        // cl_input 0x004ca5c0: IN_Stance_Down.
        if (stancePressed && !directStanceHeld)
        {
            stanceButtonPending = true;
            stanceButtonDownTime = timeMilliseconds;
            if (!sprinting)
            {
                stanceAtButtonDown = Preferred;
                if (Preferred != T6Stance.Crouch)
                    Preferred = T6Stance.Crouch;
            }
        }

        // cl_input 0x004ca6f0: IN_Stance_Up runs before the per-frame hold update.
        if (stanceReleased && !directStanceHeld)
        {
            if (sprinting)
                Preferred = T6Stance.Crouch;
            else if (stanceButtonPending && stanceAtButtonDown == T6Stance.Crouch)
                Preferred = T6Stance.Stand;
            stanceButtonPending = false;
        }

        // cl_input 0x004caa50: CL_StanceButtonUpdate. Sprint uses the retail
        // 200-ms threshold and a sprinting hold selects dive-to-prone.
        if (stanceButtonPending && stanceHeld &&
            timeMilliseconds - stanceButtonDownTime >=
                (sprinting ? SprintStanceHoldMilliseconds : StanceHoldMilliseconds))
        {
            Preferred = sprinting
                ? T6Stance.DiveToProne
                : stanceAtButtonDown != T6Stance.Prone ? T6Stance.Prone : T6Stance.Stand;
            stanceButtonPending = false;
        }
    }

    /// <summary>CL's +gostand: returns true only when the press should also jump.</summary>
    internal bool GoStand()
    {
        stanceButtonPending = false;
        if (Preferred == T6Stance.Stand)
            return true;
        Preferred = T6Stance.Stand;
        return false;
    }
}
