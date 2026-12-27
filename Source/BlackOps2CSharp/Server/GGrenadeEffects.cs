using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // g_combat_mp.cpp G_FlashbangBlast; source_part52.cpp FlashbangBlastEnt.
    // The script consumes the flashbang notify and applies the actual shellshock/view effects.
    internal void G_FlashbangBlast(Vector3 origin, float radius, float innerRadius, uint owner, int team, uint weapon)
    {
        innerRadius = Math.Max(innerRadius, 1f); radius = Math.Max(radius, innerRadius);
        float extent = radius * BitConverter.Int32BitsToSingle(0x3fb504f3);
        foreach (int number in SV_AreaEntities([origin.X - extent, origin.Y - extent, origin.Z - extent],
            [origin.X + extent, origin.Y + extent, origin.Z + extent], -1))
        {
            uint ent = T6GameMemory.Ent(number), client = mem.U32(ent + GE.client);
            if (client == 0)
            {
                if (mem.U16(ent + GE.s_eType) == 0xe)
                    throw Trap(0x00590790, "FlashbangBlastEnt: remote vehicle occupant view is not ported.");
                continue;
            }
            if (mem.U8(ent + GE.takedamage) == 0) continue;
            Vector3 difference = EntOrigin(ent) - origin;
            float distance = MathF.Sqrt(difference.Y * difference.Y + difference.X * difference.X + difference.Z * difference.Z);
            if (distance > radius) continue;
            var ps = LoadPlayerState(ent);
            Vector3 eye = ps.Origin; eye.Z += ps.ViewHeightCurrent;
            int hit = -1;
            if (!SV_SightTracePoint(ref hit, [eye.X, eye.Y, eye.Z], [origin.X, origin.Y, origin.Z],
                new SightContext(0x807823, number, EntityNone, StaticModels: false, Locational: false))) continue;
            float strength = distance > innerRadius ? 1f - (distance - innerRadius) / (radius - innerRadius) : 1f;
            T6View.AngleVectors(new(ps.ViewanglesPitch, ps.ViewanglesYaw, 0), out Vector3 direction, out _, out _);
            difference = origin - eye;
            float length = difference.Y * difference.Y + difference.X * difference.X + difference.Z * difference.Z;
            float inverse = BitConverter.Int32BitsToSingle(0x5f3759df - (BitConverter.SingleToInt32Bits(length) >> 1));
            inverse = (1.5f - length * .5f * inverse * inverse) * inverse;
            float facing = (direction.Y * difference.Y * inverse + direction.X * difference.X * inverse + direction.Z * difference.Z * inverse + 1f) * .5f;
            Scr_AddTeam(team);
            AddEntityOrUndefined(owner);
            GscVm.Scr_AddFloat(inst, facing);
            GscVm.Scr_AddFloat(inst, strength);
            GscVm.Scr_NotifyNum(inst, number, 0, scr_const["flashbang"], 4);
        }
    }

    // g_combat_mp.cpp 00590d40: the sensor event is delivered to the grenade owner's client.
    internal void G_SensorGrenadeDetonate(uint grenade, uint owner)
    {
        if (owner == 0 || mem.I32(owner + GE.s_number) is 0x3ff or 0x3fe || mem.U32(owner + GE.client) == 0) return;
        int clientNum = mem.I32(mem.U32(owner + GE.client) + GL.playerState_s.clientNum);
        Vector3 origin = EntOrigin(grenade);
        uint temp = G_TempEntity([origin.X, origin.Y, origin.Z], 0x4e); // eType 99 = ET_EVENTS + 78
        mem.U32(temp + GL.entityState_s.weapon) = mem.U32(grenade + GL.entityState_s.weapon);
        mem.U8(temp + GL.entityState_s.un1) = 0;
        mem.U8(temp + GL.entityState_s.clientNum) = (byte)clientNum;
        mem.U32(temp + GE.r_contents) = mem.U32(grenade + GE.r_contents);
        mem.I32(temp + GL.entityState_s.clientMask) = -1;
        uint word = temp + GL.entityState_s.clientMask + (uint)(clientNum >> 5) * 4;
        mem.U32(word) &= ~(1u << (clientNum & 31));
    }

    // g_combat_mp.cpp G_ShieldNotifyAndDamage: shield hits bypass normal damage rejection and notify the script callback.
    void G_ShieldNotifyAndDamage(uint target, uint inflictor, uint attacker, float[]? direction, float[]? point,
        int damage, int flags, int mod, uint weapon, int timeOffset)
    {
        if ((weapon & 0xff) is 0 or 0xff)
            weapon = inflictor != 0 ? G_GetWeaponForEntity(inflictor) : attacker != 0 ? G_GetWeaponForEntity(attacker) : weapon;
        Scr_PlayerDamage(target, inflictor, attacker, damage, flags, mod, weapon, point, direction, HitLocShield, timeOffset, 0);
    }
}
