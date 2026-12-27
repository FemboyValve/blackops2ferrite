using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// Glass radius damage script builtin (t6mp 0084f870 GScr_GlassRadiusDamage,
// server 005dc350). Called by maps/mp/killstreaks/_airsupport.gsc:doglassdamage.
// ============================================================================

internal sealed partial class T6ServerGame
{
    void RegisterGlassRadiusDamageBuiltins()
    {
        Fn(0x0084f870, g => g.GScr_GlassRadiusDamage());
    }

    // ===== t6mp 0084f870: glassradiusdamage(origin, radius, innerDamage, outerDamage [, mod]) (server 005dc350) =====
    // Applies radius damage to server glass via GlassSv_RadiusDamage with coneAngleCos = 1.0f and coneDirection = null.
    // The optional 5th parameter (index 4) specifies the means of death (parsed by G_MeansOfDeathFromScriptParam) and
    // defaults to MOD_EXPLOSIVE (15) when omitted or undefined.
    void GScr_GlassRadiusDamage()
    {
        Span<float> origin = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, origin);                                                   // 005dc35b
        float radius = (float)GscVm.Scr_GetFloat(inst, 1);                                      // 005dc364
        float innerDamage = (float)GscVm.Scr_GetFloat(inst, 2);                                 // 005dc373
        float outerDamage = (float)GscVm.Scr_GetFloat(inst, 3);                                 // 005dc382
        int mod = Mod.Explosive;                                                                // 005dc396: 0xf
        if (GscVm.Scr_GetNumParam(inst) > 4 && GscVm.Scr_GetType(inst, 4) != 0)
            mod = G_MeansOfDeathFromScriptParam(4);                                             // 005dc3ae
        GlassSv_RadiusDamage(origin, radius, 1.0f, null, innerDamage, outerDamage, mod);        // 005dc3f0 007fb960
    }
}
