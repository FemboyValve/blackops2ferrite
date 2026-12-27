namespace T6.Game;

internal static class GTriggerTeamTests
{
    [HudSuite("trigger-look")]
    static void RequireLook(T6HudRig rig)
    {
        var g = rig.Game;
        const int number = 72;
        uint ent = T6GameMemory.Ent(number);
        byte[] saved = g.mem.Bytes(ent, T6GameMemory.GENTITY_SIZE).ToArray();
        try
        {
            foreach (var (classname, handler, allowed) in new (string, byte, bool)[] {
                ("trigger_use", 0, true), ("trigger_radius_use", 0, true),
                ("trigger_box", 0, true), ("script_model", 22, true),
                ("trigger_use_touch", 0, false), ("trigger_radius", 0, false), ("script_model", 0, false) })
            {
                g.mem.Clear(ent, T6GameMemory.GENTITY_SIZE);
                g.mem.I32(ent + GE.s_number) = number;
                g.mem.U16(ent + GE.classname) = g.scr_const[classname];
                g.mem.U8(ent + GE.handler) = handler;
                g.mem.U8(ent + 0x23e) = 0x5a;
                byte[] expected = g.mem.Bytes(ent, T6GameMemory.GENTITY_SIZE).ToArray();
                var result = rig.CallMethod(0x0084bd20, new T6HudRig.EntityArg(number), "unused");
                if (allowed) expected[0x23d] = 1;
                rig.Check(result.Failed != allowed && result.Pushed == 0 &&
                    (allowed || result.Error == "The UseTriggerRequireLookAt command only works on trigger_use entities.\n") &&
                    g.mem.Bytes(ent, T6GameMemory.GENTITY_SIZE).SequenceEqual(expected),
                    $"retail look flag class {classname}/handler{handler} preserves full entity record and exact errors");
            }
        }
        finally { saved.CopyTo(g.mem.Bytes(ent, T6GameMemory.GENTITY_SIZE)); }
    }

    [HudSuite("trigger-team")]
    static void IgnoreTeam(T6HudRig rig)
    {
        var g = rig.Game;
        const int number = 72;
        uint ent = T6GameMemory.Ent(number);
        byte[] saved = g.mem.Bytes(ent, T6GameMemory.GENTITY_SIZE).ToArray();
        try
        {
            foreach (string classname in new[] { "trigger_radius", "trigger_box", "trigger_radius_use" })
            {
                g.mem.Clear(ent, T6GameMemory.GENTITY_SIZE);
                g.mem.I32(ent + GE.s_number) = number;
                g.mem.U16(ent + GE.classname) = g.scr_const[classname];
                g.mem.U8(ent + 0x23d) = 0x5a;
                g.mem.U8(ent + 0x23f) = 0xa5;
                g.mem.U8(ent + (uint)GL.gentity_t.team) = 2;
                byte[] before = g.mem.Bytes(ent, T6GameMemory.GENTITY_SIZE).ToArray();
                var result = rig.CallMethod(0x0084bd80, new T6HudRig.EntityArg(number));
                before[0x23e] = 1;
                rig.Check(!result.Failed && result.Pushed == 0 &&
                    g.mem.Bytes(ent, T6GameMemory.GENTITY_SIZE).SequenceEqual(before),
                    $"triggerignoreteam {classname} writes only authenticated +23e byte and returns nothing");
                result = rig.CallMethod(0x0084bd80, new T6HudRig.EntityArg(number), "bad-team", 123);
                rig.Check(!result.Failed && g.mem.Bytes(ent, T6GameMemory.GENTITY_SIZE).SequenceEqual(before),
                    $"triggerignoreteam {classname} is idempotent and never reads a team argument");
            }
            foreach (string classname in new[] { "trigger_use", "trigger_use_touch", "script_model" })
            {
                g.mem.U16(ent + GE.classname) = g.scr_const[classname];
                g.mem.U8(ent + 0x23e) = 0;
                byte[] before = g.mem.Bytes(ent, T6GameMemory.GENTITY_SIZE).ToArray();
                var result = rig.CallMethod(0x0084bd80, new T6HudRig.EntityArg(number));
                rig.Check(result.Failed && result.Error ==
                    "triggerignoreteam: trigger entity must be of type trigger_radius, trigger_box or trigger_radius_use" &&
                    g.mem.Bytes(ent, T6GameMemory.GENTITY_SIZE).SequenceEqual(before),
                    $"triggerignoreteam rejects {classname} with exact class error before writing");
            }
            var badReference = rig.CallMethod(0x0084bd80, new T6HudRig.EntityArg(number, 1));
            rig.Check(badReference.Failed, "triggerignoreteam validates entity reference class");
        }
        finally { saved.CopyTo(g.mem.Bytes(ent, T6GameMemory.GENTITY_SIZE)); }
    }
}
