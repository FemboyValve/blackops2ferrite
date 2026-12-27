namespace T6.Game;

internal static partial class T6ClientWeaponMotion
{
    // CL_CreateCmd007e7f15..58: X/Y cgame outputs become the X/Z server inputs.
    internal static void PackDamageKick(T6CgView cg,T6UserCmd cmd,bool enabled)
    {
        if(!enabled)return;
        const float scale=182.04444885253906f;
        cmd.DamageKickPitch=unchecked((short)T6PmoveMath.Cvttss2si(cg.DamageKickAngles.X*scale));
        cmd.DamageKickRoll=unchecked((short)T6PmoveMath.Cvttss2si(cg.DamageKickAngles.Y*scale));
    }
}
