using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// The shellshock player methods: shellshock(name, seconds [, perkScaled]) (t6mp 00852680) and stopshellshock() (00852860). The effect
// itself (the screen shock, the sound loop) is the client's: ClientThink_real expires it (GClientThink.cs) and the cgame reads
// ps.shellshockIndex / shellshockTime / shellshockDuration.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>The longest shellshock the script may ask for, in milliseconds (shellshock 00852752: 0xea60).</summary>
    const int ShellShockMaxMilliseconds = 60000;

    /// <summary>The perk that shortens a shellshock (BG_HasPerk(ps, 0x38) at 008527e0..008527fc, specialty_...; its scale is the dvar
    /// perk_shellShockReduction).</summary>
    const int PerkShellShockReduction = 0x38;

    /// <summary>The x87 constant (0xc085f8: 2^-30, 9.3132e-10) the script float-to-int conversions add before rounding to nearest (shellshock
    /// 00852729, beginlocation*selection 00828c1d).</summary>
    const double FloatToIntRoundingBias = 9.313225746154785e-10;

    void RegisterShellShockMethods()
    {
        Method(0x00852680, (g, e) => g.ScriptEnt_ShellShock(e));
        // 00852860 stopshellshock(): the strict player prologue; the shock index, start time and duration are cleared and the pm_flags
        // shellshock bit released.
        Method(0x00852860, (g, e) =>
        {
            uint client = g.mem.U32(g.StrictPlayerOfEntref(e) + GE.client);
            g.mem.I32(client + GL.playerState_s.shellshockIndex) = 0;
            g.mem.I32(client + GL.playerState_s.shellshockTime) = 0;
            g.mem.I32(client + GL.playerState_s.shellshockDuration) = 0;
            g.mem.U32(client + GL.playerState_s.pm_flags) &= ~PlayerPmFlags.Shellshock;
        });
    }

    // ===== t6mp 00852680: shellshock(name, seconds [, perkScaled]) =====
    // The strict player prologue; the name one of the precached shellshocks (configstrings 0x7fb..0x809, case-insensitive: "shellshock
    // '%s' was not precached\n"); the duration (seconds * 1000 + a tiny bias, rounded to the nearest integer) 0..60000 ms
    // ("duration %g should be >= 0 and <= 60" on parameter 1). The player's index, start time (level.time) and duration are stored.
    // With the third parameter absent or 1 the duration is scaled by perk_shellShockReduction for a player with the shell-shock perk (ps
    // bits, else the weapon in hand). A living player gets pm_flags 0x10000.
    void ScriptEnt_ShellShock(scr_entref_t entref)
    {
        uint ent = StrictPlayerOfEntref(entref);
        uint client = mem.U32(ent + GE.client);
        string name = ParamString(0);
        float reduction = DvarFloat("perk_shellShockReduction");
        int index = 1;
        for (; index < 0x10; ++index)
        {
            if (string.Equals(SV_GetConfigstring(0x7fa + index), name, StringComparison.OrdinalIgnoreCase))
                break;
        }
        if (index == 0x10)
        {
            GscVm.Scr_Error(inst, $"shellshock '{name}' was not precached\n", false);
            return;
        }
        float seconds1000 = (float)(GscVm.Scr_GetFloat(inst, 1) * PlayerScriptBits.MillisecondsPerSecond);
        int duration = (int)Math.Round(seconds1000 + FloatToIntRoundingBias, MidpointRounding.ToEven);
        if (duration < 0 || duration > ShellShockMaxMilliseconds)
            GscVm.Scr_ParamError(inst, 1, GscFormat.va("duration %g should be >= 0 and <= 60", (double)(duration * 0.001f)));
        bool perkScaled = GscVm.Scr_GetNumParam(inst) > 2 ? GscVm.Scr_GetInt(inst, 2) == 1 : true;
        mem.I32(client + GL.playerState_s.shellshockIndex) = index;
        mem.I32(client + GL.playerState_s.shellshockTime) = level_time;
        mem.I32(client + GL.playerState_s.shellshockDuration) = duration;
        if (perkScaled && PlayerHasPerk(client, PerkShellShockReduction))
            mem.I32(client + GL.playerState_s.shellshockDuration) = T6PmoveMath.Cvttss2si(duration * reduction);
        if (mem.I32(ent + GE.health) > 0)
            mem.U32(client + GL.playerState_s.pm_flags) |= PlayerPmFlags.Shellshock;
    }
}
