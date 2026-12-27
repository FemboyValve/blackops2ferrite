using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// The trace builtins (g_scr_main_mp): sighttracepassed and bullettracepassed over SV_SightTracePoint (GCmSight.cs), each
// transcribed from its t6mp handler. A pass-entity parameter is an entity object (anything else is no entity: 0x3ff).
// ============================================================================

internal sealed partial class T6ServerGame
{
    const uint BulletTraceMaskDefault = 0x280e033, BulletTraceMaskNoPlayers = 0x806033;        // 0084e476 / 0084e49e
    const uint SightTraceMaskDefault = 0x2809803, SightTraceMaskNoPlayers = 0x801803;          // 00633493 / 006334bb

    void RegisterTraceBuiltins()
    {
        Fn(0x00633480, g => g.GScr_SightTracePassed());
        Fn(0x0084e460, g => g.GScr_BulletTracePassed());
    }

    /// <summary>Parameter `index` as an entity number when it is an entity object (Scr_GetType 1 / pointer type 0x14 ->
    /// Scr_GetEntity 00443170), else 0x3ff.</summary>
    int ParamEntityNumberOrNone(uint index)
    {
        if (GscVm.Scr_GetType(inst, index) == VarPointer && GscVm.Scr_GetPointerType(inst, index) == VarEntity)
            return GscVm.Scr_GetEntityRef(inst, index).entnum;
        return EntityNone;
    }

    // ===== t6mp 00633480: sighttracepassed(start, end, includePlayers, ignoreEntity) =====
    // SV_SightTracePoint of the segment with the contents mask 0x2809803 (0x801803 when parameter 2 is 0) and the ignore
    // entity as the pass entity; true when nothing blocks.
    void GScr_SightTracePassed()
    {
        Span<float> start = stackalloc float[3], end = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, start);                                                    // 00633498 006be970
        GscVm.Scr_GetVector(inst, 1, end);
        uint mask = GscVm.Scr_GetInt(inst, 2) == 0 ? SightTraceMaskNoPlayers : SightTraceMaskDefault;   // 006334b7
        int pass = ParamEntityNumberOrNone(3);                                                  // 006334c4..006334e9
        int hit = -1;                                                                           // the cached brush (retail: an uninitialised local)
        bool passed = SV_SightTracePoint(ref hit, start, end, new SightContext(mask, pass, EntityNone, StaticModels: false, Locational: false));   // 00633510 00441c10
        GscVm.Scr_AddInt(inst, passed ? 1 : 0);                                                 // 0063351b: hit == 0
    }

    // ===== t6mp 0084e460: bullettracepassed(start, end, includePlayers, ignoreEntity1 [, ignoreEntity2 [, checkSmoke]]) =====
    // The same trace (context with the static-model and locational flags on, 00558e60) with the mask 0x280e033 (0x806033 without players) and up to two pass entities; with the sixth
    // parameter set, a segment 80 units or longer that a smoke volume blocks (466730 < 1.0) does not pass.
    void GScr_BulletTracePassed()
    {
        Span<float> start = stackalloc float[3], end = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, start);                                                    // 0084e47b 006be970
        GscVm.Scr_GetVector(inst, 1, end);
        uint mask = GscVm.Scr_GetInt(inst, 2) == 0 ? BulletTraceMaskNoPlayers : BulletTraceMaskDefault;   // 0084e49a
        int pass0 = ParamEntityNumberOrNone(3);                                                 // 0084e4a7..0084e4cc
        int pass1 = EntityNone;
        uint count = GscVm.Scr_GetNumParam(inst);
        if (count > 4)
            pass1 = ParamEntityNumberOrNone(4);                                                 // 0084e4e4..0084e509
        if (count > 5 && GscVm.Scr_GetInt(inst, 5) != 0 && SmokeVisibility(start, end) < 1.0f)   // 0084e51d..0084e545
        {
            GscVm.Scr_AddInt(inst, 0);
            return;
        }
        int hit = -1;
        bool passed = SV_SightTracePoint(ref hit, start, end, new SightContext(mask, pass0, pass1, StaticModels: true, Locational: true));   // 0084e56a 00558e60 sets both flags; 0084e58b 00441c10
        GscVm.Scr_AddInt(inst, passed ? 1 : 0);                                                 // 0084e593
    }

    // ===== t6mp 00466730 / server 0068aa70: SV_FX_GetVisibility (1.0 clear, 0.0 blocked) =====
    // In Zombies (sSessionModeState & 0x10) or for segments shorter than 80 units (DCONSTsv_fx_blockMinDist), returns 1.0;
    // otherwise tests each active smoke volume in level.fxVisibilityEnts[32] with SegmentIntersectsSphere (0068a8c0).
    float SmokeVisibility(ReadOnlySpan<float> a, ReadOnlySpan<float> b) =>
        SV_FX_GetVisibility(new Vector3(a[0], a[1], a[2]), new Vector3(b[0], b[1], b[2]));
}
