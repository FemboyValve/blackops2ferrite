using System.Numerics;
using TI = T6.Game.GL.TurretInfo;

namespace T6.Game;

// ============================================================================
// hud suite "turret-player-view" (BlackOps2CSharpTests hud <install> <map> turret-player-view): the turret arms of the
// player's view origin (G_GetPlayerViewOrigin t6mp 00469d86, G_GetPlayerBodyViewOrigin 004c7e01) and of getPlayerWeapon
// (G_GetPlayerWeapon t6mp 006087a0) for a player with ps.eFlags 0x300.
// ============================================================================

internal sealed partial class T6ServerGame
{
    [HudSuite("turret-player-view")]
    static void TurretPlayerViewSuite(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        rig.ConnectPlayer(0, 1);
        uint client = T6GameMemory.Client(0);
        int number = GTurretTests.SpawnTurret(rig, 300, 400, 3000);
        uint turret = T6GameMemory.Ent(number);

        // On a turret without a model (no tag_player): the player's origin raised by ps.viewHeightCurrent (004dd5e0).
        g.mem.F32(client + GL.playerState_s.origin) = 10;
        g.mem.F32(client + GL.playerState_s.origin + 4) = 20;
        g.mem.F32(client + GL.playerState_s.origin + 8) = 30;
        g.mem.F32(client + GL.playerState_s.viewHeightCurrent) = 44;
        g.mem.I32(client + GL.playerState_s.deltaTime) = 0;
        uint oldFlags = g.mem.U32(client + GL.playerState_s.eFlags);
        g.mem.U32(client + GL.playerState_s.eFlags) = oldFlags | 0x300;
        g.mem.I16(client + GL.playerState_s.viewlocked_entNum) = (short)number;
        g.mem.I32(client + GL.playerState_s.viewlocked) = 1;
        Vector3 view = g.G_GetPlayerViewOrigin(client);
        rig.CheckEqual(view, new Vector3(10, 20, 74), "no tag_player: origin + viewHeightCurrent");
        float[] body = g.G_GetPlayerBodyViewOrigin(client);
        rig.Check(body[0] == 10 && body[1] == 20 && body[2] == 74, "the body view origin takes the same arm");

        // With a model that has tag_player the view origin is the tag's world position.
        g.G_SetModel(turret, "t6_wpn_turret_sentry_gun");
        g.G_DObjUpdate(turret);
        bool hasTag = g.G_DObjGetWorldTagPos(turret, g.scr_const["tag_player"], out Vector3 tag);
        view = g.G_GetPlayerViewOrigin(client);
        rig.CheckEqual(view, hasTag ? tag : new Vector3(10, 20, 74), hasTag ? "tag_player of the turret" : "the sentry gun has no tag_player: the fallback");

        // getPlayerWeapon: the turret's weapon while the view is locked on it; the viewmodel weapon otherwise.
        uint turretWeapon = g.mem.U32(turret + GL.gentity_t.s + GL.entityState_s.weapon);
        rig.Check(turretWeapon != 0 && (turretWeapon & 0xff) != 0, "the turret has a weapon");
        var pmoveHost = new T6PmoveHost(new ServerPmoveWorld(g), new T6MovementDvars());
        var host = new T6PmWeaponHost(pmoveHost, g.WeaponDefs, g.LiveWeaponDvars.Values)
        {
            TurretWeapon = ps => g.mem.I32(T6GameMemory.Client(ps.ClientNum) + GL.playerState_s.viewlocked) == 0 ? 0
                : g.mem.U32(T6GameMemory.Ent(g.mem.I16(T6GameMemory.Client(ps.ClientNum) + GL.playerState_s.viewlocked_entNum)) + GL.gentity_t.s + GL.entityState_s.weapon),
        };
        var pm = new T6Pmove();
        pm.Ps.ClientNum = 0;
        pm.Ps.EFlags = 0x300;
        rig.CheckEqual(host.PlayerWeapon(pm), turretWeapon, "a player on a turret fires the turret's weapon");
        g.mem.I32(client + GL.playerState_s.viewlocked) = 0;
        rig.CheckEqual(host.PlayerWeapon(pm), T6BgWeaponsPs.GetViewmodelWeapon(g.WeaponDefs, pm.Ps), "without a view lock: the viewmodel weapon");
        var unwired = new T6PmWeaponHost(pmoveHost, g.WeaponDefs, g.LiveWeaponDvars.Values);
        bool trapped = false;
        try { unwired.PlayerWeapon(pm); }
        catch (T6WeaponTrap) { trapped = true; }
        rig.Check(trapped, "a pmove host without a turret weapon source stays a loud trap");

        g.mem.U32(client + GL.playerState_s.eFlags) = oldFlags;
        g.mem.I16(client + GL.playerState_s.viewlocked_entNum) = 0x3ff;
        rig.Check(g.mem.U32(g.mem.U32(turret + (uint)GL.gentity_t.pTurretInfo) + TI.flags) != 0, "the turret is untouched");
    }
}
