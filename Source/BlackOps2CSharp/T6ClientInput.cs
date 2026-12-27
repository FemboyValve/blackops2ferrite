using T6.Content.LuiCod;

namespace T6.Game;

/// <summary>
/// One frame of player input in platform-neutral terms: what a keyboard, mouse or gamepad layer reports before it becomes a
/// usercmd. The input device mapping (which key, which stick, how sensitive) belongs to the layer that fills this; the
/// retail command encoding belongs to <see cref="T6UserCmdBuilder"/>.
/// </summary>
/// <param name="MoveForward">Forward axis, -1 (back) to 1 (forward).</param>
/// <param name="MoveRight">Right axis, -1 (left) to 1 (right).</param>
/// <param name="LookPitchDown">Pitch change this frame in degrees, positive looking down.</param>
/// <param name="LookYawLeft">Yaw change this frame in degrees, positive turning left (counter-clockwise).</param>
/// <param name="Sprint">The sprint button is held.</param>
/// <param name="JumpPressed">The jump button went down this frame.</param>
/// <param name="JumpHeld">The jump button is down.</param>
/// <param name="StanceHeld">The stance (crouch / prone) button is down.</param>
/// <param name="StancePressed">The stance button went down this frame.</param>
/// <param name="StanceReleased">The stance button went up this frame.</param>
/// <param name="TogglePronePressed">The prone toggle button went down this frame.</param>
/// <param name="ClientButtonBits0">
/// usercmd button_bits.array[0] bits the retail client's key bindings produced this frame (CL_CmdButtons over the client's
/// kbuttons: today +leanleft / +leanright, <see cref="T6ButtonBits.LeanNegative"/> / <see cref="T6ButtonBits.LeanPositive"/>,
/// which the T6Content client latches from the retail bindings, default_mp_controls.cfg q / e) and the weapon buttons
/// (attack, melee, frag, smoke, reload, activate, usereload, holdbreath, the ADS hold), with the stance buttons masked out.
/// </param>
/// <param name="Weapon">
/// The rest of what the client's bindings hold for the command: button word 1, the ADS request inputs of CL_KeyMove and
/// the weapon-selection requests (<see cref="T6WeaponControls"/>).
/// </param>
/// <param name="DirectStanceHeld">The binding table's +prone or +movedown kbutton is active; retail refuses preferred-stance changes while either is held.</param>
internal readonly record struct T6InputSample(float MoveForward, float MoveRight, float LookPitchDown, float LookYawLeft,
    bool Sprint, bool JumpPressed, bool JumpHeld, bool StanceHeld, bool StancePressed, bool StanceReleased,
    bool TogglePronePressed, uint ClientButtonBits0 = 0, T6WeaponControls Weapon = default, bool DirectStanceHeld = false);

/// <summary>
/// The client half of command creation (CL_CreateCmd; t6mp client CL_KeyMove 0x007e6a80 / CL_FinishMove 0x00614710): input becomes a usercmd and nothing
/// else. It owns the client's view angles (cl-&gt;viewangles, which only the input moves; the playerState's view follows from
/// the command through PM_UpdateViewAngles), the preferred stance (<see cref="T6ClientStanceInput"/>) and the +gostand
/// latch. The pmove that consumes the command is shared with the server (<see cref="T6PmoveDriver"/>).
/// </summary>
internal sealed class T6UserCmdBuilder : T6.Content.LuiCod.ILuiCodClientViewAngles
{
    internal delegate void PostMovementCommand(ref uint buttons0);
    internal PostMovementCommand? SpectatorCommandStage { get; set; }
    /// <summary>Location selection stage (KEYCATCH_LOCATION_SELECTION): when active, returns true to freeze view and
    /// movement and packs SelectedLocationX/Y/Yaw plus confirm (0x8000) / cancel (0x4000) button bits.</summary>
    internal delegate bool LocationSelectionCommand(in T6InputSample input, T6UserCmd cmd);
    internal LocationSelectionCommand? LocationSelectionStage { get; set; }
    /// <summary>CL_MouseMove's aim-assist arm (t6zm 004fbe3e..004fbeff): the command so far, its lastInput, and the client's
    /// view pitch / yaw, which the arm may replace; it writes the command's meleeChargeEnt / meleeChargeDist.</summary>
    internal delegate void MouseAimStage(T6UserCmd cmd, int lastInput, ref float pitch, ref float yaw);
    internal MouseAimStage? AimAssistStage { get; set; }
    // cl_input CL_KeyMove: forwardmove / rightmove = (int)(axis * 127), clamped to a signed byte.
    const float MoveScale = 127f;

    readonly T6ClientStanceInput stance = new();
    readonly T6WeaponSelectState weapons = new();
    T6CgView? damageKickSource;
    Func<bool>? useClientDamageKick;
    internal void BindDamageKick(T6CgView source,Func<bool> enabled)
    {damageKickSource=source;useClientDamageKick=enabled;}
    // CL_CmdButtons: the jump bit stays set while +gostand is held, and +gostand only jumps when the press did not first
    // stand the player up.
    bool jumpKeyActive;
    bool directStanceHeld;
    int stanceEventSequence;
    int? stanceEventClient;
    bool haveStanceEventSequence;

    /// <summary>cl-&gt;viewangles pitch (positive looking down) and yaw in degrees.</summary>
    public float ViewPitch { get; private set; }
    public float ViewYaw { get; private set; }
    public float ViewRoll { get; private set; }

    System.Numerics.Vector3 T6.Content.LuiCod.ILuiCodClientViewAngles.GetViewAngles(int localClientNum)
    {
        if (localClientNum != 0) throw new ArgumentOutOfRangeException(nameof(localClientNum));
        return new(ViewPitch, ViewYaw, ViewRoll);
    }

    void T6.Content.LuiCod.ILuiCodClientViewAngles.SetViewAngles(int localClientNum, System.Numerics.Vector3 angles)
    {
        if (localClientNum != 0) throw new ArgumentOutOfRangeException(nameof(localClientNum));
        ViewPitch = angles.X; ViewYaw = angles.Y; ViewRoll = angles.Z;
    }

    /// <summary>The preferred stance the stance buttons have selected.</summary>
    public T6Stance PreferredStance => stance.Preferred;

    /// <summary>The client's weapon-select state (cg.weaponSelect / equippedOffHand); the server commands 'h' and '\' drive it.</summary>
    public T6WeaponSelectState Weapons => weapons;

    /// <summary>The first snapshot of a level reached the client (CG_SetInitialSnapshot): seeds the weapon select from its playerState.</summary>
    public void InitialSnapshot(T6PlayerState ps) => weapons.SeedInitialSnapshot(ps);

    /// <summary>
    /// CG_Respawn: the playerState's spawn counter changed (or the first prediction): the equipped offhand follows the new
    /// playerState and the preferred stance returns to stand (0060f9b0(lcn, 0) at 0045c559). Retail skips the stance reset
    /// while the +prone / +movedown kbuttons are held; the latest command sample carries those binding-table guards.
    /// </summary>
    public void Respawn(T6PlayerState ps)
    {
        weapons.Respawn(ps);
        stance.Force(T6Stance.Stand, directStanceHeld);
    }

    /// <summary>A new local simulation/session starts a new predictable-event history, even with the same client number.</summary>
    public void ResetInput(T6PlayerState? predicted = null)
    {
        stance.Reset();
        forcedStances.Clear();
        jumpKeyActive = false;
        directStanceHeld = false;
        stanceEventSequence = predicted?.PredictableEventSequence ?? 0;
        stanceEventClient = predicted?.ClientNum;
        haveStanceEventSequence = predicted is not null;
        if (predicted is null)
            weapons.Clear();
        else
            weapons.Reset(predicted);
    }

    /// <summary>
    /// CL_SetViewAngles: puts the client's view at an angle (spawn, teleport). The playerState follows on the next command
    /// through delta_angles, so a caller that wants the player state at this view too sets both.
    /// </summary>
    public void SetViewAngles(float pitch, float yaw)
    {
        ViewPitch = pitch;
        ViewYaw = yaw;
        ViewRoll = 0;
    }

    /// <summary>
    /// Builds the command for <paramref name="serverTime"/> from this frame's input and the player's sprint state
    /// (CL_CreateCmd: CL_CmdButtons' words, CL_KeyMove, CL_FinishMove). <paramref name="weaponDefs"/> are the weapon
    /// definitions the selection requests resolve against (the prediction host's).
    /// </summary>
    public T6UserCmd Build(in T6InputSample input, int serverTime, bool sprinting, T6PlayerState? predicted = null,
        IT6WeaponDefs? weaponDefs = null)
    {
        float prevPitch = ViewPitch;
        float prevYaw = ViewYaw;
        directStanceHeld = input.DirectStanceHeld;
        // Apply prediction's events before this frame's explicit stance input.
        // A force-stand raised by PM_CheckDuck must clear the preferred prone
        // request before the next command, or that request immediately ends sprint.
        if (ExternalStanceEvents)
        {
            foreach (T6Stance forced in forcedStances) stance.Force(forced, directStanceHeld);
            forcedStances.Clear();
        }
        else if (predicted is not null)
            ApplyStanceEvents(predicted);
        ViewPitch += input.LookPitchDown;
        ViewYaw = MathF.IEEERemainder(ViewYaw + input.LookYawLeft, 360f);

        weapons.Apply(input.Weapon, predicted, weaponDefs);

        stance.Update(serverTime, input.StanceHeld, input.StancePressed, input.StanceReleased, input.TogglePronePressed,
            sprinting, directStanceHeld);

        var cmd = new T6UserCmd
        {
            ServerTime = serverTime,
            Forwardmove = Axis(input.MoveForward),
            Rightmove = Axis(input.MoveRight),
            // CL_CmdButtons runs first in CL_CreateCmd; the stance request below only touches its own bits.
            // CL_KeyMove's ADS arm replaces the request bit; CL_CmdButtons never sets it.
            ButtonBits0 = (input.ClientButtonBits0 & ~T6WeaponButtons.AdsRequest) |
                T6WeaponSelectState.AdsRequestBit(input.Weapon.AdsKeyActive, input.Weapon.ToggleAds) |
                (input.Sprint ? T6ButtonBits.Sprint : 0u),
            ButtonBits1 = input.Weapon.Word1,
        };

        if (input.JumpPressed)
            jumpKeyActive = stance.GoStand();
        if (jumpKeyActive)
            cmd.ButtonBits0 |= T6ButtonBits.Jump;
        if (!input.JumpHeld)
            jumpKeyActive = false;

        // CL_AddCurrentStanceToCmd (server 0x004caad0): the preferred stance as the two stance request buttons.
        switch (stance.Preferred)
        {
            case T6Stance.Crouch:
                cmd.ButtonBits0 = (cmd.ButtonBits0 & ~T6ButtonBits.Prone | T6ButtonBits.Crouch) & ~T6ButtonBits.StanceHeld;
                break;
            case T6Stance.DiveToProne:
                // State 3 sets the dive button (button_bits.array[1] 0x80000) and then requests prone like state 2.
                cmd.ButtonBits1 |= T6ButtonBits.Dive;
                goto case T6Stance.Prone;
            case T6Stance.Prone:
                cmd.ButtonBits0 = (cmd.ButtonBits0 & ~T6ButtonBits.Crouch | T6ButtonBits.Prone) & ~T6ButtonBits.StanceHeld;
                break;
            default:
                cmd.ButtonBits0 &= ~(T6ButtonBits.Crouch | T6ButtonBits.Prone | T6ButtonBits.StanceHeld);
                break;
        }
        // CL_MouseMove (t6zm 004fbd20, called at 007e7703 after CL_CmdButtons / CL_KeyMove): its aim-assist arm runs
        // on the command's button words and moves cl->viewangles.
        if (AimAssistStage is { } aim)
        {
            float pitch = ViewPitch, yaw = ViewYaw;
            aim(cmd, input.Weapon.LastInput, ref pitch, ref yaw);
            ViewPitch = pitch; ViewYaw = yaw;
        }
        // CL_CreateCmd007e7dda: spectator processing follows keyboard/mouse
        // movement and precedes CL_FinishMove's angle packing. It can reset or
        // clamp the actual client angle owner, not merely predicted ps angles.
        uint buttons0 = cmd.ButtonBits0;
        SpectatorCommandStage?.Invoke(ref buttons0);
        cmd.ButtonBits0 = buttons0;
        if (LocationSelectionStage is { } locSel && locSel(input, cmd))
        {
            ViewPitch = prevPitch;
            ViewYaw = prevYaw;
            cmd.Forwardmove = 0;
            cmd.Rightmove = 0;
        }
        // CL_FinishMove 004d7b80 (recomp cl_input_mp.cpp:8..32): angles[i] = (int)((cl->cgameKickAngles[i] + cl->viewangles[i]) * 0x43360b61) & 0xffff, with cgameKickAngles = cg.kickAngles + cg.offsetAngles
        // (CG_UpdateCgameKick, cg_draw_mp.cpp:150..167). The retail server applies the kick to the view, so a retail-wire command carries it; the Ferrite wire keeps the bare view angle.
        float kickPitch = 0, kickYaw = 0, kickRoll = 0;
        if (T6RetailWire.Enabled && damageKickSource is { } kickSource)
        {
            kickPitch = kickSource.CameraKickAngles.X;
            kickYaw = kickSource.CameraKickAngles.Y;
            kickRoll = kickSource.CameraKickAngles.Z;
        }
        cmd.AnglesPitch = T6Angles.AngleToUserCmd(kickPitch + ViewPitch);
        cmd.AnglesYaw = T6Angles.AngleToUserCmd(kickYaw + ViewYaw);
        cmd.AnglesRoll = T6Angles.AngleToUserCmd(kickRoll + ViewRoll);
        // CL_FinishMove (00614710): the weapon fields, after the stance request so the dive button is untouched.
        if(damageKickSource is { } cg)
            T6ClientWeaponMotion.PackDamageKick(cg,cmd,useClientDamageKick!());
        weapons.Finish(cmd, input.Weapon.LastInput, predicted, weaponDefs);
        return cmd;
    }

    /// <summary>
    /// Set by a client whose entity event dispatcher (T6ClientEntityEvents: CG_CheckPlayerstateEvents -> CG_EntityEvent)
    /// delivers the force-stance events through <see cref="ForceStanceEvent"/>; the builder then does not read the
    /// predicted event ring itself. A stand-alone builder (no dispatcher) keeps its own reader.
    /// </summary>
    internal bool ExternalStanceEvents { get; set; }
    readonly List<T6Stance> forcedStances = [];

    /// <summary>
    /// CG_EntityEvent's EV_STANCE_FORCE_* cases: CL_SetStance (0x0060f9b0). The request is applied where the builder
    /// read the ring before: ahead of the next command's own stance input, under that command's held-key refusal.
    /// </summary>
    internal void ForceStanceEvent(T6Stance request) => forcedStances.Add(request);

    void ApplyStanceEvents(T6PlayerState predicted)
    {
        int end = predicted.PredictableEventSequence;
        if (stanceEventClient != predicted.ClientNum)
        {
            stanceEventClient = predicted.ClientNum;
            haveStanceEventSequence = false;
        }
        // BG_AddPredictableEventToPlayerstate wraps this sequence at 256.
        int count = haveStanceEventSequence ? (end - stanceEventSequence) & 0xff : end;
        // Snapshot reconciliation may replay an older sequence. Do not consume
        // it twice: it could overwrite a newer explicit player stance selection.
        if (haveStanceEventSequence && (count == 0 || count >= 128))
            return;
        int start = end - Math.Min(count, predicted.PredictableEvents.Length);
        for (int sequence = start; sequence < end; ++sequence)
        {
            switch (predicted.PredictableEvents[sequence & 3])
            {
                case 8: stance.Force(T6Stance.Stand, directStanceHeld); break;
                case 9: stance.Force(T6Stance.Crouch, directStanceHeld); break;
                case 10: stance.Force(T6Stance.Prone, directStanceHeld); break;
            }
        }
        stanceEventSequence = end;
        haveStanceEventSequence = true;
    }

    // (int)(axis * 127.0) with the signed-byte clamp (cvttss2si, then -128 / 127).
    static sbyte Axis(float axis)
    {
        int value = T6PmoveMath.Cvttss2si(Math.Clamp(axis, -1f, 1f) * MoveScale);
        return (sbyte)Math.Clamp(value, -128, 127);
    }
}
