using T6.Game;

static class ProneSprintInputTests
{
    public static void Run()
    {
        int checks = 0;
        void Check(string label, bool condition)
        {
            ++checks;
            if (!condition) throw new Exception(label);
        }
        T6InputSample Input(bool sprint = false, bool prone = false, bool held = false,
            bool pressed = false, bool released = false, float forward = 1) =>
            new(forward, 0, 0, 0, sprint, false, false, held, pressed, released, prone);
        var builder = new T6UserCmdBuilder();
        var pm = new T6Pmove();
        var hooks = new LaneHTests.SliceHooks();
        var env = new LaneHTests.HEnv();
        pm.Ps.SprintState.SprintDuration = 4000;
        pm.Ps.ViewHeightTarget = 11;
        pm.Ps.ViewHeightCurrent = 11;
        pm.Ps.GroundEntityNum = 0x3fe;
        pm.Ps.PmFlags = T6PmFlags.Prone;
        pm.Cmd = builder.Build(Input(prone: true), 1000, false, pm.Ps);
        Check("prone is requested", (pm.Cmd.ButtonBits0 & T6ButtonBits.Prone) != 0);
        pm.Cmd = builder.Build(Input(sprint: true), 1050, false, pm.Ps);
        T6Sprint.Update(pm, hooks);
        Check("sprint starts from prone", (pm.Ps.PmFlags & T6PmFlags.Sprint) != 0);
        T6CheckDuck.Run(pm, new T6Pml { Msec = 50, Frametime = 0.05f }, hooks, env);
        Check("sprint stands and raises force-stand", pm.Ps.ViewHeightTarget == 60 &&
            pm.Ps.PredictableEvents[(pm.Ps.PredictableEventSequence - 1) & 3] == 8);
        for (int time = 1100; time <= 1500; time += 50)
        {
            pm.Cmd = builder.Build(Input(sprint: true), time, true, pm.Ps);
            Check("next command must stop requesting prone", (pm.Cmd.ButtonBits0 & T6ButtonBits.Prone) == 0);
            T6Sprint.Update(pm, hooks);
            Check("stale prone request must not end sprint", (pm.Ps.PmFlags & T6PmFlags.Sprint) != 0);
            T6CheckDuck.Run(pm, new T6Pml { Msec = 50, Frametime = 0.05f }, hooks, env);
        }
        pm.Cmd = builder.Build(Input(forward: 0), 1550, true, pm.Ps);
        T6Sprint.Update(pm, hooks);
        T6CheckDuck.Run(pm, new T6Pml { Msec = 50, Frametime = 0.05f }, hooks, env);
        Check("stopping sprint keeps standing", (pm.Ps.PmFlags & (T6PmFlags.Prone | T6PmFlags.Ducked | T6PmFlags.Sprint)) == 0);
        var blocked = new T6UserCmdBuilder();
        var blockedState = new T6PlayerState { PmFlags = T6PmFlags.Prone | T6PmFlags.SprintBlock };
        blocked.Build(Input(prone: true), 0, false, blockedState);
        var blockedRequest = blocked.Build(Input(sprint: true), 1, false, blockedState);
        Check("a denied sprint cannot clear preferred prone", (blockedRequest.ButtonBits0 & T6ButtonBits.Prone) != 0);

        // Events are consumed before a new press, once only, and in ring order.
        var state = new T6PlayerState();
        var events = new T6UserCmdBuilder();
        events.Build(default, 0, false, state);
        T6PmoveEvents.AddPredictableEvent(state, 8, 0);
        var cmd = events.Build(Input(prone: true), 1, false, state);
        Check("new prone press overrides force-stand", events.PreferredStance == T6Stance.Prone);
        events.Build(default, 2, false, state);
        Check("same event is not replayed", events.PreferredStance == T6Stance.Prone);
        var older = state.Clone();
        older.PredictableEventSequence = 0;
        events.Build(default, 3, false, older);
        events.Build(default, 4, false, state);
        Check("older snapshot cannot rewind consumed events", events.PreferredStance == T6Stance.Prone);
        T6PmoveEvents.AddPredictableEvent(state, 9, 0);
        T6PmoveEvents.AddPredictableEvent(state, 10, 0);
        T6PmoveEvents.AddPredictableEvent(state, 8, 0);
        events.Build(default, 5, false, state);
        Check("last force stance in ring wins", events.PreferredStance == T6Stance.Stand);
        T6PmoveEvents.AddPredictableEvent(state, 9, 0);
        cmd = events.Build(default, 6, false, state);
        Check("force crouch reaches command", (cmd.ButtonBits0 & T6ButtonBits.Crouch) != 0);
        T6PmoveEvents.AddPredictableEvent(state, 10, 0);
        cmd = events.Build(default, 7, false, state);
        Check("force prone reaches command", (cmd.ButtonBits0 & T6ButtonBits.Prone) != 0);

        var wrap = new T6PlayerState { PredictableEventSequence = 254 };
        var wrapBuilder = new T6UserCmdBuilder();
        wrapBuilder.Build(default, 0, false, wrap);
        T6PmoveEvents.AddPredictableEvent(wrap, 10, 0);
        wrapBuilder.Build(default, 1, false, wrap);
        T6PmoveEvents.AddPredictableEvent(wrap, 8, 0);
        wrapBuilder.Build(default, 2, false, wrap);
        Check("255 to zero wrap consumes force-stand", wrapBuilder.PreferredStance == T6Stance.Stand);
        T6PmoveEvents.AddPredictableEvent(wrap, 9, 0);
        wrapBuilder.Build(default, 3, false, wrap);
        Check("events continue after wrap", wrapBuilder.PreferredStance == T6Stance.Crouch);
        for (int i = 0; i < 8; ++i) T6PmoveEvents.AddPredictableEvent(wrap, i == 7 ? 8 : 10, 0);
        wrapBuilder.Build(default, 4, false, wrap);
        Check("overrun reads only retained ring entries", wrapBuilder.PreferredStance == T6Stance.Stand);
        wrap.ClientNum = 1;
        wrap.PredictableEventSequence = 1;
        wrap.PredictableEvents[0] = 9;
        wrapBuilder.Build(default, 5, false, wrap);
        Check("new local player has its own event cursor", wrapBuilder.PreferredStance == T6Stance.Crouch);
        wrapBuilder.ResetInput();
        wrap.PredictableEventSequence = 0;
        wrapBuilder.Build(default, 6, false, wrap);
        Check("new session resets preferred stance", wrapBuilder.PreferredStance == T6Stance.Stand);
        T6PmoveEvents.AddPredictableEvent(wrap, 10, 0);
        wrapBuilder.Build(default, 7, false, wrap);
        Check("same client in new session consumes fresh events", wrapBuilder.PreferredStance == T6Stance.Prone);
        wrapBuilder.ResetInput(wrap);
        wrapBuilder.Build(default, 8, false, wrap);
        Check("spawn ignores old history on reused player state", wrapBuilder.PreferredStance == T6Stance.Stand);

        var hold = new T6UserCmdBuilder();
        var holdState = new T6PlayerState();
        hold.Build(Input(held: true, pressed: true), 0, false, holdState);
        T6PmoveEvents.AddPredictableEvent(holdState, 8, 0);
        hold.Build(Input(held: true), 200, true, holdState);
        Check("existing stance hold still selects dive while sprinting", hold.PreferredStance == T6Stance.DiveToProne);
        hold.Build(Input(released: true), 201, true, holdState);
        Check("stance release still selects crouch", hold.PreferredStance == T6Stance.Crouch);
        var diveState = new T6PlayerState();
        var dive = new T6UserCmdBuilder();
        T6PmoveEvents.AddPredictableEvent(diveState, 8, 0);
        cmd = dive.Build(Input(sprint: true, prone: true), 0, true, diveState);
        Check("explicit prone during sprint still dives", (cmd.ButtonBits1 & T6ButtonBits.Dive) != 0);
        // CL_SetStance and CL_ToggleStance refuse while a direct stance binding remains held.
        var directState = new T6PlayerState();
        var direct = new T6UserCmdBuilder();
        direct.Build(Input(prone: true), 0, false, directState);
        T6PmoveEvents.AddPredictableEvent(directState, 8, 0);
        direct.Build(Input(prone: true) with { DirectStanceHeld = true }, 1, true, directState);
        Check("direct stance hold refuses force-stand and a new toggle", direct.PreferredStance == T6Stance.Prone);
        direct.Build(default, 2, false, directState);
        Check("release does not replay a previously refused force event", direct.PreferredStance == T6Stance.Prone);
        T6PmoveEvents.AddPredictableEvent(directState, 8, 0);
        direct.Build(default, 3, false, directState);
        Check("fresh force event applies after direct binding release", direct.PreferredStance == T6Stance.Stand);
        direct.Build(Input(prone: true), 4, true, directState);
        Check("fresh sprinting prone toggle selects dive after release", direct.PreferredStance == T6Stance.DiveToProne);
        Console.WriteLine($"Prone/sprint input: PASS ({checks} checks; production command builder, sprint and duck).");
    }
}
