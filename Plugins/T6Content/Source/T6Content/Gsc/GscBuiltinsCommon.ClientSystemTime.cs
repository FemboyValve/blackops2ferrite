using static T6.Content.Gsc.GscVm;

namespace T6.Content.Gsc;

internal static partial class GscBuiltinsCommon
{
    // t6mp0040bc00: the calendar clock, not getrealtime or level.time.
    // Exactly one argument selects local (nonzero) versus UTC (zero).
    // All other argument counts use local time without reading arguments.
    static void RegisterClientSystemTime() => GscNatives.Register(0x0040bc00, CScr_GetSystemTime);

    static void CScr_GetSystemTime(GscInstance instance)
    {
        bool local = Scr_GetNumParam(instance) != 1 || Scr_GetInt(instance, 0) != 0;
        var value = ClientCalendarClock.Sample(TimeProvider.System, local, TimeZoneInfo.Local);
        Scr_AddVector(instance, new float[] { value.Hour, value.Minute, value.Second });
    }
}

// Com_RealTime00455ff0 takes _time64's low signed32 bits, then
// Com_GetQTime00677280 sign-extends that value into _localtime64/_gmtime64.
// Keep the real system wall clock independent of simulation pauses/restarts.
internal static class ClientCalendarClock
{
    internal static DateTimeOffset Sample(TimeProvider clock, bool local, TimeZoneInfo zone)
    {
        int epoch = unchecked((int)clock.GetUtcNow().ToUnixTimeSeconds());
        // Retail leaves its qtime uninitialized when CRT rejects negative time.
        // Do not manufacture an apparently valid vector for that undefined path.
        if (epoch < 0)
            throw new GscTrapException(0x0040bc00, "getsystemtime: signed 32-bit calendar epoch is outside the retail CRT range");
        var utc = DateTimeOffset.FromUnixTimeSeconds(epoch);
        return local ? TimeZoneInfo.ConvertTime(utc, zone) : utc;
    }
}
