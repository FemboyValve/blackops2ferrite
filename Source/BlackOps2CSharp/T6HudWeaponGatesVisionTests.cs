using System.Buffers.Binary;
using T6.Content.Hks;
using T6.Content.LuiCod;

namespace T6.Game;

// The view predicates CG_VisionSetApplyToRefdef (t6mp 00446240) asks the weapon gates for: CG_IsInfrared (006e2d00) and
// CG_IsAirborneKillstreak (00513c00).
internal static class T6HudWeaponGatesVisionTests
{
    [HudSuite("vision-view-predicates")]
    static void Predicates(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        T6ServerGame g = rig.Game;
        var view = new T6CgView();
        var gates = new T6HudWeaponGates(g.WeaponDefs, () => view, rig.ClientEngine);
        var cg = new LuiCodCgame();
        uint pistol = g.G_GetWeaponForFullName("fiveseven_mp");
        view.Predicted.WeaponData = pistol;

        // ---- CG_IsInfrared ----
        rig.Check(!gates.IsInfrared(cg), "an unscoped weapon is not infrared");
        view.Predicted.OtherFlags = 0x1000;
        rig.Check(gates.IsInfrared(cg), "otherFlags 0x1000 forces the infrared vision");
        cg.inKillCam = 1; cg.killCamEntityType = 4;
        rig.Check(!gates.IsInfrared(cg), "an entity killcam is never infrared");
        cg.inKillCam = 0; cg.killCamEntityType = 0;
        view.Predicted.OtherFlags = 0x1040;
        rig.Check(!gates.IsInfrared(cg), "otherFlags 0x40 (following) is never infrared");
        view.Predicted.OtherFlags = 0;
        rig.Check(!T6HudWeaponGates.WeapReticleZoom(g.WeaponDefs, view, view.Predicted, pistol, out float zoom) && zoom == 0.0f,
            "CG_GetWeapReticleZoom: a weapon without a scope overlay has no zoom");

        // ---- CG_IsAirborneKillstreak ----
        var dvars = g.LiveWeaponDvars.Values;
        var states = new Dictionary<int, byte[]>();
        byte[]? State(int n) => states.GetValueOrDefault(n);
        cg.nextSnap = new LuiCodSnapshot();
        cg.nextSnap.ps.viewlockedEntNum = 0x3ff;
        rig.Check(!gates.IsAirborneKillstreak(cg, State, dvars), "an ordinary player is not in an airborne killstreak");
        view.Predicted.EFlags2 = 8;
        rig.Check(gates.IsAirborneKillstreak(cg, State, dvars), "eFlags2 bit 3 is an airborne killstreak");
        view.Predicted.EFlags2 = 0; view.Predicted.LinkFlags = 4;
        rig.Check(gates.IsAirborneKillstreak(cg, State, dvars), "remote eyes (linkFlags 4) count as one");
        view.Predicted.LinkFlags = 0;

        // CG_IsClientControlledMissile: view-locked (eFlags2 0x10000000) to an entity whose weapon is hellfire-guided.
        uint hellfire = 0, other = 0;
        for (uint index = 1; index < 256; ++index)
        {
            if (g.WeaponDefs.VariantOrNull(index) is null) continue;
            if (g.WeaponDefs.Def(index).guidedMissileType == T6GuidedMissile.MISSILE_GUIDANCE_HELLFIRE) { if (hellfire == 0) hellfire = index; }
            else if (other == 0) other = index;
        }
        byte[] Missile(uint weapon)
        {
            var image = new byte[GL.entityState_s.Size];
            BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(GL.entityState_s.weapon), weapon);
            return image;
        }
        view.Predicted.EFlags2 = 0x10000000;
        cg.nextSnap.ps.viewlockedEntNum = 70;
        rig.Check(!gates.IsAirborneKillstreak(cg, State, dvars), "view-locked to an entity that is not in the snapshot: no");
        states[70] = Missile(other);
        rig.Check(other != 0 && !gates.IsAirborneKillstreak(cg, State, dvars), "view-locked to an entity with an ordinary weapon: no");
        if (hellfire != 0)
        {
            states[70] = Missile(hellfire);
            rig.Check(gates.IsAirborneKillstreak(cg, State, dvars), "view-locked to a hellfire-guided missile: a client-controlled missile");
        }
        else Console.WriteLine("vision-view-predicates: no hellfire-guided weapon is registered in this rig (the positive case is not exercised)");
        cg.nextSnap.ps.viewlockedEntNum = 0x3ff;
        states[0x3ff] = Missile(hellfire != 0 ? hellfire : other);
        rig.Check(!gates.IsAirborneKillstreak(cg, State, dvars), "viewlocked_entNum 0x3ff is no missile, whatever entity 1023 holds");

        // View-locked vehicle (eFlags 0x4000, eFlags2 0x10000000) with player_disableWeaponsOnVehicle must not trap.
        bool prevDisable = dvars.PlayerDisableWeaponsOnVehicle;
        dvars.PlayerDisableWeaponsOnVehicle = true;
        try
        {
            view.Predicted.EFlags = 0x4000;
            view.Predicted.EFlags2 = 0x10000000;
            view.Predicted.VehiclePos = 0;
            cg.nextSnap.ps.viewlockedEntNum = 70;
            states[70] = Missile(other);
            rig.Check(!gates.IsAirborneKillstreak(cg, State, dvars),
                "view-locked vehicle without vehicleWeapon callback falls back to 0 without trapping");
            rig.Check(!gates.IsAirborneKillstreak(cg, State, dvars, _ => other),
                "view-locked vehicle with non-TV-guided vehicle weapon returns false without trapping");
        }
        finally
        {
            dvars.PlayerDisableWeaponsOnVehicle = prevDisable;
            view.Predicted.EFlags = 0;
        }
    }
}
