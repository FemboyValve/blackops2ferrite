using System.Numerics;
using T6.Content.Hks;
using T6.Content.LuiCod;

namespace T6.Game;

internal static class T6ClientDamageFeedback
{
    // Complete paired CG_DamageFeedback007b7280. Random/health are the actual
    // shared CRT and registered source-menu owners, supplied by the caller.
    internal static void Update(IT6WeaponDefs defs,T6CgView cg,T6PlayerState ps,
        int snapshotServerTime,int yaw,int pitch,int damage,Dvars dvars,Func<int> rand,Action showHealth)
    {
        float F(string n)=>Dvars.Dvar_GetFloat(dvars.Dvar_FindVar(n));
        float kick=(float)((double)damage*F("bg_viewKickScale"));
        cg.VDmgFlash=kick;
        bool perk=(ps.Perks0&32)!=0 || T6BgWeaponsSpread.WeaponHasPerk(defs,T6BgWeaponsPs.GetViewmodelWeapon(defs,ps),5);
        if(perk)kick=(float)((double)kick*F("perk_damageKickReduction"));
        float min=F("bg_viewKickMin"),max=F("bg_viewKickMax");
        if(min>kick)kick=min;else if(kick>max)kick=max;
        if(yaw==255 && pitch==255){cg.VDmgRoll=0;cg.VDmgPitch=-kick;}
        else
        {
            const float byteScale=0.003921568859368563f;
            Vector3 angles=new(pitch*byteScale*360f,yaw*byteScale*360f,0);
            T6View.AngleVectors(angles,out Vector3 dir,out _,out _);
            if(yaw!=0 || pitch!=0)
            {
                var right=cg.RefdefAxis1;var forward=cg.RefdefAxis0;
                cg.VDmgRoll=-((right.Y*dir.Y+dir.X*right.X+right.Z*dir.Z)*kick);
                cg.VDmgPitch=(forward.Y*dir.Y+forward.X*dir.X+forward.Z*dir.Z)*kick;
            }
            int oldest=0;
            for(int i=1;i<8;++i)if(cg.ViewDamage[i].Time<cg.ViewDamage[oldest].Time)oldest=i;
            ref var entry=ref cg.ViewDamage[oldest];entry.Time=snapshotServerTime;entry.Duration=2000;
            float randomized=(float)(((double)rand()*0.000030517578125-.5)*20.0+(double)angles.Y);
            entry.Yaw=T6Angles.Normalize360(randomized);
        }
        cg.VDmgTime=unchecked(cg.Time+500);
        cg.DamageTime=snapshotServerTime;
        showHealth();
    }

    internal static void Transition(IT6WeaponDefs? defs,T6CgView cg,T6PlayerState ps,int? snapshotServerTime)
    {
        if(ps.DamageEvent==cg.OldTrans.DamageEvent || ps.DamageCount==0)return;
        int time=snapshotServerTime ?? throw new InvalidOperationException("CG_DamageFeedback requires the actual current snapshot serverTime");
        var session=T6.Content.T6ContentPlugin.LiveSession ?? throw new InvalidOperationException("CG_DamageFeedback requires its active source client");
        var engine=session.Client.ClientEngine;
        var source=engine.cgArray ?? throw new InvalidOperationException("CG_DamageFeedback requires the actual HUD cgame owner");
        source.time=cg.Time;
        Update(defs ?? throw new InvalidOperationException("CG_DamageFeedback requires its actual weapon definitions"),cg,ps,time,ps.DamageYaw,ps.DamagePitch,ps.DamageCount,
            session.Client.ClientDvars,HksCrt.rand,()=>engine.MenuShowNotify(0,0));
    }
}
