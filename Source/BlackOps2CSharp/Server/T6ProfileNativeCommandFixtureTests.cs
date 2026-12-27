namespace T6.Game;

internal static class T6ProfileNativeCommandFixtureTests
{
    [HudSuite("profile-native-command-fixture")]
    static void ScheduleContracts(T6HudRig rig)
    {
        var parsed = T6ProfileNativeCommandFixture.Parse("0 r_shadow_csm_enabled 0\n1.25 map mp_hijacked\n2 r_shadow_csm_enabled 1\n");
        rig.Check(parsed.Length == 3 && !parsed[0].Travel && parsed[1].Travel && parsed[1].Seconds == 1.25,
            "native schedule parses ordered commands and marks the travel barrier");
        foreach (string bad in new[] { "", "-1 quit", "NaN quit", "Infinity quit", "1 quit\n1 map mp_raid", "2 quit\n1 map mp_raid",
            "0 ", "0 quit\0", "0 quit; map mp_raid", "0 quit\n\n1 quit" })
        {
            bool rejected = false;
            try { T6ProfileNativeCommandFixture.Parse(bad); }
            catch (InvalidOperationException) { rejected = true; }
            rig.Check(rejected, $"native script rejects invalid input {bad.Replace('\0', '?')}");
        }
        var schedule = new T6ProfileNativeCommandFixture.Coordinator(parsed);
        var commands = new List<string>();
        var logs = new List<string>();
        void Update(double time, ulong generation, bool ready, int snapshot) => schedule.Update(new(time, generation, ready, snapshot), commands.Add, logs.Add);
        Update(0, 1, false, 0); Update(10, 1, false, 0);
        rig.Check(schedule.Consumed == 0, "no command or elapsed schedule begins in menus or an unarmed intro");
        Update(11, 1, true, 1); Update(11.3, 1, true, 1);
        rig.Check(schedule.Consumed == 0, "unchanged snapshots cannot qualify stable gameplay readiness");
        Update(11.4, 1, true, 2);
        rig.Check(commands.SequenceEqual(new[] { parsed[0].Command }), "first command queues only after stable armed gameplay");
        Update(12.7, 1, true, 3);
        rig.Check(commands.Count == 2 && schedule.Consumed == 2, "travel queues once and consumes its slot");
        Update(14, 1, true, 4);
        rig.Check(commands.Count == 2, "later command waits for an actual generation change rather than elapsed time");
        Update(14.1, 2, false, 0); Update(15, 2, true, 10); Update(15.3, 2, true, 11);
        rig.Check(commands.Count == 2, "travel waiting preserves the later scripted gap rather than flushing overdue steps");
        Update(16.1, 2, true, 12);
        rig.Check(commands.SequenceEqual(parsed.Select(x => x.Command)), "replacement callback resumes pending steps after new-world stable play without replay");
        Update(20, 3, true, 12);
        rig.Check(commands.Count == 3, "consumed schedule never repeats on another actor or map replacement");
        rig.Check(logs.Any(x => x.Contains("queued index=1")) && logs.Any(x => x.Contains("travelReady")),
            "logs distinguish queued commands from qualified travel readiness");
        var nested = new T6ProfileNativeCommandFixture.Coordinator(T6ProfileNativeCommandFixture.Parse("0 first\n1 second"));
        int dispatches = 0;
        Action<string>? callback = null;
        callback = _ => { ++dispatches; nested.Update(new(100, 1, true, 3), callback!, _ => { }); };
        nested.Update(new(0, 1, true, 1), callback, _ => { }); nested.Update(new(.3, 1, true, 2), callback, _ => { });
        rig.Check(dispatches == 1 && nested.Consumed == 1, "reentrant queue callback cannot consume or dispatch additional commands");
        var failure = new T6ProfileNativeCommandFixture.Coordinator(T6ProfileNativeCommandFixture.Parse("0 rejected"));
        failure.Update(new(0, 1, true, 1), _ => { }, _ => { });
        bool raised = false;
        try { failure.Update(new(.3, 1, true, 2), _ => throw new ArgumentException("negative control"), logs.Add); }
        catch (ArgumentException) { raised = true; }
        rig.Check(raised && failure.Consumed == 1 && logs.Any(x => x.Contains("FAILED")), "rejected native queue propagates and cannot replay");
        raised = false;
        try { failure.Update(new(1, 2, true, 3), commands.Add, logs.Add); }
        catch (InvalidOperationException) { raised = true; }
        rig.Check(raised, "failed command schedule cannot silently continue as success");
        var timeout = new T6ProfileNativeCommandFixture.Coordinator(T6ProfileNativeCommandFixture.Parse("0 map mp_raid\n1 later"));
        timeout.Update(new(0, 1, true, 1), commands.Add, logs.Add); timeout.Update(new(.3, 1, true, 2), commands.Add, logs.Add);
        raised = false;
        try { timeout.Update(new(60.3, 1, true, 3), commands.Add, logs.Add); }
        catch (TimeoutException) { raised = true; }
        rig.Check(raised && timeout.Consumed == 1, "unchanged-generation travel times out without skipping or replaying");
    }
}
