using System.Numerics;

namespace T6.Game;

/// <summary>weaponState_t retained fields. Both game and cgame preserve these between invocations.</summary>
internal sealed class T6WeaponMotionState
{
    internal float LastIdleFactor;
    internal Vector3 BaseAngles, BaseOrigin, RecoilAngles, RecoilSpeed;
    internal Vector3 SwayAngles, SwayOrigin, SwayViewAngles, BobAngles, DamageKickAngles;
    internal int DamageTime, Time, ShellShockStart, ShellShockDuration, ShellShockFadeTime;
    internal float DamagePitch, DamageRoll, Seconds, Xyspeed;
    internal bool IsServer;
}

internal sealed partial class T6WeaponMotionDvars
{
    internal required T6ViewDvars View;
    internal bool DisableWeaponsOnVehicle, UseClientDamageKick, DelayDamageKickForPing;
    internal float SprintRecoveryMultiplier;
}

/// <summary>Shared source BG weapon movement. No component, rendering, or server-memory ownership.</summary>
internal static class T6WeaponMotion
{
    static Vector3 ViewAngles(T6PlayerState ps) => new(ps.ViewanglesPitch,ps.ViewanglesYaw,ps.ViewanglesRoll);
    static float Lerp(float a,float b,float f) => (b-a)*f+a;
    static Vector3 Lerp(Vector3 a,Vector3 b,float f) => new(Lerp(a.X,b.X,f),Lerp(a.Y,b.Y,f),Lerp(a.Z,b.Z,f));
    static void AddScaled(ref Vector3 value,Vector3 add,float f) =>
        value = new(add.X*f+value.X,add.Y*f+value.Y,add.Z*f+value.Z);
    static float Normalize(float angle)
    {
        float turns=angle*(1f/360f);
        return (turns-MathF.Floor(turns+0.5f))*360f;
    }
    static float TrackAngle(float target,float current,float rate,float dt) =>
        current+T6PmWeapon.DiffTrack(Normalize(target-current),0,rate,dt);

    internal static Vector3 ViewMovement(IT6WeaponDefs defs,T6PlayerState ps,T6WeaponMotionState s,
        T6ViewDvars d,int milliseconds)
    {
        Vector3 angles=default;
        if(s.DamageTime!=0)
        {
            float f=ps.FWeaponPosFrac,scale=1-f*0.5f;
            if(f!=0 && T6BgWeapons.GetOverlayReticle(defs,ps.WeaponData)!=0)scale=(f*0.5f+1)*scale;
            float elapsed=unchecked(s.Time-s.DamageTime);
            double envelope;
            if(100>elapsed)
            {float x=elapsed*0.01f;envelope=(double)x*(2-Math.Abs((double)x));}
            else
            {
                float fade=1-(elapsed-100)*0.0025f;
                if(fade>0){float x=1-fade;envelope=1-(double)x*(2-Math.Abs((double)x));}
                else envelope=0;
            }
            double amount=envelope*scale;
            angles.X=(float)((double)s.DamagePitch*amount);
            angles.Z=(float)(amount*s.DamageRoll);
        }
        uint weapon=T6BgWeaponsPs.GetViewmodelWeapon(defs,ps);
        var definition=T6ViewWeaponDef.FromDefs(defs,weapon);
        var cg=new T6CgView{Frametime=milliseconds,FLastIdleFactor=s.LastIdleFactor,Xyspeed=s.Xyspeed};
        T6View.CalculateScopedIdleAngles(cg,ps,definition,d,ref angles);
        T6View.CalculateScopedBobAngles(ps,s.Xyspeed,definition,T6ViewWeaponDef.FromDefs(defs,ps.WeaponData),d,ref angles);
        T6View.CalculateAdsViewBob(ps,s.Xyspeed,definition.AdsViewBobMult,d,ref angles);
        return angles;
    }

    internal static Vector3 Calculate(IT6WeaponDefs defs,T6PlayerState ps,T6WeaponMotionState state,
        T6WeaponMotionDvars d, Func<T6PlayerState,bool> mantleEquipped,Func<T6PlayerState,float> mantleFraction)
    {
        uint weapon=T6BgWeaponsPs.GetViewmodelWeapon(defs,ps);
        T6WeaponDef def=defs.Def(weapon);
        Base(defs,weapon,ps,state,d,mantleEquipped,mantleFraction);
        Sway(defs,weapon,ps,state);
        // Client006456e3: BG_WeaponAimDownSight gates integration, including hip
        // firing of ADS-capable guns; a non-ADS definition preserves recoil history.
        if(def.aimDownSight)
        {
            var recoil=new Vector2(state.RecoilAngles.X,state.RecoilAngles.Y);
            var speed=new Vector2(state.RecoilSpeed.X,state.RecoilSpeed.Y);
            T6WeaponRecoil.StepGun(def,ps.FWeaponPosFrac,ref recoil,ref speed,state.Seconds);
            state.RecoilAngles.X=recoil.X;state.RecoilAngles.Y=recoil.Y;
            state.RecoilSpeed.X=speed.X;state.RecoilSpeed.Y=speed.Y;
        }
        Bob(defs,weapon,ps,state,d.View);
        return Angles(defs,weapon,ps,state,d);
    }

    // Client00957b40, helpers00957700/009577f0/00957550/00957a10.
    internal static void Base(IT6WeaponDefs defs,uint weapon,T6PlayerState ps,T6WeaponMotionState s,
        T6WeaponMotionDvars d,Func<T6PlayerState,bool> mantleEquipped,Func<T6PlayerState,float> mantleFraction)
    {
        var def=defs.Def(weapon);
        Vector3 pos=default,angles=default;
        bool prone=(ps.EFlags&8)!=0,crouch=(ps.EFlags&4)!=0;
        bool offhand=ps.Weaponstate is 0x13 or 0x14 or 0x15;
        if(prone||crouch)
        {
            if(!offhand)pos+=crouch?def.vDuckedOfs:def.vProneOfs;
            if(def.aimDownSight)angles.X=def.fAdsAimPitch*ps.FWeaponPosFrac+angles.X;
        }
        float min=prone?def.fProneMoveMinSpeed:crouch?def.fDuckedMoveMinSpeed:def.fStandMoveMinSpeed;
        if(s.Xyspeed>min && ps.Speed>min && (ps.PmFlags&8)==0 && ps.Weaponstate!=11 && ps.WeaponstateLeft!=11)
        {
            Vector3 move=def.vStandMove,rotation=def.vStandRot,strafe=def.vStrafeRot;
            foreach(var attachment in T6BgWeapons.Attachments(defs,weapon))
            {
                if(attachment is null)break;
                var baseline=defs.DefaultAttachment;
                if(attachment.standMoveF!=baseline.standMoveF)move.X=attachment.standMoveF;
                if(attachment.vStandRot.X!=baseline.vStandRot.X)rotation.X=attachment.vStandRot.X;
                if(attachment.vStandRot.Z!=baseline.vStandRot.Z)rotation.Z=attachment.vStandRot.Z;
                if(attachment.strafeRotR!=baseline.strafeRotR)strafe.Z=attachment.strafeRotR;
            }
            if(prone && (ps.PmFlags&T6PmFlags.Dive)==0){move=def.vProneMove;rotation=def.vProneRot;}
            else if(crouch){move=def.vDuckedMove;rotation=def.vDuckedRot;}
            float fraction=(s.Xyspeed-min)/(ps.Speed-min);
            if(fraction-1>=0)fraction=1;
            float hip=1-ps.FWeaponPosFrac;
            AddScaled(ref pos,move,fraction);
            AddScaled(ref angles,rotation,hip*fraction);
            T6View.AngleVectors(ViewAngles(ps),out _,out var right,out _);
            // The source uses horizontal velocity and the full pitch/yaw/roll right basis.
            float lateral=(ps.Velocity.Y*right.Y+ps.Velocity.X*right.X)*fraction/s.Xyspeed;
            AddScaled(ref pos,def.vStrafeMove,lateral);
            AddScaled(ref angles,strafe,lateral*hip);
        }
        Vector3 offset=default,rot=default;
        float weight=0;
        if((ps.EFlags&0x4000)!=0 && !d.DisableWeaponsOnVehicle)
        {offset=def.vRideOfs;rot=def.vRideRot;weight=1;}
        else if(ps.Weaponstate is >=0x24 and <=0x26)
        {
            offset=def.vSprintOfs;rot=def.vSprintRot;
            weight=ps.Weaponstate==0x26 && def.sprintOutTime!=0?(float)ps.WeaponTime/def.sprintOutTime:
                ps.Weaponstate==0x24 && def.sprintInTime!=0?1-(float)ps.WeaponTime/def.sprintInTime:1;
            if(ps.Weaponstate==0x26 && d.SprintRecoveryMultiplier!=0 &&
                ((ps.Perks1&(1u<<25))!=0 || T6BgWeaponsSpread.WeaponHasPerk(defs,weapon,0x39)))
                weight*=d.SprintRecoveryMultiplier;
        }
        else if(ps.Weaponstate is >=0x31 and <=0x33)
        {
            offset=def.vDtpOfs;rot=def.vDtpRot;
            weight=ps.Weaponstate==0x33 && def.dtpOutTime!=0?(float)ps.WeaponTime/def.dtpOutTime:
                ps.Weaponstate==0x31 && def.dtpInTime!=0?1-(float)ps.WeaponTime/def.dtpInTime:1;
        }
        else if(ps.Weaponstate==0x34)
        {offset=def.vSlideOfs;rot=def.vSlideRot;weight=def.slideInTime!=0?1-(float)ps.WeaponTime/def.slideInTime:1;}
        else if(mantleEquipped(ps))
        {offset=def.vMantleOfs;rot=def.vMantleRot;weight=mantleFraction(ps);}
        if(weight>0){AddScaled(ref pos,offset,weight);AddScaled(ref angles,rot,weight);}
        float positionRate=(prone?def.fPosProneMoveRate:def.fPosMoveRate)*s.Seconds;
        float angleRate=(prone?def.fPosProneRotRate:def.fPosRotRate)*s.Seconds;
        if(1-positionRate<0)positionRate=1;
        if(1-angleRate<0)angleRate=1;
        s.BaseOrigin=Lerp(s.BaseOrigin,pos,positionRate);
        s.BaseAngles=Lerp(s.BaseAngles,angles,angleRate);
    }

    readonly record struct SwaySettings(float Max,float Rate,float Pitch,float Yaw,float Horizontal,float Vertical);
    static SwaySettings Settings(IT6WeaponDefs defs,uint weapon,bool ads)
    {
        foreach(var a in T6BgWeapons.Attachments(defs,weapon))
        {
            if(a is null)break;
            if(ads?a.adsSwayOverride:a.swayOverride)
                return ads?new(a.adsSwayMaxAngle,a.adsSwayLerpSpeed,a.adsSwayPitchScale,a.adsSwayYawScale,a.fAdsSwayHorizScale,a.fAdsSwayVertScale):
                    new(a.swayMaxAngle,a.swayLerpSpeed,a.swayPitchScale,a.swayYawScale,a.swayHorizScale,a.swayVertScale);
        }
        var def=defs.Def(weapon);var variant=defs.Variant(weapon);
        return ads?new(def.adsSwayMaxAngle,def.adsSwayLerpSpeed,def.adsSwayPitchScale,def.adsSwayYawScale,variant.fAdsSwayHorizScale,variant.fAdsSwayVertScale):
            new(def.swayMaxAngle,def.swayLerpSpeed,def.swayPitchScale,def.swayYawScale,def.swayHorizScale,def.swayVertScale);
    }
    static float Blend(float hip,float ads,float f)=>(1-f)*hip+f*ads;
    // Client00957c80. History is always the source retained image; no first-frame reseed.
    internal static void Sway(IT6WeaponDefs defs,uint weapon,T6PlayerState ps,T6WeaponMotionState s)
    {
        if(s.Seconds==0)return;
        var def=defs.Def(weapon);
        if(def.aimDownSight && ps.FWeaponPosFrac>0 && T6BgWeapons.GetOverlayReticle(defs,weapon)!=0)
        {s.SwayViewAngles=ViewAngles(ps);return;}
        var settings=Settings(defs,weapon,false);
        if(def.aimDownSight)
        {
            var ads=Settings(defs,weapon,true);float f=ps.FWeaponPosFrac;
            settings=new(Blend(settings.Max,ads.Max,f),Blend(settings.Rate,ads.Rate,f),
                Blend(settings.Pitch,ads.Pitch,f),Blend(settings.Yaw,ads.Yaw,f),
                Blend(settings.Horizontal,ads.Horizontal,f),Blend(settings.Vertical,ads.Vertical,f));
        }
        int remaining=unchecked(s.ShellShockDuration-s.Time+s.ShellShockStart);
        float shock=1;
        if(remaining>0)
        {
            float f=remaining<s.ShellShockFadeTime?(float)remaining/s.ShellShockFadeTime:1;
            shock=(def.swayShellShockScale-1)*(3-f*2)*f*f+1;
        }
        float pitchScale=shock*settings.Pitch,yawScale=shock*settings.Yaw;
        float horizontal=shock*settings.Horizontal,vertical=shock*settings.Vertical;
        float inverse=1/(s.Seconds*60);
        float pitch=Normalize(ps.ViewanglesPitch-s.SwayViewAngles.X)*inverse;
        float yaw=Normalize(ps.ViewanglesYaw-s.SwayViewAngles.Y)*inverse;
        float negative=-settings.Max;
        if(pitch-settings.Max>=0)pitch=settings.Max;
        if(negative-pitch>=0)pitch=negative;
        if(yaw-settings.Max>=0)yaw=settings.Max;
        if(negative-yaw>=0)yaw=negative;
        s.SwayOrigin.Y=T6PmWeapon.DiffTrack(yaw*horizontal,s.SwayOrigin.Y,settings.Rate,s.Seconds);
        s.SwayOrigin.Z=T6PmWeapon.DiffTrack(pitch*vertical,s.SwayOrigin.Z,settings.Rate,s.Seconds);
        s.SwayAngles.X=TrackAngle(pitch*pitchScale,s.SwayAngles.X,settings.Rate,s.Seconds);
        s.SwayAngles.Y=TrackAngle(yaw*yawScale,s.SwayAngles.Y,settings.Rate,s.Seconds);
        s.SwayViewAngles=ViewAngles(ps);
    }

    internal static void Bob(IT6WeaponDefs defs,uint weapon,T6PlayerState ps,T6WeaponMotionState s,T6ViewDvars d)
    {
        var viewDef=T6ViewWeaponDef.FromDefs(defs,weapon);
        var bobDef=T6ViewWeaponDef.FromDefs(defs,ps.WeaponData);
        float cycle=(float)T6View.BgGetBobCycle(ps);
        cycle=(float)((double)d.BgWeaponBobLag*(float)Math.PI+cycle+(float)(2*Math.PI));
        float speed=s.Xyspeed*(viewDef.LaserSight?d.BgWeaponBobAmplitudeBaseLaser:0.16f);
        float pitch=(float)-T6View.WeaponVerticalBobFactor(ps,cycle,speed,bobDef,d);
        float yaw=(float)-T6View.WeaponHorizontalBobFactor(ps,cycle,speed,bobDef,d);
        float rollCycle=cycle-BitConverter.UInt32BitsToSingle(0x3ef1463b);
        float roll=(float)T6View.WeaponHorizontalBobFactor(ps,rollCycle,
            (viewDef.LaserSight?d.BgWeaponBobAmplitudeRollLaser:d.BgWeaponBobAmplitudeRoll)*speed,bobDef,d);
        if(-roll<0)roll=0;
        s.BobAngles=new(pitch,yaw,roll);
        if(ps.FWeaponPosFrac>0)
        {float scale=1-(1-defs.Def(weapon).fAdsBobFactor)*ps.FWeaponPosFrac;s.BobAngles*=scale;}
    }

    // Client00958540 and lean helper00957300. Optional BG origin output; the
    // server requests no origin, while cgame uses the complete local placement.
    internal static Vector3 Origin(T6PlayerState ps,T6WeaponMotionState s)
    {
        float fraction=1-ps.FWeaponPosFrac*2;
        Vector3 origin=fraction>0?s.BaseOrigin*fraction:default;
        origin.Y-=s.SwayOrigin.Y;origin.Z=s.SwayOrigin.Z+origin.Z;
        if(ps.Leanf!=0 && ps.FWeaponPosFrac<1)
        {
            float diminished=(float)((double)ps.Leanf*(2-Math.Abs((double)ps.Leanf)));
            float leanRoll=0-diminished*2;
            float distance=(1-ps.FWeaponPosFrac)*diminished*1.6f;
            T6View.AngleVectors(new(0,0,leanRoll),out _,out var right,out _);
            AddScaled(ref origin,right,distance);
        }
        Span<float> axis=stackalloc float[9];
        T6.Content.Gsc.GscBuiltinsCommon.AnglesToAxis([s.BobAngles.X,s.BobAngles.Y,s.BobAngles.Z],axis);
        return new((axis[3]*origin.Y+axis[0]*origin.X)+axis[6]*origin.Z,
            (axis[4]*origin.Y+axis[1]*origin.X)+axis[7]*origin.Z,
            (axis[5]*origin.Y+axis[2]*origin.X)+axis[8]*origin.Z);
    }

    internal static Vector3 Angles(IT6WeaponDefs defs,uint weapon,T6PlayerState ps,T6WeaponMotionState s,T6WeaponMotionDvars d)
    {
        Vector3 angles=default;
        float baseScale=1-ps.FWeaponPosFrac*2;
        if(baseScale>0)angles=s.BaseAngles*baseScale;
        angles.X=Normalize(angles.X-s.SwayAngles.X);
        angles.Y=Normalize(angles.Y-s.SwayAngles.Y);
        if(ps.Leanf!=0)angles.Z-=(2-MathF.Abs(ps.Leanf))*ps.Leanf*2;
        angles=s.RecoilAngles+angles;
        float bobScale=T6BgWeapons.GetOverlayReticle(defs,weapon)==0?1:1-ps.FWeaponPosFrac;
        AddScaled(ref angles,s.BobAngles,bobScale);
        Idle(defs,weapon,ps,s,ref angles);
        Damage(defs,weapon,ps,s,d,ref angles);
        return angles;
    }
    internal static void Idle(IT6WeaponDefs defs,uint weapon,T6PlayerState ps,T6WeaponMotionState s,ref Vector3 angles)
    {
        var def=defs.Def(weapon);
        var view=T6ViewWeaponDef.FromDefs(defs,weapon);
        float amount=view.HipIdleAmount;
        if(def.aimDownSight)amount=((float)view.AdsIdleAmount-amount)*ps.FWeaponPosFrac+amount;
        float target=(ps.EFlags&8)!=0?def.fIdleProneFactor:(ps.EFlags&4)!=0?def.fIdleCrouchFactor:1;
        float prior=s.LastIdleFactor;
        if(target!=prior)
        {
            float step=s.Seconds*0.5f;
            float next=target<=prior?prior-step:step+prior;
            s.LastIdleFactor=next;
            if(!(target<=prior?target<next:next<target) && next!=target)s.LastIdleFactor=target;
        }
        float scale=s.LastIdleFactor*amount;
        if(T6BgWeapons.GetOverlayReticle(defs,weapon)!=0)scale=(1-ps.FWeaponPosFrac)*scale;
        angles.Z=MathF.Sin(ps.WeaponIdleTime*0.0005f)*scale*0.01f+angles.Z;
        angles.Y=MathF.Sin(ps.WeaponIdleTime*0.0007f)*scale*0.01f+angles.Y;
        angles.X=MathF.Sin(ps.WeaponIdleTime*0.001f)*scale*0.01f+angles.X;
    }
    internal static void Damage(IT6WeaponDefs defs,uint weapon,T6PlayerState ps,T6WeaponMotionState s,
        T6WeaponMotionDvars d,ref Vector3 angles)
    {
        if(d.UseClientDamageKick && s.IsServer){angles+=s.DamageKickAngles;return;}
        if(s.DamageTime==0)return;
        float scale=(ps.FWeaponPosFrac+1)*0.5f;
        float rise=scale*100,fall=scale*400;
        if(ps.FWeaponPosFrac!=0 && T6BgWeapons.GetOverlayReticle(defs,weapon)!=0)
            scale=(1-ps.FWeaponPosFrac*0.75f)*scale;
        float elapsed=unchecked(s.Time-s.DamageTime);
        if(d.DelayDamageKickForPing && elapsed<0)return;
        double envelope;
        if(rise<=elapsed)
        {
            float fade=1-(elapsed-rise)/fall;
            float x=1-fade;
            envelope=fade<=0?0:1-(double)x*(2-Math.Abs((double)x));
        }
        else{float f=elapsed/rise;envelope=(double)f*(2-Math.Abs((double)f));}
        double amount=envelope*scale;
        float roll=s.DamageRoll*(float)amount;
        s.DamageKickAngles=new((float)(amount*s.DamagePitch*0.5f),-roll,roll*0.5f);
        angles+=s.DamageKickAngles;
    }
}
