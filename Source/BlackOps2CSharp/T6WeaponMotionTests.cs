using System.Numerics;
using System.Reflection;
using System.Text.Json;

namespace T6.Game;

internal static class T6WeaponMotionTests
{
    internal sealed class Definitions(IT6WeaponDefs inner,T6WeaponDef definition) : IT6WeaponDefs
    {
        internal readonly T6WeaponVariantDef Variant = new()
        {WeapDef=definition,fAdsSwayHorizScale=.25f,fAdsSwayVertScale=.35f};
        public T6WeaponVariantDef? VariantOrNull(uint weapon)=>Variant;
        public T6WeaponAttachment? AttachmentOrNull(uint weapon,uint field)=>null;
        public T6WeaponAttachment DefaultAttachment {get;}=new();
        public T6WeaponAttachmentUnique? AttachmentUniqueOrNull(uint weapon,int index)=>null;
        public int SharedAmmoCap(int index)=>inner.SharedAmmoCap(index);
        public bool HasGunModel(uint weapon,int index)=>inner.HasGunModel(weapon,index);
        public string? XAnimName(uint weapon,int slot)=>inner.XAnimName(weapon,slot);
        public IT6AttachmentTable AttachmentTable=>inner.AttachmentTable;
        public int LastParsedWeaponIndex=>1;
        public int PlayerAnimTypeSniper=>inner.PlayerAnimTypeSniper;
        public int PlayerAnimTypeSniperRearclip=>inner.PlayerAnimTypeSniperRearclip;
    }
    static Vector3 Vector(JsonElement values)=>new(values[0].GetSingle(),values[1].GetSingle(),values[2].GetSingle());
    static float Float(uint bits)=>BitConverter.UInt32BitsToSingle(bits);
    static string Fixture()
    {
        if(Environment.GetEnvironmentVariable("T6_WEAPON_MOTION_ORACLE") is {Length:>0} path)return path;
        for(string? d=AppContext.BaseDirectory;d!=null;d=Path.GetDirectoryName(d))
        {
            string candidate=Path.Combine(d,"Tests","LaneHOracle","Data","weapon_motion_client.json");
            if(File.Exists(candidate))return candidate;
        }
        throw new FileNotFoundException("Run weapon_motion_client_oracle.py to capture the source transactions.");
    }
    [HudSuite("weapon-motion-core")]
    static void FullOriginalMotion(T6HudRig rig)
    {
        using var document=JsonDocument.Parse(File.ReadAllText(Fixture()));
        var root=document.RootElement;
        var definition=new T6WeaponDef();
        foreach(var property in root.GetProperty("Definition").EnumerateObject())
        {
            var field=typeof(T6WeaponDef).GetField(property.Name)!;
            object value=field.FieldType==typeof(Vector2)?(object)new Vector2(property.Value[0].GetSingle(),property.Value[1].GetSingle()):
                field.FieldType==typeof(Vector3)?Vector(property.Value):
                field.FieldType==typeof(int)?(object)property.Value.GetInt32():property.Value.GetSingle();
            field.SetValue(definition,value);
        }
        var defs=new Definitions(rig.Game.WeaponDefs,definition);
        // Null original dvar pointers have zero numeric/vector results. These are
        // input conditions, not shipping defaults; live bridge reads registered dvars.
        var view=new T6ViewDvars{BgWeaponBobLag=0,BgWeaponBobAmplitudeBaseLaser=0,
            BgWeaponBobAmplitudeRoll=0,BgWeaponBobAmplitudeRollLaser=0,BgWeaponBobMax=0,
            BgWeaponBobAmplitudeSwimming=default,BgWeaponBobAmplitudeDtp=default,
            BgWeaponBobAmplitudeProne=default,BgWeaponBobAmplitudeDucked=default,
            BgWeaponBobAmplitudeStanding=default,BgWeaponBobAmplitudeSprinting=default};
        var dvars=new T6WeaponMotionDvars{View=view};
        int cases=0;
        foreach(var c in root.GetProperty("Cases").EnumerateArray())
        {
            ++cases;string name=c.GetProperty("Name").GetString()!;
            var input=c.GetProperty("Input");
            dvars.View=input.GetProperty("Bob").GetBoolean()?new T6ViewDvars():view;
            definition.aimDownSight=input.GetProperty("Aim").GetBoolean();
            definition.overlayReticle=input.GetProperty("Scope").GetBoolean()?1:0;
            var ps=new T6PlayerState{WeaponData=1,EFlags=input.GetProperty("EFlags").GetUInt32(),
                Weaponstate=input.GetProperty("Weaponstate").GetInt32(),FWeaponPosFrac=input.GetProperty("FWeaponPosFrac").GetSingle(),
                ViewanglesPitch=12,ViewanglesYaw=65,ViewanglesRoll=input.GetProperty("ViewanglesRoll").GetSingle(),
                Velocity=new(50,100,0),Speed=190,WeaponTime=100,WeaponIdleTime=1200,Leanf=input.GetProperty("Leanf").GetSingle(),
                BobCycle=83,PmFlags=input.GetProperty("PmFlags").GetUInt32(),ViewHeightTarget=input.GetProperty("ViewHeightTarget").GetInt32(),
                Waterlevel=input.GetProperty("Waterlevel").GetInt32()};
            uint[] initial=c.GetProperty("Initial").EnumerateArray().Select(x=>x.GetUInt32()).ToArray();
            uint[] expected=c.GetProperty("Output").EnumerateArray().Select(x=>x.GetUInt32()).ToArray();
            Vector3 V(int word)=>new(Float(initial[word]),Float(initial[word+1]),Float(initial[word+2]));
            var state=new T6WeaponMotionState{Xyspeed=Float(initial[1]),Seconds=Float(initial[2]),LastIdleFactor=Float(initial[3]),
                Time=(int)initial[4],DamageTime=(int)initial[5],DamagePitch=Float(initial[6]),DamageRoll=Float(initial[7]),
                BaseAngles=V(9),BaseOrigin=V(12),RecoilAngles=V(15),RecoilSpeed=V(18),
                SwayAngles=V(21),SwayOrigin=V(24),SwayViewAngles=V(27),BobAngles=V(30),
                ShellShockStart=(int)initial[33],ShellShockDuration=(int)initial[34],ShellShockFadeTime=(int)initial[35],
                DamageKickAngles=V(36),IsServer=true};
            var viewOutput=T6WeaponMotion.ViewMovement(defs,ps,state,dvars.View,50);
            var output=T6WeaponMotion.Calculate(defs,ps,state,dvars,_=>false,_=>throw new InvalidOperationException());
            void Same(float actual,uint bits,string what)
            {
                float expectedValue=Float(bits);
                // Platform sin/cos differ by a few ULPs; retain a bounded absolute
                // comparison of complete results instead of overriding original math.
                rig.Check(float.IsFinite(actual) && MathF.Abs(actual-expectedValue)<=0.000004f,
                    $"full original weapon motion {name} {what}: {actual:R} vs {expectedValue:R}");
            }
            void SameVector(Vector3 actual,int word,string what)
            {Same(actual.X,expected[word],what+"X");Same(actual.Y,expected[word+1],what+"Y");Same(actual.Z,expected[word+2],what+"Z");}
            Same(state.LastIdleFactor,expected[3],"idlehistory");
            SameVector(state.BaseAngles,9,"baseangles");SameVector(state.BaseOrigin,12,"baseorigin");
            SameVector(state.RecoilAngles,15,"recoilangles");SameVector(state.RecoilSpeed,18,"recoilspeed");
            SameVector(state.SwayAngles,21,"swayangles");SameVector(state.SwayOrigin,24,"swayorigin");
            SameVector(state.SwayViewAngles,27,"swayview");SameVector(state.BobAngles,30,"bob");SameVector(state.DamageKickAngles,36,"damage");
            uint[] result=c.GetProperty("Angles").EnumerateArray().Select(x=>x.GetUInt32()).ToArray();
            Same(output.X,result[0],"outputpitch");Same(output.Y,result[1],"outputyaw");Same(output.Z,result[2],"outputroll");
            var origin=T6WeaponMotion.Origin(ps,state);
            uint[] originResult=c.GetProperty("Origin").EnumerateArray().Select(x=>x.GetUInt32()).ToArray();
            Same(origin.X,originResult[0],"originX");Same(origin.Y,originResult[1],"originY");Same(origin.Z,originResult[2],"originZ");
            uint[] viewResult=c.GetProperty("ViewAngles").EnumerateArray().Select(x=>x.GetUInt32()).ToArray();
            Same(viewOutput.X,viewResult[0],"viewpitch");Same(viewOutput.Y,viewResult[1],"viewyaw");Same(viewOutput.Z,viewResult[2],"viewroll");
        }
        rig.Check(cases==26,"all twenty-six complete original motion transactions replayed");
    }

    [HudSuite("weapon-motion-core")]
    static void ServerRetainedBasis(T6HudRig rig)
    {
        using var isolate=rig.Isolate();
        var g=rig.Game;
        typeof(T6ServerGame).GetMethod("G_SetupWeaponDef",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(g,null);
        rig.ConnectPlayer(0,1);
        uint client=T6GameMemory.Client(0);
        var ps=(T6PlayerState)typeof(T6ServerGame).GetMethod("LoadPlayerState",BindingFlags.Instance|BindingFlags.NonPublic)!
            .Invoke(g,[T6GameMemory.Ent(0)])!;
        ps.WeaponData=g.G_GetWeaponForFullName("fiveseven_mp");
        ps.ViewanglesPitch=12;ps.ViewanglesYaw=90;ps.FWeaponPosFrac=0;
        var cmd=new T6UserCmd{AnglesPitch=0,AnglesYaw=0,DamageKickPitch=-1234,DamageKickRoll=2345};
        var state=g.LoadWeaponMotion(client,ps,50,cmd);
        rig.Check(state.DamageKickAngles.X==-1234*0.0054931640625f &&
            state.DamageKickAngles.Z==2345*0.0054931640625f && cmd.Copy().DamageKickPitch==-1234 && cmd.Copy().DamageKickRoll==2345,
            "source signed command damagekick shorts survive owned copying and native unpacking");
        g.UpdateWeaponMotion(client,ps,cmd,50,new T6MovementDvars());
        rig.Check(g.mem.F32(client+(uint)GC.AfterSess(GL.gclient_t.fGunPitch))==12 &&
            g.mem.F32(client+(uint)GC.AfterSess(GL.gclient_t.fGunYaw))==90,
            "server gun basis uses retained pre-Pmove view, not new command yaw0 or zero gun fields");
        var retained=g.LoadWeaponMotion(client,ps,50,cmd);
        rig.Check(retained.SwayViewAngles==new Vector3(12,90,ps.ViewanglesRoll),
            "server source weapon-state writeback owns complete sway view history");
        int[] fields=[GL.gclient_t.baseAngles,GL.gclient_t.baseOrigin,GL.gclient_t.recoilAngles,
            GL.gclient_t.recoilSpeed,GL.gclient_t.swayAngles,GL.gclient_t.swayOffset,GL.gclient_t.swayViewAngles];
        Vector3[] vectors=[new(1,2,3),new(4,5,6),new(7,8,9),new(10,11,12),new(13,14,15),new(16,17,18),new(19,20,21)];
        byte[] before=new byte[GL.gclient_t.Size];
        for(int i=0;i<before.Length;++i)before[i]=g.mem.U8(client+(uint)i);
        retained.BaseAngles=vectors[0];retained.BaseOrigin=vectors[1];retained.RecoilAngles=vectors[2];retained.RecoilSpeed=vectors[3];
        retained.SwayAngles=vectors[4];retained.SwayOrigin=vectors[5];retained.SwayViewAngles=vectors[6];retained.LastIdleFactor=.625f;
        g.SaveWeaponMotion(client,retained);
        var written=g.LoadWeaponMotion(client,ps,50,cmd);
        rig.Check(written.BaseAngles==vectors[0] && written.BaseOrigin==vectors[1] && written.RecoilAngles==vectors[2] &&
            written.RecoilSpeed==vectors[3] && written.SwayAngles==vectors[4] && written.SwayOrigin==vectors[5] &&
            written.SwayViewAngles==vectors[6] && written.LastIdleFactor==.625f,
            "actual server bridge saves and reloads every original retained motion vector and idle history");
        bool owner=true;
        int idle=GC.AfterSess(GL.gclient_t.fLastIdleFactor);
        for(int i=0;i<before.Length;++i)
        {
            bool owned=i>=idle && i<idle+4 || fields.Any(f=>i>=GC.AfterSess(f) && i<GC.AfterSess(f)+12);
            if(!owned && g.mem.U8(client+(uint)i)!=before[i])owner=false;
            g.mem.U8(client+(uint)i)=before[i];
        }
        rig.Check(owner,"G_SaveWeaponState bridge preserves every byte outside its exact original retained ownership");
        typeof(T6ServerGame).GetMethod("StoreSessCmd",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(g,[client,cmd]);
        rig.Check(g.mem.I16(client+GC.sess_cmd+0x30)==cmd.DamageKickPitch &&
            g.mem.I16(client+GC.sess_cmd+0x32)==cmd.DamageKickRoll,
            "actual session command owner serializes both source signed damage-angle shorts");
        var bob=g.Dvars.Dvar_FindVar("bg_bobMax")!;
        float saved=bob.Current.Value;
        try
        {
            bob.Current.Value=7.25f;
            var actual=(T6WeaponMotionDvars)typeof(T6ServerGame).GetMethod("WeaponMotionDvars",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(g,null)!;
            rig.Check(actual.View.BgBobMax==7.25f,"server camera bob cap reads actual bg_bobMax registration every transaction");
        }
        finally{bob.Current.Value=saved;}
    }
}
