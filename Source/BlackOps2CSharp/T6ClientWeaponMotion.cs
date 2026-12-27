using System.Buffers.Binary;
using System.Numerics;
using T6.Content.LuiCod;

namespace T6.Game;

internal static partial class T6ClientWeaponMotion
{
    // CG_BuildWeaponState007e0d60. The game owns these real cg_t histories;
    // renderer/model reconstruction does not seed or discard them.
    internal static T6WeaponMotionState Build(IT6WeaponDefs defs,T6CgView cg,T6PlayerState ps)
    {
        float seconds=cg.Frametime*0.001f;
        if(cg.ResetWeaponStateFlag)
        {
            seconds=1;
            cg.WeaponSwayViewAngles=new(ps.ViewanglesPitch,ps.ViewanglesYaw,ps.ViewanglesRoll);
            cg.ResetWeaponStateFlag=false;
        }
        var state=new T6WeaponMotionState
        {
            Seconds=seconds,Xyspeed=cg.Xyspeed,IsServer=false,
            Time=unchecked(cg.Time-ps.DeltaTime),DamageTime=cg.DamageTime==0?0:unchecked(cg.DamageTime-ps.DeltaTime),
            DamagePitch=cg.VDmgPitch,DamageRoll=cg.VDmgRoll,
            ShellShockStart=cg.ShellShockStart,ShellShockDuration=cg.ShellShockDuration,
            ShellShockFadeTime=cg.ShellShockParameters is { } parms?BinaryPrimitives.ReadInt32LittleEndian(parms.AsSpan(0x14)):3000,
            LastIdleFactor=cg.FLastIdleFactor,BaseAngles=cg.WeaponBaseAngles,BaseOrigin=cg.WeaponBaseOrigin,
            RecoilAngles=cg.WeaponRecoilAngles,RecoilSpeed=cg.WeaponRecoilSpeed,
            SwayAngles=cg.WeaponSwayAngles,SwayOrigin=cg.WeaponSwayOrigin,SwayViewAngles=cg.WeaponSwayViewAngles,
        };
        if(ps.FWeaponPosFrac==0)
        {
            T6PmWeapon.IncrementWeaponMovementIdleTime(defs,ps,cg.Frametime*0.001f,ref cg.WeaponIdleTime);
            ps.WeaponIdleTime=cg.WeaponIdleTime;
        }
        return state;
    }
    // CG_SaveWeaponState007e0f70; includes damage output, unlike server save.
    internal static void Save(T6CgView cg,T6WeaponMotionState state)
    {
        cg.WeaponRecoilAngles=state.RecoilAngles;cg.WeaponRecoilSpeed=state.RecoilSpeed;
        cg.WeaponSwayAngles=state.SwayAngles;cg.WeaponSwayOrigin=state.SwayOrigin;cg.WeaponSwayViewAngles=state.SwayViewAngles;
        cg.DamageKickAngles=state.DamageKickAngles;cg.FLastIdleFactor=state.LastIdleFactor;
        cg.WeaponBaseAngles=state.BaseAngles;cg.WeaponBaseOrigin=state.BaseOrigin;
    }
    // CG_DrawActiveFrame selects actual latest source shock input; prediction
    // preserves these snapshot fields unchanged through every command replay.
    internal static void ShellShock(T6CgView cg,T6PlayerState ps,LuiCodEngine engine)
    {
        if((uint)ps.ShellshockIndex>=16)throw new InvalidDataException("source shellshock index outside bg_shellshockParms[16]");
        cg.ShellShockParameters=engine.ShellShockParameters[ps.ShellshockIndex];
        if(ps.ShellshockIndex!=0)
        {cg.ShellShockStart=ps.ShellshockTime;cg.ShellShockDuration=ps.ShellshockDuration;}
        else
        {
            var source=engine.cgArray ?? throw new InvalidOperationException("source cgame shellshock owner is unavailable");
            cg.ShellShockStart=source.TestShockTime;cg.ShellShockDuration=source.TestShockDuration;
        }
    }
}
