using System.Reflection;

namespace T6.Game;

// ============================================================================
// hud suite "playerperks": what the unicorn oracle cannot run -- hasperk through the weapon in hand (weapon definitions), setviewmodel
// (the model table), the player form of clientsyssetstate (server commands) and detachall on a non-client (the DObj trap).
// ============================================================================

internal static class GPlayerPerksTests
{
    static T6HudRig.EntityArg Player(int n) => new(n);

    [HudSuite("authored-shield-detach")]
    static void ShieldDetach(T6HudRig rig)
    {
        using var isolation=rig.Isolate();
        var g=rig.Game;
        rig.ConnectPlayer(0,1);
        uint ent=T6GameMemory.Ent(0),client=T6GameMemory.Client(0);
        uint shieldTag=client+(uint)GC.AfterSess(GL.gclient_t.attachShieldTagName);
        uint tag=g.scr_const["tag_weapon_left"];
        var saved=Enumerable.Range(42,20).Select(i=>g.SV_GetConfigstring(0x436+i)).ToArray();
        try
        {
            for(int i=0;i<20;++i)g.SV_SetConfigstring(0x436+42+i,$"shield_detach_fixture_{i}");
            foreach(uint mask in new uint[]{0,0x7ffff,0xa5a5a5a5})
            for(int slot=0;slot<19;++slot)
            {
                for(uint i=0;i<19;++i)
                {
                    g.mem.U16(ent+GL.gentity_t.attachModelNames+i*2)=(ushort)(i==(uint)slot?42:43+i);
                    g.sl.Scr_SetString(ref g.mem.U16(ent+GL.gentity_t.attachTagNames+i*2),tag);
                }
                for(uint i=0;i<6;++i)
                    g.mem.U32(client+GC.sess_cs+GL.clientState_s.attachModelIndex+i*4)=0x12340000+i;
                g.mem.U32(ent+GL.gentity_t.attachIgnoreCollision)=mask;
                g.mem.U32(client+GL.playerState_s.otherFlags)=0x123456ff;
                g.sl.Scr_SetString(ref g.mem.U16(shieldTag),tag);
                rig.CheckResult(rig.CallMethod(0x00844570,Player(0),"shield_detach_fixture_0","tag_weapon_left"),"none",$"detach slot {slot} mask {mask:x}");
                rig.CheckEqual(g.mem.U32(client+GL.playerState_s.otherFlags),0x1234567fu,"shield flag clears before detach");
                rig.CheckEqual(g.mem.U16(shieldTag),(ushort)0,"shield tag owner released");
                for(uint i=0;i<19;++i)
                {
                    uint original=i<(uint)slot?i:i+1;
                    rig.CheckEqual(g.mem.U16(ent+GL.gentity_t.attachModelNames+i*2),i==18?(ushort)0:(ushort)(43+original),"compacted model slot");
                    rig.CheckEqual(g.mem.U16(ent+GL.gentity_t.attachTagNames+i*2),i==18?(ushort)0:(ushort)tag,"compacted tag owner");
                }
                uint expected=mask;
                for(int i=slot;i<18;++i)
                {
                    uint bit=1u<<i;
                    expected=(mask&(bit<<1))==0?expected&~bit:expected|bit;
                }
                expected&=~(1u<<18);
                rig.CheckEqual(g.mem.U32(ent+GL.gentity_t.attachIgnoreCollision),expected,"collision compaction preserves unrelated high bits");
                for(uint i=0;i<6;++i)
                    rig.CheckEqual(g.mem.U32(client+GC.sess_cs+GL.clientState_s.attachModelIndex+i*4),0x12340000+i,"retail player DObj update leaves snapshot publication to normal lifecycle");
                for(uint i=0;i<19;++i)
                    g.sl.Scr_SetString(ref g.mem.U16(ent+GL.gentity_t.attachTagNames+i*2),0);
            }
            g.sl.Scr_SetString(ref g.mem.U16(shieldTag),tag);
            g.mem.U32(client+GL.playerState_s.otherFlags)=0x80;
            rig.CheckResult(rig.CallMethod(0x00844570,Player(0),"shield_detach_fixture_missing","tag_weapon_left"),
                "error:failed to detach model 'shield_detach_fixture_missing' from tag 'tag_weapon_left'","unknown model reports retail failure");
            rig.CheckEqual(g.mem.U32(client+GL.playerState_s.otherFlags),0u,"failed detach still clears shield flag");
            rig.CheckEqual(g.mem.U16(shieldTag),(ushort)0,"failed detach still releases shield tag");
            rig.CheckResult(rig.CallMethod(0x00844570,new T6HudRig.EntityArg(0,1),"shield_detach_fixture_0"),"error:not an entity","entity validation precedes player mutation");
            g.mem.U16(ent+GL.gentity_t.attachModelNames)=42;
            g.sl.Scr_SetString(ref g.mem.U16(ent+GL.gentity_t.attachTagNames),g.scr_const["_"]);
            rig.CheckResult(rig.CallMethod(0x00844570,Player(0),"shield_detach_fixture_0"),"none","omitted tag uses retail empty sentinel");
            g.mem.U16(ent+GL.gentity_t.attachModelNames)=42;
            g.sl.Scr_SetString(ref g.mem.U16(ent+GL.gentity_t.attachTagNames),tag);
            g.sl.Scr_SetString(ref g.mem.U16(shieldTag),tag);
            rig.CheckResult(rig.CallMethod(0x00844570,Player(0),"shield_detach_fixture_0","tag_stowed_back"),
                "error:failed to detach model 'shield_detach_fixture_0' from tag 'tag_stowed_back'","mismatched tag preserves attachment owner");
            rig.CheckEqual(g.mem.U16(ent+GL.gentity_t.attachTagNames),(ushort)tag,"failed tag match retains attachment reference");
            rig.CheckEqual(g.mem.U16(shieldTag),(ushort)0,"failed tag match releases only shield reference");
            uint nonPlayer=T6GameMemory.Ent(21);
            g.mem.U8(nonPlayer+GE.r_inuse)=1;
            g.mem.U32(nonPlayer+GE.client)=0;
            rig.CheckResult(rig.CallMethod(0x00844570,new T6HudRig.EntityArg(21),"shield_detach_fixture_0"),
                "error:This function only supports player entities.","nonplayer rejected before attachment mutation");
            // Exercise the normal client-info publication separately from detach.
            // A zero body requires no fake assets and takes the real DObj-free path.
            g.mem.U16(ent+GE.model)=0;
            typeof(T6ServerGame).GetMethod("UpdatePlayerModel",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(g,new object[]{ent});
            for(uint i=0;i<6;++i)
            {
                rig.CheckEqual(g.mem.U32(client+GC.sess_cs+GL.clientState_s.attachModelIndex+i*4),
                    (uint)g.mem.U16(ent+GL.gentity_t.attachModelNames+i*2),"normal lifecycle publishes attachment model");
                rig.CheckEqual(g.mem.U32(client+GC.sess_cs+GL.clientState_s.attachTagIndex+i*4),
                    (uint)g.mem.U16(ent+GL.gentity_t.attachTagNames+i*2),"normal lifecycle publishes retained tag");
            }
        }
        finally
        {
            for(uint i=0;i<19;++i)g.sl.Scr_SetString(ref g.mem.U16(ent+GL.gentity_t.attachTagNames+i*2),0);
            g.sl.Scr_SetString(ref g.mem.U16(shieldTag),0);
            for(int i=0;i<20;++i)g.SV_SetConfigstring(0x436+42+i,saved[i]);
        }
    }

    [HudSuite("playerperks")]
    static void Run(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        rig.ConnectPlayer(0, 1);
        rig.ConnectPlayer(1, 2);
        uint client = T6GameMemory.Client(0);
        typeof(T6ServerGame).GetMethod("G_SetupWeaponDef", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(g, null);

        // ---- perks: the bit set / cleared in both copies; a clear bit falls back to the weapon in hand (none: no perk) ----
        g.mem.U32(client + 0x548) = 0;
        g.mem.U32(client + 0x54c) = 0;
        rig.CheckResult(rig.CallMethod(0x00829480, Player(0), "specialty_armorvest"), "int:0", "hasperk without the perk or a weapon granting it");
        rig.CheckResult(rig.CallMethod(0x008293b0, Player(0), "specialty_armorvest"), "none", "setperk");
        rig.CheckResult(rig.CallMethod(0x00829480, Player(0), "specialty_armorvest"), "int:1", "hasperk after setperk");
        rig.CheckEqual(g.mem.U32(client + 0x548), 1u << 2, "ps.perks bit 2 (specialty_armorvest)");
        rig.CheckEqual(g.mem.U32(client + 0x5594), 1u << 2, "clientState.perks bit 2");
        rig.CheckResult(rig.CallMethod(0x00829630, Player(0), "specialty_armorvest"), "none", "unsetperk");
        rig.CheckEqual(g.mem.U32(client + 0x548) | g.mem.U32(client + 0x5594), 0u, "both copies cleared");
        rig.CheckResult(rig.CallMethod(0x00829480, Player(0), "specialty_nope"), "error:Unknown perk: specialty_nope" + (char)10, "hasperk of an unknown perk");

        // ---- Zombies perks audit: setperk / hasperk / unsetperk / clearperks across both perk dwords ----
        string[] zmPerks =
        [
            "specialty_armorvest", "specialty_quickrevive", "specialty_fastreload", "specialty_rof",
            "specialty_longersprint", "specialty_scavenger", "specialty_additionalprimaryweapon",
            "specialty_finalstand", "specialty_deadshot", "specialty_flakjacket",
            "specialty_grenadepulldeath", "specialty_nomotionsensor", "specialty_unlimitedsprint"
        ];
        foreach (string perk in zmPerks)
        {
            rig.CheckResult(rig.CallMethod(0x00829480, Player(0), perk), "int:0", $"hasperk({perk}) initially 0");
            rig.CheckResult(rig.CallMethod(0x008293b0, Player(0), perk), "none", $"setperk({perk})");
            rig.CheckResult(rig.CallMethod(0x00829480, Player(0), perk), "int:1", $"hasperk({perk}) after setperk");
            rig.CheckResult(rig.CallMethod(0x00829630, Player(0), perk), "none", $"unsetperk({perk})");
            rig.CheckResult(rig.CallMethod(0x00829480, Player(0), perk), "int:0", $"hasperk({perk}) after unsetperk");
        }
        foreach (string perk in zmPerks)
            rig.CheckResult(rig.CallMethod(0x008293b0, Player(0), perk), "none", $"setperk({perk}) before clearperks");
        rig.CheckResult(rig.CallMethod(0x008296f0, Player(0)), "none", "clearperks");
        rig.CheckEqual(g.mem.U32(client + 0x548) | g.mem.U32(client + 0x54c) | g.mem.U32(client + 0x5594) | g.mem.U32(client + 0x5598), 0u, "clearperks zeroes both perk dwords in ps and clientState");

        // ---- setviewmodel ----
        int savedInitializing = g.level_initializing;
        g.level_initializing = 0;
        rig.CheckResult(rig.CallMethod(0x00822cb0, Player(0), ""), "error:usage: setviewmodel(<model name>)", "setviewmodel with an empty name");
        rig.CheckResult(rig.CallMethod(0x00822cb0, Player(0), "no_such_viewmodel"), "error:model 'no_such_viewmodel' not precached", "setviewmodel with an unknown model");
        g.level_initializing = 1;
        rig.CheckResult(rig.CallFn(0x0084f420, "viewmodel_test"), "none", "precachemodel");
        rig.CheckResult(rig.CallMethod(0x00822cb0, Player(0), "viewmodel_test"), "none", "setviewmodel");
        rig.CheckEqual(g.mem.I32(client + 0x54e4), g.G_ModelIndex("viewmodel_test"), "sess.viewmodelIndex is the model index");
        rig.Check(g.mem.I32(client + 0x54e4) != 0, "a real model index");

        // ---- clientsyssetstate on a player ----
        foreach (var c in g.svs_clients)
            c.reliableCommands.Clear();
        rig.CheckResult(rig.CallMethod(0x00829990, Player(0), 3, "on"), "error:ClientSysSetState - state index (3) unregistered.  Use ClientSysRegister first.", "unregistered slot");
        rig.CheckResult(rig.CallMethod(0x00829990, Player(0), 9, "on"), "error:ClientSysSetState - state index (9) out of bounds (0 - 8)", "slot out of bounds");
        rig.CheckResult(rig.CallFn(0x00855eb0, "mysys"), "int:0", "clientsysregister");
        foreach (var c in g.svs_clients)
            c.reliableCommands.Clear();
        rig.CheckResult(rig.CallMethod(0x00829990, Player(1), 0, "a b"), "none", "clientsyssetstate(0, 'a b')");
        rig.CheckEqual(string.Join("|", g.svs_clients[1].reliableCommands), "0 0 \\n\\mysys\\s\\a!b", "the command goes to that client only");
        rig.CheckEqual(g.svs_clients[0].reliableCommands.Count, 0, "and not to the others");
        rig.CheckResult(rig.CallFn(0x00855f70, 0, "x y"), "none", "the function form");
        rig.CheckEqual(g.svs_clients[0].reliableCommands.Count, 1, "reaches every client");
        g.SV_SetConfigstring(0x3e8, "");

        // ---- detachall ----
        uint e21 = T6GameMemory.Ent(21);
        g.mem.U8(e21 + GE.r_inuse) = 1;
        g.mem.U16(e21 + (uint)GL.gentity_t.attachModelNames) = 7;
        g.mem.U32(e21 + (uint)GL.gentity_t.attachIgnoreCollision) = 1;
        rig.CheckResult(rig.CallMethod(0x00845010, new T6HudRig.EntityArg(21)), "none", "detachall on a non-client rebuilds its DObj (no model: none)");
        rig.Check(g.mem.U16(e21 + (uint)GL.gentity_t.attachModelNames) == 0 && g.mem.U32(e21 + (uint)GL.gentity_t.attachIgnoreCollision) == 0
            && g.Com_GetServerDObj(21) == null, "detachall clears the slots and the collision mask of a non-client");
        g.mem.U8(e21 + GE.r_inuse) = 0;
        rig.CheckResult(rig.CallMethod(0x00845010, new T6HudRig.EntityArg(0, 1)), "error:not an entity", "detachall on a non-entity");
        g.level_initializing = savedInitializing;
    }
}
