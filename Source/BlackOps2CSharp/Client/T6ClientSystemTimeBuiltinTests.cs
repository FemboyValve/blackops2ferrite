using T6.Content.Gsc;

namespace T6.Game;

internal static class T6ClientSystemTimeBuiltinTests
{
    sealed class FixedClock(DateTimeOffset value) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => value;
    }

    [HudSuite("client-system-time-builtin")]
    static void Calendar(T6HudRig rig)
    {
        var instant = new DateTimeOffset(2026, 10, 4, 23, 59, 58, TimeSpan.Zero).AddMilliseconds(999);
        var zone = TimeZoneInfo.CreateCustomTimeZone("test UTC+2", TimeSpan.FromHours(2), "test", "test");
        var clock = new FixedClock(instant);
        var utc = ClientCalendarClock.Sample(clock, false, zone);
        var local = ClientCalendarClock.Sample(clock, true, zone);
        rig.CheckEqual(utc.Hour, 23, "UTC calendar hour comes from wall clock");
        rig.CheckEqual(utc.Second, 58, "retail time64 truncates subsecond precision");
        rig.CheckEqual(local.Hour, 1, "local calendar clock crosses midnight using timezone");
        rig.CheckEqual(local.Day, 5, "local calendar conversion carries day");
        bool wrapped = false;
        try { ClientCalendarClock.Sample(new FixedClock(DateTimeOffset.FromUnixTimeSeconds(0x80000000L)), false, zone); }
        catch (GscTrapException) { wrapped = true; }
        rig.Check(wrapped, "signed32 epoch overflow remains explicit instead of invented valid time");

        var world = new T6ClientScriptWorld(rig.Game, rig.ClientEngine, () => {},
            () => new(0, 0, false, false), () => 0);
        var instance = rig.Game.clientInst;
        using var runtime = new T6ClientScriptRuntime(instance, rig.Game.ClientScriptEnvironment, world, _ => 0);
        GscVm.Scr_InitSystem(instance);
        instance.gScrVmPub.debugCode = true;
        int serverTop = rig.Inst.gScrVmPub.top;
        try
        {
            Call(() => {}, true);
            Call(() => GscVm.Scr_AddInt(instance, 0), false);
            Call(() => GscVm.Scr_AddInt(instance, -1), true);
            // With two parameters even invalid types are ignored by retail.
            Call(() => { GscVm.Scr_AddString(instance, "ignored\0"u8); GscVm.Scr_AddString(instance, "ignored\0"u8); }, true);
            rig.CheckEqual(rig.Inst.gScrVmPub.top, serverTop, "calendar builtin leaves server VM untouched");
        }
        finally { GscVm.Scr_ShutdownSystem(instance, true); }

        void Call(Action push, bool useLocal)
        {
            var vm = instance.gScrVmPub;
            int bottom = vm.top;
            var before = ClientCalendarClock.Sample(TimeProvider.System, useLocal, TimeZoneInfo.Local);
            try
            {
                push(); vm.outparamcount = vm.inparamcount; vm.inparamcount = 0;
                GscNatives.Function(0x0040bc00)(instance);
                var after = ClientCalendarClock.Sample(TimeProvider.System, useLocal, TimeZoneInfo.Local);
                rig.CheckEqual(vm.inparamcount, 1u, "calendar builtin produces one value");
                var result = instance.vmValues[vm.top];
                rig.CheckEqual(result.type, VarType.VAR_VECTOR, "calendar builtin returns vector, not integer elapsed time");
                int hour = (int)GscVariable.VectorComponent(instance, result.u, 0);
                int minute = (int)GscVariable.VectorComponent(instance, result.u, 1);
                int second = (int)GscVariable.VectorComponent(instance, result.u, 2);
                rig.Check((hour == before.Hour && minute == before.Minute && second == before.Second) ||
                    (hour == after.Hour && minute == after.Minute && second == after.Second), "VM calendar result is sampled from actual platform wall clock");
            }
            finally
            {
                if (vm.outparamcount != 0) GscVm.Scr_ClearOutParams(instance);
                while (vm.top > bottom)
                {
                    var retired = instance.vmValues[vm.top--];
                    GscVariable.RemoveRefToValue(instance, retired.type, retired.u);
                }
                vm.inparamcount = 0;
                rig.CheckEqual(vm.top, bottom, "calendar result and argument references retire");
            }
        }
    }
}
