namespace T6.Game;

// PM_UpdateVisionAnims (server 008477e0): the shell shock / flared animation events and the return to idle.
internal static class T6VisionAnimsTests
{
    sealed class Script : IT6PlayerAnimScript
    {
        internal readonly List<string> Calls = [];
        internal int? ShellshockAnimation;
        public int AnimScriptAnimation(T6Pmove pm, int moveType, int force) { Calls.Add($"anim {moveType} {force}"); return 1; }
        public int AnimScriptEvent(T6Pmove pm, int scriptEvent, int isContinue, int force, ref uint holdrand)
        { Calls.Add($"event {scriptEvent} {isContinue} {force}"); return -1; }
        public int PlayAnim(T6PlayerState ps, int animNum, int bodyPart, int forceDuration, int setTimer, int isContinue, int force) => -1;
        public int? EventCommandAnimation(T6Pmove pm, int scriptEvent, ref uint holdrand)
        {
            Calls.Add($"command {scriptEvent}");
            if (ShellshockAnimation is null) return null;
            holdrand = unchecked(holdrand * 0x343fd + 0x269ec3);
            return ShellshockAnimation;
        }
    }

    [HudSuite("pm-vision-anims")]
    static void VisionAnims(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var script = new Script();
        bool affect = true;
        string Run(Action<T6PlayerState> setup, out uint holdrand)
        {
            script.Calls.Clear();
            var pm = new T6Pmove();
            var pml = new T6Pml { Holdrand = 12345 };
            setup(pm.Ps);
            T6VisionAnims.Update(pm, pml, _ => affect, script);
            holdrand = pml.Holdrand;
            return string.Join("; ", script.Calls);
        }
        rig.Check(T6.Content.T6AnimTables.EventTypes[T6VisionAnims.EventShellshock] == "SHELLSHOCK" &&
            T6.Content.T6AnimTables.EventTypes[T6VisionAnims.EventFlared] == "FLARED" &&
            T6.Content.T6AnimTables.MoveTypes[T6VisionAnims.MoveTypeIdle] == "IDLE",
            "the event and move type numbers are the animation script tables'");

        rig.CheckEqual(Run(ps => { ps.PmFlags = 0x10000; ps.ShellshockIndex = 3; }, out _), "event 21 1 0",
            "shell shock whose .shock file affects the animation: the shell shock event, continued, not forced");
        affect = false;
        rig.CheckEqual(Run(ps => { ps.PmFlags = 0x10000; ps.VisionSetLerpRatio = 0.5f; }, out _), "event 34 1 0",
            "a shell shock that does not affect the animation falls through to the flare");
        affect = true;
        rig.CheckEqual(Run(ps => ps.VisionSetLerpRatio = 0.01f, out _), "event 34 1 0", "a flared player: the flared event");
        rig.CheckEqual(Run(ps => { ps.PmType = 10; ps.PmFlags = 0x10000; ps.VisionSetLerpRatio = 1; }, out _), "",
            "pm_type 10 and up: nothing");

        script.ShellshockAnimation = null;
        rig.CheckEqual(Run(_ => { }, out uint untouched), "command 21", "neither: the shell shock script is asked for its command");
        rig.Check(untouched == 12345, "no valid item: holdrand is not advanced");
        script.ShellshockAnimation = 77;
        rig.CheckEqual(Run(ps => ps.TorsoAnim = 76, out uint advanced), "command 21",
            "another torso animation is playing: nothing changes");
        rig.Check(advanced == unchecked(12345u * 0x343fd + 0x269ec3), "a valid item advances holdrand by the retail LCG");
        rig.CheckEqual(Run(ps => ps.TorsoAnim = 77 | 0x400, out _), "command 21; anim 1 1",
            "the torso still plays the shell shock animation (toggle bit ignored): idle is forced");

        // The pmove host routes its hook here.
        var host = new T6PmoveHost(new ServerPmoveWorld(rig.Game), new T6MovementDvars()) { AnimScripts = script };
        host.BindShellShockParameters(rig.Game.ShellShockParameters);
        script.Calls.Clear();
        var hostPm = new T6Pmove();
        hostPm.Ps.VisionSetLerpRatio = 1.0f;
        ((IT6PmoveHooks)host).UpdateVisionAnims(hostPm, new T6Pml());
        rig.CheckEqual(string.Join("; ", script.Calls), "event 34 1 0", "T6PmoveHost.UpdateVisionAnims is PM_UpdateVisionAnims");

        // The server's playerState image carries the ratio into the pmove state.
        rig.Check(GL.playerState_s.visionSetLerpRatio == 0x5dc, "visionSetLerpRatio is at playerState +0x5dc");
    }
}
