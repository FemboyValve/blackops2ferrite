using T6.Content.Gsc;
using System.Numerics;
using System.Runtime.InteropServices;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Whole paired ZM0041e5a0..0041e66b (reconstructed dedicated0058f1b0).
    // Native damage only scales and dispatches. Authored CodeCallback_ActorDamage
    // owns health, points and the finish/death policy; do not apply them twice.
    internal void G_DamageActor(uint target, uint inflictor, uint attacker, float[]? direction, float[]? point,
        int damage, int flags, int mod, uint weapon, int hitLocation, int timeOffset, ushort boneIndex)
    {
        if (mem.U8(target + GE.takedamage) == 0 || damage <= 0) return;
        uint actor = mem.U32(target + GL.gentity_t.actor);
        if (mem.I32(actor + 0x1bc8) == 0) return;
        if ((weapon & 0xff) == 0xff)
            weapon = inflictor != 0 ? G_GetWeaponForEntity(inflictor)
                : attacker != 0 ? G_GetWeaponForEntity(attacker) : 0;
        if (mod != Mod.Melee)
            damage = ActorDamageScale(damage, G_GetWeaponHitLocationMultiplier(hitLocation, weapon));
        if (damage < 1) damage = 1;
        Scr_ActorDamage(target, inflictor, attacker, damage, flags, mod, weapon, point, direction,
            hitLocation, timeOffset, boneIndex);
    }

    // CRT00a7a8e2 initializes0439d248 from Windows processor feature10.
    // Query the same hardware owner; JIT intrinsic switches are not CPU facts.
    [DllImport("kernel32.dll", EntryPoint = "IsProcessorFeaturePresent")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool ActorDamageProcessorFeature(uint feature);
    static readonly bool actorDamageSse2 = OperatingSystem.IsWindows()
        ? ActorDamageProcessorFeature(10) : System.Runtime.Intrinsics.X86.Sse2.IsSupported;

    static int ActorDamageScale(int damage, float multiplier)
    {
        if (actorDamageSse2) return ActorDamageConvert((double)multiplier * damage, true);
        // x87 FIMUL retains the exact binary24 * integer product before FISTP.
        // Preserve that precision on hosts without the original SSE2 capability.
        uint bits = BitConverter.SingleToUInt32Bits(multiplier);
        int exponent = (int)((bits >> 23) & 255);
        if (exponent == 255) return 0; // int64 indefinite's low32
        BigInteger scaled = new BigInteger((bits & 0x7fffff) | (exponent == 0 ? 0u : 0x800000u)) * damage;
        if ((bits & 0x80000000) != 0) scaled = -scaled;
        int shift = exponent == 0 ? -149 : exponent - 150;
        scaled = shift >= 0 ? scaled << shift : scaled / (BigInteger.One << -shift);
        if (scaled < long.MinValue || scaled > long.MaxValue) return 0;
        return unchecked((int)(long)scaled);
    }

    // Whole CRT00a6eaf0 has distinct capability domains: CVTTSD2SI
    // int32 indefinite versus x87 int64 truncation with only EAX consumed.
    static int ActorDamageConvert(double value, bool sse2)
    {
        if (sse2) return value >= 2147483648d || value < -2147483648d || double.IsNaN(value)
            ? int.MinValue : unchecked((int)value);
        return value >= 9223372036854775808d || value < -9223372036854775808d || double.IsNaN(value)
            ? 0 : unchecked((int)(long)value);
    }

    // Whole paired ZM004a4c90..004a4dee (dedicated005efd80). All eleven
    // arguments preserve null/undefined, original order and ushort bone index.
    // Use the mounted callback handle and actual VM thread ownership.
    void Scr_ActorDamage(uint self, uint inflictor, uint attacker, int damage, int flags, int mod, uint weapon,
        float[]? point, float[]? direction, int hitLocation, int timeOffset, ushort boneIndex)
    {
        GscVm.Scr_AddInt(inst, boneIndex);
        GscVm.Scr_AddInt(inst, timeOffset);
        GscVm.Scr_AddConstString(inst, hitLocConstNames_[hitLocation]);
        AddVectorOrUndefined(direction);
        AddVectorOrUndefined(point);
        AddString(T6BgWeaponsAttach.GetWeaponName(WeaponDefs, weapon));
        AddMeansOfDeath(mod);
        GscVm.Scr_AddInt(inst, flags);
        GscVm.Scr_AddInt(inst, damage);
        AddEntityOrUndefined(attacker);
        AddEntityOrUndefined(inflictor);
        Scripts.ExecEntThreadAndFree(this, mem.I32(self + GE.s_number), g_scr_data.gametype_actordamage, 11);
    }
}
