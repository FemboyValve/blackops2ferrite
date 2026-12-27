using System.Numerics;
using T6.Content.LuiCod;

namespace T6.Game;

internal static class T6ClientCameraKick
{
    // CG_KickAngles007d58d0 owns retained cg_t kickAVel/kickAngles. Clock is
    // integer milliseconds; each source substep is at most five milliseconds.
    internal static void Step(IT6WeaponDefs defs,T6PlayerState ps,T6CgView cg,Dvars dvars)
    {
        uint weapon=T6BgWeaponsPs.GetViewmodelWeapon(defs,ps);
        var variant=defs.Variant(weapon);var def=defs.Def(weapon);
        float Center()
        {
            if((weapon&255)==0)return 2400f;
            float Ads()
            {
                float scale=1;
                foreach(var attachment in T6BgWeapons.Attachments(defs,weapon))
                {if(attachment is null)break;scale*=attachment.fAdsViewKickCenterSpeedScale;}
                return (float)((double)variant.fAdsViewKickCenterSpeed*scale);
            }
            float Charge()
            {
                float ads=Ads();
                float min=Dvars.Dvar_GetFloat(dvars.Dvar_FindVar("bg_chargeShotMinCenterSpeed"));
                float reduction=Dvars.Dvar_GetFloat(dvars.Dvar_FindVar("bg_chargeShotCenterSpeedReductionPerBullet"));
                double candidate=(double)ads-(double)ps.ChargeShotLevel*ads*reduction;
                float result=min-candidate>=0?min:(float)candidate;
                return ps.ChargeShotLevel<=1?ads:result;
            }
            if(ps.FWeaponPosFrac>.5f)
            {
                float center=T6BgWeapons.GetFireType(defs,weapon)==8?Charge():Ads();
                return T6Prone.EffectiveStance(ps.ViewHeightTarget,ps.Waterlevel) switch
                {1=>center*def.fAdsViewKickCenterProneScale,2=>center*def.fAdsViewKickCenterDuckedScale,_=>center};
            }
            if(T6BgWeapons.IsDualWield(defs,weapon))
            {
                var dual=defs.Variant(T6BgWeapons.GetDualWieldWeapon(defs,weapon));
                bool left=ps.WeaponstateLeft is 6 or 0x28,right=ps.Weaponstate is 6 or 0x28;
                return left&&right?variant.fHipViewKickCenterSpeed+dual.fHipViewKickCenterSpeed:
                    left?dual.fHipViewKickCenterSpeed:variant.fHipViewKickCenterSpeed;
            }
            return T6BgWeapons.GetFireType(defs,weapon)==8?Charge():variant.fAdsViewKickCenterSpeed;
        }
        for(int remaining=cg.Frametime;remaining>0;remaining-=5)
        {
            float dt=Math.Min(remaining,5)*.001f;
            void Axis(ref float angle,ref float velocity)
            {
                if(velocity==0 && angle==0)return;
                if(angle!=0)velocity+=(angle>0?-1f:1f)*Center()*dt;
                float move=velocity*dt;
                if(angle*move<0)move*=.06f;
                if((angle+move)*angle<0)angle=0;
                else angle+=move;
                if(angle==0 || MathF.Abs(angle)>10)
                {angle=angle>0?MathF.Min(angle,10):MathF.Max(angle,-10);velocity=0;}
            }
            Axis(ref cg.CameraKickAngles.X,ref cg.CameraKickVelocity.X);
            Axis(ref cg.CameraKickAngles.Y,ref cg.CameraKickVelocity.Y);
            Axis(ref cg.CameraKickAngles.Z,ref cg.CameraKickVelocity.Z);
        }
    }
}
