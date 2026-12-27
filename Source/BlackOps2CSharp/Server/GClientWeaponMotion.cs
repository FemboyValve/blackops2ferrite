using System.Numerics;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    Vector3 MotionVector(uint client,int field)
    {
        uint at=CF(client,field);
        return new(mem.F32(at),mem.F32(at+4),mem.F32(at+8));
    }
    void MotionVector(uint client,int field,Vector3 value)
    {
        uint at=CF(client,field);
        mem.F32(at)=value.X;mem.F32(at+4)=value.Y;mem.F32(at+8)=value.Z;
    }

    // Complete client0081f710 retained input image, followed by0081f890 writeback.
    internal T6WeaponMotionState LoadWeaponMotion(uint client,T6PlayerState ps,int milliseconds,T6UserCmd cmd)
    {
        const float commandScale=0.0054931640625f; // client00c48b78: 360/65536.
        return new()
        {
            Seconds=milliseconds*0.001f,Xyspeed=(float)T6View.BgGetSpeed(ps,level_time),Time=level_time,
            DamageTime=mem.I32(CF(client,GL.gclient_t.damageTime)),
            DamagePitch=mem.F32(CF(client,GL.gclient_t.v_dmg_pitch)),
            DamageRoll=mem.F32(CF(client,GL.gclient_t.v_dmg_roll)),
            ShellShockStart=mem.I32(client+GL.playerState_s.shellshockTime),
            ShellShockDuration=mem.I32(client+GL.playerState_s.shellshockDuration),ShellShockFadeTime=3000,
            LastIdleFactor=mem.F32(CF(client,GL.gclient_t.fLastIdleFactor)),
            BaseAngles=MotionVector(client,GL.gclient_t.baseAngles),BaseOrigin=MotionVector(client,GL.gclient_t.baseOrigin),
            RecoilAngles=MotionVector(client,GL.gclient_t.recoilAngles),RecoilSpeed=MotionVector(client,GL.gclient_t.recoilSpeed),
            SwayAngles=MotionVector(client,GL.gclient_t.swayAngles),SwayOrigin=MotionVector(client,GL.gclient_t.swayOffset),
            SwayViewAngles=MotionVector(client,GL.gclient_t.swayViewAngles),IsServer=true,
            DamageKickAngles=new(cmd.DamageKickPitch*commandScale,0,cmd.DamageKickRoll*commandScale),
        };
    }
    internal void SaveWeaponMotion(uint client,T6WeaponMotionState s)
    {
        mem.F32(CF(client,GL.gclient_t.fLastIdleFactor))=s.LastIdleFactor;
        MotionVector(client,GL.gclient_t.baseAngles,s.BaseAngles);MotionVector(client,GL.gclient_t.baseOrigin,s.BaseOrigin);
        MotionVector(client,GL.gclient_t.recoilAngles,s.RecoilAngles);MotionVector(client,GL.gclient_t.recoilSpeed,s.RecoilSpeed);
        MotionVector(client,GL.gclient_t.swayAngles,s.SwayAngles);MotionVector(client,GL.gclient_t.swayOffset,s.SwayOrigin);
        MotionVector(client,GL.gclient_t.swayViewAngles,s.SwayViewAngles);
    }

    T6WeaponMotionDvars? weaponMotionDvarsCache_;
    long weaponMotionDvarsVersion_ = long.MinValue;
    readonly T6WeaponMotionState weaponMotionScratch_ = new();

    T6WeaponMotionDvars WeaponMotionDvars()
    {
        long version = Dvars.Version;
        if (weaponMotionDvarsCache_ is not null && weaponMotionDvarsVersion_ == version)
            return weaponMotionDvarsCache_;
        weaponMotionDvarsVersion_ = version;
        return weaponMotionDvarsCache_ = T6WeaponMotionDvars.Read(Dvars);
    }

    // Complete client0081f710 retained input image into reusable scratch, followed by 0081f890 writeback.
    T6WeaponMotionState LoadWeaponMotionInto(T6WeaponMotionState s, uint client, T6PlayerState ps, int milliseconds, T6UserCmd cmd)
    {
        const float commandScale = 0.0054931640625f; // client00c48b78: 360/65536.
        s.Seconds = milliseconds * 0.001f;
        s.Xyspeed = (float)T6View.BgGetSpeed(ps, level_time);
        s.Time = level_time;
        s.DamageTime = mem.I32(CF(client, GL.gclient_t.damageTime));
        s.DamagePitch = mem.F32(CF(client, GL.gclient_t.v_dmg_pitch));
        s.DamageRoll = mem.F32(CF(client, GL.gclient_t.v_dmg_roll));
        s.ShellShockStart = mem.I32(client + GL.playerState_s.shellshockTime);
        s.ShellShockDuration = mem.I32(client + GL.playerState_s.shellshockDuration);
        s.ShellShockFadeTime = 3000;
        s.LastIdleFactor = mem.F32(CF(client, GL.gclient_t.fLastIdleFactor));
        s.BaseAngles = MotionVector(client, GL.gclient_t.baseAngles);
        s.BaseOrigin = MotionVector(client, GL.gclient_t.baseOrigin);
        s.RecoilAngles = MotionVector(client, GL.gclient_t.recoilAngles);
        s.RecoilSpeed = MotionVector(client, GL.gclient_t.recoilSpeed);
        s.SwayAngles = MotionVector(client, GL.gclient_t.swayAngles);
        s.SwayOrigin = MotionVector(client, GL.gclient_t.swayOffset);
        s.SwayViewAngles = MotionVector(client, GL.gclient_t.swayViewAngles);
        s.IsServer = true;
        s.DamageKickAngles = new(cmd.DamageKickPitch * commandScale, 0, cmd.DamageKickRoll * commandScale);
        return s;
    }

    // ClientThink_real0043fd2f..0043ff2f: gun basis is the retained player state
    // before Pmove, not this command's newly predicted angles.
    internal void UpdateWeaponMotion(uint client,T6PlayerState ps,T6UserCmd cmd,int milliseconds,T6MovementDvars movement)
    {
        var state=LoadWeaponMotionInto(weaponMotionScratch_,client,ps,milliseconds,cmd);
        var d=WeaponMotionDvars();
        Vector3 viewDelta=T6WeaponMotion.ViewMovement(WeaponDefs,ps,state,d.View,milliseconds);
        Vector3 gun=new(ps.ViewanglesPitch+viewDelta.X,ps.ViewanglesYaw+viewDelta.Y,ps.ViewanglesRoll+viewDelta.Z);
        Vector3 weaponAngles=T6WeaponMotion.Calculate(WeaponDefs,ps,state,d,
            p=>T6Mantle.IsWeaponEquipped(p,movement),
            p=>T6Mantle.GetMantleFrac(p,GTraceWorld.MantleAnims ??
                throw Trap(0x006a6a00,"weapon mantle fraction requires the source mantle animation owner"),movement));
        SaveWeaponMotion(client,state);
        uint viewWeapon=T6BgWeaponsPs.GetViewmodelWeapon(WeaponDefs,ps);
        if(WeaponDefs.Def(viewWeapon).aimDownSight && ps.FWeaponPosFrac!=0 &&
            T6BgWeapons.GetOverlayReticle(WeaponDefs,ps.WeaponData)==0)
        {
            Span<float> weaponAxis=stackalloc float[9],viewAxis=stackalloc float[9],composed=stackalloc float[9];
            Span<float> result=stackalloc float[3];
            GscBuiltinsCommon.AnglesToAxis([weaponAngles.X,weaponAngles.Y,weaponAngles.Z],weaponAxis);
            GscBuiltinsCommon.AnglesToAxis([gun.X,gun.Y,gun.Z],viewAxis);
            for(int r=0;r<3;++r)for(int c=0;c<3;++c)
            {
                float x=weaponAxis[r*3]*viewAxis[c],y=viewAxis[3+c]*weaponAxis[r*3+1];
                composed[r*3+c]=(r==0 && c==0?x+y:y+x)+viewAxis[6+c]*weaponAxis[r*3+2];
            }
            GscBuiltinsCommon.AxisToAngles(composed,result);
            gun=new(result[0],result[1],result[2]);
        }
        mem.F32(CF(client,GL.gclient_t.fGunPitch))=gun.X;
        mem.F32(CF(client,GL.gclient_t.fGunYaw))=gun.Y;
    }
}
