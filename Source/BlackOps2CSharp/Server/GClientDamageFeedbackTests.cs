using System.Text.Json;
using T6.Content.LuiCod;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("weapon-motion-client")]
    static void FullOriginalFeedback(T6HudRig rig)
    {
        using var isolate=rig.Isolate();var g=rig.Game;
        // Match G_InitGame's authored weapon registration before BG_HasPerk examines the viewmodel weapon.
        g.G_SetupWeaponDef();
        string? file=null;
        for(string? d=AppContext.BaseDirectory;d!=null;d=Path.GetDirectoryName(d))
        {string p=Path.Combine(d,"Tests","LaneHOracle","Data","damage_feedback_server.json");if(File.Exists(p)){file=p;break;}}
        using var fixture=JsonDocument.Parse(File.ReadAllText(file ?? throw new FileNotFoundException("original server feedback fixture")));
        using var values=new T6ClientWeaponMotionTests.DvarLease(g.Dvars,("bg_viewKickScale",.25f),("perk_damageKickReduction",.5f),("bg_viewKickMin",1),("bg_viewKickMax",8));
        var delay=g.Dvars.Dvar_FindVar("bg_serverDelayDamageKickForPing")!;bool old=delay.Current.Enabled;
        var oldPing=g.ClientPingSource;int count=0;
        try
        {
            foreach(var c in fixture.RootElement.GetProperty("Cases").EnumerateArray())
            {
                ++count;string name=c.GetProperty("Name").GetString()!;
                uint client=T6GameMemory.Client(0),ent=T6GameMemory.Ent(0);
                uint C(int offset)=>client+(uint)GC.AfterSess(offset);
                g.mem.U32(ent+GE.client)=client;g.level_time=1300;
                g.mem.I32(client+GL.playerState_s.pm_type)=c.GetProperty("PmType").GetInt32();
                g.mem.I32(client+GC.sess_maxHealth)=c.GetProperty("Health").GetInt32();
                g.mem.I32(C(GL.gclient_t.damage_blood))=c.GetProperty("Blood").GetInt32();
                g.mem.I32(C(GL.gclient_t.damage_fromWorld))=c.GetProperty("World").GetInt32();
                g.mem.I32(C(GL.gclient_t.damageTime))=1300-c.GetProperty("Age").GetInt32();
                g.mem.F32(C(GL.gclient_t.damage_from))=.2f;g.mem.F32(C(GL.gclient_t.damage_from)+4)=-.5f;g.mem.F32(C(GL.gclient_t.damage_from)+8)=.7f;
                g.mem.F32(C(GL.gclient_t.v_dmg_roll))=3;g.mem.F32(C(GL.gclient_t.v_dmg_pitch))=-4;
                g.mem.F32(client+GL.playerState_s.viewangles)=12;g.mem.F32(client+GL.playerState_s.viewangles+4)=65;g.mem.F32(client+GL.playerState_s.viewangles+8)=15;
                g.mem.I32(client+GL.playerState_s.weapon)=1;g.mem.I32(client+GL.playerState_s.weaponstate)=0;
                g.mem.U32(client+GL.playerState_s.perks)=c.GetProperty("Perk").GetBoolean()?32u:0;
                g.mem.I32(client+GL.playerState_s.damageEvent)=11;g.mem.I32(client+GL.playerState_s.damageYaw)=0;g.mem.I32(client+GL.playerState_s.damagePitch)=0;
                g.mem.I32(client+GL.playerState_s.damageCount)=c.GetProperty("Count").GetInt32();
                g.mem.F32(client+GL.playerState_s.aimSpreadScale)=250;
                delay.Current.Enabled=c.GetProperty("Delay").GetBoolean();g.ClientPingSource=_=>83;
                g.P_DamageFeedback(ent);
                var expected=c.GetProperty("PlayerDamage");
                int[] offsets=[GL.playerState_s.damageEvent,GL.playerState_s.damageYaw,GL.playerState_s.damagePitch,GL.playerState_s.damageCount];
                for(int i=0;i<4;++i)rig.Check(g.mem.U32(client+(uint)offsets[i])==expected[i].GetUInt32(),name+" complete source PS damage word"+i);
                var image=c.GetProperty("ClientDamage");
                rig.Check(g.mem.U32(C(GL.gclient_t.damageTime))==image[0].GetUInt32(),name+" source delay clock");
                void Same(float actual,uint bits,string label)
                {float x=BitConverter.UInt32BitsToSingle(bits);rig.Check(float.IsFinite(actual)&&MathF.Abs(actual-x)<=.000004f,name+label);}
                Same(g.mem.F32(C(GL.gclient_t.v_dmg_roll)),image[1].GetUInt32()," exact roll");
                Same(g.mem.F32(C(GL.gclient_t.v_dmg_pitch)),image[2].GetUInt32()," exact pitch");
                Same(g.mem.F32(client+GL.playerState_s.aimSpreadScale),c.GetProperty("AimSpread").GetUInt32()," source spread cap");
                rig.Check(g.mem.U32(C(GL.gclient_t.damage_blood))==c.GetProperty("BloodAfter").GetUInt32()&&
                    g.mem.U32(C(GL.gclient_t.damage_fromWorld))==c.GetProperty("WorldAfter").GetUInt32(),name+" source damage consumption");
            }
        }
        finally{delay.Current.Enabled=old;g.ClientPingSource=oldPing;}
        rig.Check(count==9,"all nine complete original server damage transactions replayed");
    }
}
