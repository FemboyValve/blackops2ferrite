using System.Buffers.Binary;
using System.Numerics;
using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The target highlight owner draws of the legacy HUD menus (CG_OwnerDraw, t6mp 006c5350):
//
//   335, 410  CG_DrawTargetHighlights                    t6mp 007b5150  (server 00466ef0)   case 006c5997
//   391       CG_DrawTargetHighlightsFriendly            t6mp 007b5200  (server 00466fe0)   case 006c59ab
//   409       CG_DrawPlayerTargetHighlightsLineOfSight   t6mp 007b4870  (server 004663c0)   case 006c597e
//
//   t6mp 007b43a0  ShouldDrawPlayerTargetHighlights             (server 00465e20)
//   t6mp 007b4310  ShouldDrawPlayerTargetHighlightsFriendlies   (server 00465d50)
//   t6mp 007b4470  ShouldDrawPlayerLineOfSightTargetHighlights  (server 00465f40)
//
// The highlights are the target diamonds of a remote-controlled killstreak view: every predicate needs eFlags2
// 0x10000000 (the player controls a killstreak vehicle) or linkFlags 4. The predicates are ported whole; on foot each
// draw returns exactly as retail does. Behind a true predicate are the per-target bodies (players 007b4620 /
// 007b4870 / 007b4b50, vehicles 007b4de0, turrets 007b4f20, dogs 007b5030, each through
// CG_DrawTargetHighlightsForEntity 007b4510): they read the vehicle weapon of the seat (005b4280), the vehicle and
// turret centities and the dog actors, none of which the client has yet (vehicles, turrets and actors are not
// ported), so a true predicate is a trap naming the body.
// ============================================================================
internal sealed partial class LuiCodHudDraw
{
    // The start all three predicates share (007b43a0..007b43e2): not in a demo with its third person camera; not
    // under an EMP (otherFlags 0x40) unless tu11_cg_killstreak_target_diamond_when_emped; eFlags2 0x10000000 or
    // linkFlags 4.
    bool TargetHighlightView(LuiCodCgame cg)
    {
        if (DemoThirdPersonCamera())
            return false;
        LuiCodPlayerState ps = cg.predictedPlayerState;
        bool whenEmped = Dvars.Dvar_GetBool(Dv("tu11_cg_killstreak_target_diamond_when_emped"u8) ??
            throw new InvalidOperationException("tu11_cg_killstreak_target_diamond_when_emped is not registered"));
        if (!whenEmped && (ps.otherFlags >> 6 & 1) != 0)
            return false;
        return (ps.eFlags2 & 0x10000000) != 0 || (ps.linkFlags & 4) != 0;
    }

    // In a killcam of an entity the view-locked entity must be that entity.
    static bool KillcamOfAnotherEntity(LuiCodCgame cg, int viewlocked) =>
        cg.inKillCam != 0 && cg.killCamEntity != 0x3ff && viewlocked != cg.killCamEntity;

    static int VehicleType(LuiCodPlayerState ps, uint address) => BinaryPrimitives.ReadInt32LittleEndian(
        (ps.image ?? throw new HksTrapException(address, "the player state has no image")).AsSpan(0x47c));

    // ===== t6mp 007b43a0: ShouldDrawPlayerTargetHighlights(cg [eax], lcn [edi]) =====
    internal bool ShouldDrawPlayerTargetHighlights(LuiCodCgame cg)
    {
        if (!TargetHighlightView(cg))
            return false;
        LuiCodPlayerState ps = cg.predictedPlayerState;
        if (ps.viewlockedEntNum == 0x3ff)
            return true;
        if ((ps.eFlags & 0x300) != 0 || KillcamOfAnotherEntity(cg, ps.viewlockedEntNum))
            return false;
        if ((ps.eFlags & 0x4000) == 0)
            return true;
        if (VehicleType(ps, 0x007b4428) != 6)
            return false;
        LuiCodPlayerState next = cg.nextSnap!.ps;
        if (VehicleType(next, 0x007b443c) == 6)
        {
            // bg_vehicleDefs[CG_GetEntity(nextSnap.ps.viewlocked_entNum)...]->vehHelicopterQuadRotor (+0x4f8).
            throw new HksTrapException(0x006cf140,
                "ShouldDrawPlayerTargetHighlights: the view-locked entity's vehicle definition (vehHelicopterQuadRotor) needs the client vehicles, which are not ported");
        }
        return true;
    }

    // ===== t6mp 007b4310: ShouldDrawPlayerTargetHighlightsFriendlies(cg [esi], lcn) =====
    internal bool ShouldDrawPlayerTargetHighlightsFriendlies(LuiCodCgame cg)
    {
        if (!TargetHighlightView(cg))
            return false;
        LuiCodPlayerState ps = cg.predictedPlayerState;
        if (ps.viewlockedEntNum != 0x3ff && KillcamOfAnotherEntity(cg, ps.viewlockedEntNum))
            return false;
        return (ps.eFlags & 0x4000) == 0 || VehicleType(ps, 0x007b438b) != 0;
    }

    // ===== t6mp 007b4470: ShouldDrawPlayerLineOfSightTargetHighlights(cg [esi], lcn [edi]) =====
    internal bool ShouldDrawPlayerLineOfSightTargetHighlights(LuiCodCgame cg)
    {
        if (!TargetHighlightView(cg))
            return false;
        LuiCodPlayerState ps = cg.predictedPlayerState;
        if (ps.viewlockedEntNum != 0x3ff)
        {
            if (KillcamOfAnotherEntity(cg, ps.viewlockedEntNum))
                return false;
            // CG_GetEntity(viewlocked)->nextState.eType == 4 (a missile): the centity is read whether or not it is in
            // the snapshot; one that is not has no state here.
            short? type = (engine_.CgameEntityNextType ?? throw new HksTrapException(0x0069d870,
                "ShouldDrawPlayerLineOfSightTargetHighlights: the cgame entity states are not available"))(ps.viewlockedEntNum);
            if (type == 4)
                return false;
        }
        return (ps.eFlags & 0x4000) == 0 || VehicleType(ps, 0x007b4500) != 0;
    }

    static HksTrapException HighlightBody(uint address, string what) => new(address,
        $"{what}: the target highlight bodies need the client vehicles, turrets and actors (the remote-controlled killstreak views), which are not ported");

    Vector4 ColorBlindColor(LuiCodCgame cg, Vector4 color, ReadOnlySpan<byte> dvar)
    {
        if (cg.colorBlindAssist == 0)
            return color;
        Vector4 alternate = UnpackedColor(dvar);
        return new(alternate.X, alternate.Y, alternate.Z, color.W);
    }

    // ===== t6mp 007b5150: CG_DrawTargetHighlights(lcn [edi], material [esi], color [eax]) =====
    // With cg.colorBlindAssist the colour's rgb is g_TeamColor_EnemyTeamAlt (the dvar at t6mp 010ac1a4). Then the
    // players (007b4620), the vehicles (007b4de0), the turrets (007b4f20) and the dogs (007b5030); each returns without
    // a next snapshot and without its predicate (the same one for all four).
    internal void CG_DrawTargetHighlights(int localClientNum, uint material, Vector4 color)
    {
        LuiCodCgame cg = engine_.cgArray ?? throw new HksTrapException(0x007b5157, "CG_DrawTargetHighlights: cgArray is NULL");
        color = ColorBlindColor(cg, color, "g_TeamColor_EnemyTeamAlt"u8);
        if (cg.nextSnap is null)
            return;
        if (!ShouldDrawPlayerTargetHighlights(cg))
            return;
        throw HighlightBody(0x007b4692, "CG_DrawPlayerTargetHighlights");
    }

    // ===== t6mp 007b5200: CG_DrawTargetHighlightsFriendly(lcn, material, color [eax]) =====
    // The colour-blind colour is g_TeamColor_MyTeamAlt (the dvar at t6mp 01140a0c).
    internal void CG_DrawTargetHighlightsFriendly(int localClientNum, uint material, Vector4 color)
    {
        LuiCodCgame cg = engine_.cgArray ?? throw new HksTrapException(0x007b5207, "CG_DrawTargetHighlightsFriendly: cgArray is NULL");
        color = ColorBlindColor(cg, color, "g_TeamColor_MyTeamAlt"u8);
        // 007b4b50: CG_DrawPlayerTargetHighlightsFriendly.
        if (!ShouldDrawPlayerTargetHighlightsFriendlies(cg))
            return;
        throw HighlightBody(0x007b4b70, "CG_DrawPlayerTargetHighlightsFriendly");
    }

    // ===== t6mp 007b4870: CG_DrawPlayerTargetHighlightsLineOfSight(lcn, material, color [eax]) =====
    internal void CG_DrawPlayerTargetHighlightsLineOfSight(int localClientNum, uint material, Vector4 color)
    {
        LuiCodCgame cg = engine_.cgArray ?? throw new HksTrapException(0x007b489f, "CG_DrawPlayerTargetHighlightsLineOfSight: cgArray is NULL");
        color = ColorBlindColor(cg, color, "g_TeamColor_EnemyTeamAlt"u8);
        if (cg.nextSnap is null)
            return;
        if (!ShouldDrawPlayerLineOfSightTargetHighlights(cg))
            return;
        throw HighlightBody(0x007b496f, "CG_DrawPlayerTargetHighlightsLineOfSight");
    }
}

internal sealed partial class LuiCodEngine
{
    /// <summary>cg_entitiesArray[n].nextState.eType of an entity the newest snapshot holds, else null.</summary>
    public Func<int, short?>? CgameEntityNextType;
}
