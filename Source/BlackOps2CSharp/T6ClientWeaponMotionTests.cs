using System.Numerics;
using System.Text.Json;
using T6.Content.LuiCod;

namespace T6.Game;

internal static class T6ClientWeaponMotionTests
{
    internal sealed class DvarLease(Dvars dvars,params (string Name,float Value)[] inputs):IDisposable
    {
        readonly (Dvar Dvar,float Value)[] saved=inputs.Select(x=>
        {
            var d=dvars.Dvar_FindVar(x.Name)!;float old=d.Current.Value;d.Current.Value=x.Value;return(d,old);
        }).ToArray();
        public void Dispose(){foreach(var (d,value) in saved)d.Current.Value=value;}
    }
    static JsonDocument Fixture(string name)
    {
        for(string? dir=AppContext.BaseDirectory;dir!=null;dir=Path.GetDirectoryName(dir))
        {
            string path=Path.Combine(dir,"Tests","LaneHOracle","Data",name+".json");
            if(File.Exists(path))return JsonDocument.Parse(File.ReadAllText(path));
        }
        throw new FileNotFoundException("missing original client fixture "+name);
    }
    static Vector3 Vector(JsonElement e)=>new(e[0].GetSingle(),e[1].GetSingle(),e[2].GetSingle());
    static void Same(T6HudRig rig,float actual,uint bits,string label)
    {
        float expected=BitConverter.UInt32BitsToSingle(bits);
        rig.Check(float.IsFinite(actual)&&MathF.Abs(actual-expected)<=.000004f,$"{label}: {actual:R} vs {expected:R}");
    }
    static void VectorSame(T6HudRig rig,Vector3 actual,JsonElement e,string name,int start=0)
    {Same(rig,actual.X,e[start].GetUInt32(),name+"X");Same(rig,actual.Y,e[start+1].GetUInt32(),name+"Y");Same(rig,actual.Z,e[start+2].GetUInt32(),name+"Z");}
    [HudSuite("weapon-motion-client")]
    static void CameraKickOriginal(T6HudRig rig)
    {
        using var isolate=rig.Isolate();var d=rig.Game.Dvars;
        using var values=new DvarLease(d,("bg_chargeShotCenterSpeedReductionPerBullet",.25f),("bg_chargeShotMinCenterSpeed",7));
        var definition=new T6WeaponDef{fAdsViewKickCenterDuckedScale=.75f,fAdsViewKickCenterProneScale=.5f};
        var defs=new T6WeaponMotionTests.Definitions(rig.Game.WeaponDefs,definition);
        defs.Variant.fAdsViewKickCenterSpeed=40;defs.Variant.fHipViewKickCenterSpeed=30;
        using var fixture=Fixture("weapon_camera_kick_client");int count=0;
        foreach(var c in fixture.RootElement.GetProperty("Cases").EnumerateArray())
        {
            ++count;string name=c.GetProperty("Name").GetString()!;
            uint charge=c.GetProperty("Charge").GetUInt32();definition.fireType=charge==0?0:8;
            var ps=new T6PlayerState{WeaponData=1,FWeaponPosFrac=c.GetProperty("Fraction").GetSingle(),ChargeShotLevel=charge,
                ViewHeightTarget=c.GetProperty("Height").GetInt32(),Waterlevel=c.GetProperty("Water").GetInt32()};
            var cg=new T6CgView{Frametime=c.GetProperty("Ms").GetInt32(),CameraKickAngles=Vector(c.GetProperty("Angles")),CameraKickVelocity=Vector(c.GetProperty("Velocity"))};
            T6ClientCameraKick.Step(defs,ps,cg,d);
            VectorSame(rig,cg.CameraKickVelocity,c.GetProperty("Output"),name+" velocity");
            VectorSame(rig,cg.CameraKickAngles,c.GetProperty("Output"),name+" angles",3);
        }
        rig.Check(count==12,"all twelve complete paired camera kick transactions replayed");
    }
    [HudSuite("weapon-motion-client")]
    static void DamageFeedbackOriginal(T6HudRig rig)
    {
        using var isolate=rig.Isolate();var d=rig.Game.Dvars;
        using var values=new DvarLease(d,("bg_viewKickScale",.25f),("perk_damageKickReduction",.5f),("bg_viewKickMin",1),("bg_viewKickMax",8));
        var defs=new T6WeaponMotionTests.Definitions(rig.Game.WeaponDefs,new T6WeaponDef());
        using var fixture=Fixture("damage_feedback_client");int count=0;
        foreach(var c in fixture.RootElement.GetProperty("Cases").EnumerateArray())
        {
            ++count;string name=c.GetProperty("Name").GetString()!;
            var ps=new T6PlayerState{WeaponData=1,Perks0=c.GetProperty("Perk").GetBoolean()?32u:0};
            var cg=new T6CgView{Time=1300,VDmgPitch=3,VDmgRoll=-4,RefdefAxis0=Vector3.UnitX,RefdefAxis1=-Vector3.UnitY,RefdefAxis2=Vector3.UnitZ};
            int[] times=[22,13,15,7,7,17,18,20];for(int i=0;i<8;++i)cg.ViewDamage[i].Time=times[i];
            int randomCalls=0,healthCalls=0;
            T6ClientDamageFeedback.Update(defs,cg,ps,1275,c.GetProperty("Yaw").GetInt32(),c.GetProperty("Pitch").GetInt32(),c.GetProperty("Damage").GetInt32(),d,
                ()=>{++randomCalls;return 41;},()=>++healthCalls);
            var output=c.GetProperty("Output");Same(rig,cg.VDmgPitch,output[0].GetUInt32(),name+" pitch");
            Same(rig,cg.VDmgRoll,output[1].GetUInt32(),name+" roll");Same(rig,cg.VDmgFlash,output[2].GetUInt32(),name+" flash");
            rig.Check(cg.DamageTime==c.GetProperty("DamageTime").GetInt32()&&cg.VDmgTime==c.GetProperty("VDamageTime").GetInt32(),name+" actual snapshot/current clocks");
            var ring=c.GetProperty("ViewDamage");
            for(int i=0;i<8;++i)
            {
                rig.Check(cg.ViewDamage[i].Time==ring[i*3].GetInt32()&&cg.ViewDamage[i].Duration==ring[i*3+1].GetInt32(),name+" directional ring"+i);
                Same(rig,cg.ViewDamage[i].Yaw,ring[i*3+2].GetUInt32(),name+" yaw"+i);
            }
            rig.Check(healthCalls==1&&randomCalls==(name=="world"?0:1),name+" source random/health call admission");
        }
        rig.Check(count==8,"all eight complete paired client damage transactions replayed");
    }
    [HudSuite("weapon-motion-client")]
    static void CgameBuildSaveOriginal(T6HudRig rig)
    {
        var defs=new T6WeaponMotionTests.Definitions(rig.Game.WeaponDefs,new T6WeaponDef{hipIdleSpeed=2.5f});
        using var fixture=Fixture("weapon_motion_cgame_state_client");int count=0;
        foreach(var c in fixture.RootElement.GetProperty("Cases").EnumerateArray())
        {
            ++count;string name=c.GetProperty("Name").GetString()!;
            Vector3 V(int j)=>new(j+.125f,-j-.25f,j+.5f);
            var cg=new T6CgView{Time=1300,Frametime=50,Xyspeed=112,FLastIdleFactor=.8f,
                ResetWeaponStateFlag=c.GetProperty("Reset").GetBoolean(),DamageTime=c.GetProperty("Damage").GetInt32(),VDmgPitch=3,VDmgRoll=-4,
                ShellShockStart=1000,ShellShockDuration=1800,WeaponIdleTime=731,
                WeaponBaseOrigin=V(0),WeaponBaseAngles=V(1),WeaponSwayViewAngles=V(2),WeaponSwayAngles=V(3),
                WeaponSwayOrigin=V(4),WeaponRecoilAngles=V(5),WeaponRecoilSpeed=V(6),DamageKickAngles=V(7)};
            if(c.GetProperty("Shock").GetBoolean())
            {cg.ShellShockParameters=new byte[0x204];System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(cg.ShellShockParameters.AsSpan(0x14),3000);}
            var ps=new T6PlayerState{WeaponData=1,FWeaponPosFrac=c.GetProperty("Fraction").GetSingle(),WeaponIdleTime=217,
                HoldBreathScale=1.25f,ViewanglesPitch=12,ViewanglesYaw=65,ViewanglesRoll=15};
            var state=T6ClientWeaponMotion.Build(defs,cg,ps);var expected=c.GetProperty("Built");
            Same(rig,state.Xyspeed,expected[1].GetUInt32(),name+" xy");Same(rig,state.Seconds,expected[2].GetUInt32(),name+" seconds");
            Same(rig,state.LastIdleFactor,expected[3].GetUInt32(),name+" idle");
            rig.Check(state.Time==expected[4].GetInt32()&&state.DamageTime==expected[5].GetInt32(),name+" source clocks");
            Same(rig,state.DamagePitch,expected[6].GetUInt32(),name+" damage pitch");Same(rig,state.DamageRoll,expected[7].GetUInt32(),name+" damage roll");
            VectorSame(rig,state.BaseAngles,expected,name+" base angles",9);VectorSame(rig,state.BaseOrigin,expected,name+" base origin",12);
            VectorSame(rig,state.RecoilAngles,expected,name+" recoil angles",15);VectorSame(rig,state.RecoilSpeed,expected,name+" recoil speed",18);
            VectorSame(rig,state.SwayAngles,expected,name+" sway angles",21);VectorSame(rig,state.SwayOrigin,expected,name+" sway origin",24);
            VectorSame(rig,state.SwayViewAngles,expected,name+" sway view",27);VectorSame(rig,state.DamageKickAngles,expected,name+" cleared damage",36);
            rig.Check(state.ShellShockStart==expected[33].GetInt32()&&state.ShellShockDuration==expected[34].GetInt32()&&
                state.ShellShockFadeTime==expected[35].GetInt32()&&!state.IsServer,name+" actual source shock/fade/client selection");
            var changes=c.GetProperty("BuildCg");
            rig.Check(!cg.ResetWeaponStateFlag&&cg.WeaponIdleTime==changes.GetProperty("0x69790")[0].GetInt32()&&
                ps.WeaponIdleTime==changes.GetProperty("0x48104")[0].GetInt32(),name+" independent idle clock and reset flag");
            var save=c.GetProperty("SaveWs");float F(int i)=>BitConverter.UInt32BitsToSingle(save[i].GetUInt32());
            Vector3 W(int i)=>new(F(i),F(i+1),F(i+2));
            state.LastIdleFactor=F(3);state.BaseAngles=W(9);state.BaseOrigin=W(12);state.RecoilAngles=W(15);state.RecoilSpeed=W(18);
            state.SwayAngles=W(21);state.SwayOrigin=W(24);state.SwayViewAngles=W(27);state.DamageKickAngles=W(36);
            T6ClientWeaponMotion.Save(cg,state);var written=c.GetProperty("SaveCg");
            Same(rig,cg.FLastIdleFactor,written.GetProperty("0x4ae48")[0].GetUInt32(),name+" saved idle");
            foreach(var (v,offset) in new (Vector3,string)[]{(cg.WeaponBaseOrigin,"0x4ae4c"),(cg.WeaponBaseAngles,"0x4ae58"),
                (cg.WeaponSwayViewAngles,"0x64a38"),(cg.WeaponSwayAngles,"0x64a44"),(cg.WeaponSwayOrigin,"0x64a50"),
                (cg.WeaponRecoilAngles,"0x64a5c"),(cg.WeaponRecoilSpeed,"0x64a68"),(cg.DamageKickAngles,"0x64a74")})
                VectorSame(rig,v,written.GetProperty(offset),name+" actual saved "+offset);
        }
        rig.Check(count==4,"all four unchanged complete paired CG build/save transactions replayed");
    }
    [HudSuite("weapon-motion-client")]
    static void ActualCommandPacking(T6HudRig rig)
    {
        var cg=new T6CgView{DamageKickAngles=new(-7.75f,12.5f,99)};bool enabled=true;
        var builder=new T6UserCmdBuilder();builder.BindDamageKick(cg,()=>enabled);
        var cmd=builder.Build(default,1300,false);
        rig.Check(cmd.DamageKickPitch==unchecked((short)(int)(-7.75f*182.04444885253906f))&&
            cmd.DamageKickRoll==unchecked((short)(int)(12.5f*182.04444885253906f)),"actual CL_CreateCmd source X/Y signed packing");
        rig.Check(cmd.Copy().DamageKickPitch==cmd.DamageKickPitch&&cmd.Copy().DamageKickRoll==cmd.DamageKickRoll,"retained command copies own both signed source shorts");
        enabled=false;cmd=builder.Build(default,1350,false);
        rig.Check(cmd.DamageKickPitch==0&&cmd.DamageKickRoll==0,"disabled source packing preserves newly initialized command bytes");
    }
    [HudSuite("weapon-motion-client")]
    static void RealShockBankOwnership(T6HudRig rig)
    {
        var bank=rig.Game.ShellShockParameters;var saved=(byte[])bank[5].Clone();
        try
        {
            var host=new T6PmoveHost(new ServerPmoveWorld(rig.Game),new T6MovementDvars());host.BindShellShockParameters(bank);
            System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(bank[5].AsSpan(0x1d4),.375f);
            rig.Check(((IT6PmoveHooks)host).ShellshockMovementScale(5)==.375f,"actual indexed authored bank supplies PM movement scale");
            System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(bank[5].AsSpan(0x1d4),.625f);
            rig.Check(((IT6PmoveHooks)host).ShellshockMovementScale(5)==.625f,"source bank updates remain visible through retained movement binding");
        }
        finally{saved.CopyTo(bank[5],0);}
    }
}
