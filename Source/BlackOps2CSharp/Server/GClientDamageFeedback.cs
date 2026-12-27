using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Source SV_GetClientPing005001f0. The actual acknowledged-frame latency
    // producer must supply this owner before the optional delay path is active.
    internal Func<int,int>? ClientPingSource;

    void RegisterFakeDamageFromMethod()
    {
        Method(0x00824d80, (g, e) => g.PlayerCmd_FakeDamageFrom(e));                            // t6zm 008236a0
    }

    // ===== t6zm 008236a0: PlayerCmd_FakeDamageFrom(direction) (t6mp 00583190) =====
    // The damage kick of P_DamageFeedback without health or blood: the kick is bg_viewKickScale * 50 (c4930c), reduced
    // by perk_damageKickReduction with perk 5, clamped to bg_viewKickMin / bg_viewKickMax; the roll and pitch project the
    // client's existing damage_from on the view axes; the damage angles come from the normalized parameter.
    void PlayerCmd_FakeDamageFrom(scr_entref_t entref)
    {
        uint ent = 0;
        if (entref.classnum == 0)
        {
            ent = T6GameMemory.Ent(entref.entnum);
            if (mem.U32(ent + GE.client) == 0)
                GscVm.Scr_ObjectError(inst, T6Printf.Format("entity %i is not a player", entref.entnum));   // 008236d8 004e62d0
        }
        else GscVm.Scr_ObjectError(inst, "not an entity");                                      // 008236e9 004e62d0
        Span<float> v = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, v);                                                        // 008236fc 00584310
        float sum = v[0] * v[0] + v[1] * v[1];
        float length = MathF.Sqrt(sum + v[2] * v[2]);
        float reciprocal = 1f / (-length >= 0f ? 1f : length);
        Vector3 angles = T6Angles.VecToAngles(new(v[0] * reciprocal, v[1] * reciprocal, v[2] * reciprocal));   // 00823781 006d9c60
        uint client = mem.U32(ent + GE.client);
        float kick = (float)((double)DvarFloat("bg_viewKickScale") * 50.0);                     // 0082378d 005ff860, c4930c
        var ps = LoadPlayerState(ent);
        if (PlayerHasPerk(ps, 5))                                                               // 008237a4 perks bit 5, 005f00d0
            kick = (float)((double)DvarFloat("perk_damageKickReduction") * kick);
        float min = DvarFloat("bg_viewKickMin"), max = DvarFloat("bg_viewKickMax");
        // FCOMIP/JBE, then COMISS/JBE.
        if (!(kick >= min)) kick = min;
        else if (kick > max) kick = max;
        Span<float> axis = stackalloc float[9];
        GscBuiltinsCommon.AnglesToAxis([ps.ViewanglesPitch, ps.ViewanglesYaw, ps.ViewanglesRoll], axis);   // 0082383f 00429360
        uint from = CF(client, GL.gclient_t.damage_from);
        float fx = mem.F32(from), fy = mem.F32(from + 4), fz = mem.F32(from + 8);
        float roll = fy * axis[4] + fx * axis[3];
        mem.F32(CF(client, GL.gclient_t.v_dmg_roll)) = -((roll + fz * axis[5]) * kick);
        float pitch = fy * axis[1] + axis[0] * fx;
        mem.F32(CF(client, GL.gclient_t.v_dmg_pitch)) = (pitch + fz * axis[2]) * kick;
        const float turn = 0.0027777778450399637f;                                              // bcc8c0
        mem.I32(client + GL.playerState_s.damagePitch) = T6PmoveMath.Cvttss2si(angles.X * turn * 256f);
        mem.I32(client + GL.playerState_s.damageYaw) = T6PmoveMath.Cvttss2si(angles.Y * turn * 256f);
        ++mem.I32(client + GL.playerState_s.damageEvent);
        mem.I32(CF(client, GL.gclient_t.damageTime)) = unchecked(level_time - 20);
        mem.I32(client + GL.playerState_s.damageCount) = 50;
    }

    // Complete paired P_DamageFeedback006012f0 (server00569100).
    internal void P_DamageFeedback(uint ent)
    {
        uint client=mem.U32(ent+GE.client);
        if(mem.I32(client+GL.playerState_s.pm_type)>=10)return;
        uint time=CF(client,GL.gclient_t.damageTime),blood=CF(client,GL.gclient_t.damage_blood);
        if(unchecked(level_time-mem.I32(time))>500)mem.I32(client+GL.playerState_s.damageCount)=0;
        int amount=mem.I32(blood),maxHealth=mem.I32(client+GC.sess_maxHealth);
        if(amount<=0 || maxHealth<=0)return;
        int count=unchecked(amount*100)/maxHealth;
        if(count>127)count=127;
        float spread=mem.F32(client+GL.playerState_s.aimSpreadScale)+count;
        mem.F32(client+GL.playerState_s.aimSpreadScale)=spread>255?255:spread;
        float kick=(float)((double)DvarFloat("bg_viewKickScale")*count);
        var ps=LoadPlayerState(ent);
        if(PlayerHasPerk(ps,5))kick=(float)((double)kick*DvarFloat("perk_damageKickReduction"));
        float min=DvarFloat("bg_viewKickMin"),max=DvarFloat("bg_viewKickMax");
        if(min>kick)kick=min;else if(kick>max)kick=max;
        uint world=CF(client,GL.gclient_t.damage_fromWorld);
        if(mem.I32(world)!=0)
        {
            mem.F32(CF(client,GL.gclient_t.v_dmg_roll))=0;
            mem.F32(CF(client,GL.gclient_t.v_dmg_pitch))=-kick;
            mem.I32(client+GL.playerState_s.damagePitch)=255;
            mem.I32(client+GL.playerState_s.damageYaw)=255;
            mem.I32(world)=0;
        }
        else
        {
            uint from=CF(client,GL.gclient_t.damage_from);
            Vector3 direction=new(mem.F32(from),mem.F32(from+4),mem.F32(from+8));
            Vector3 angles=T6GrenadeMath.VecToAngles(direction);
            Span<float> axis=stackalloc float[9];
            GscBuiltinsCommon.AnglesToAxis([ps.ViewanglesPitch,ps.ViewanglesYaw,ps.ViewanglesRoll],axis);
            mem.F32(CF(client,GL.gclient_t.v_dmg_roll))=-((direction.X*axis[3]+direction.Y*axis[4]+direction.Z*axis[5])*kick);
            mem.F32(CF(client,GL.gclient_t.v_dmg_pitch))=(direction.X*axis[0]+direction.Y*axis[1]+direction.Z*axis[2])*kick;
            const float reciprocal=0.0027777778450399637f;
            mem.I32(client+GL.playerState_s.damagePitch)=T6PmoveMath.Cvttss2si(angles.X*reciprocal*256f);
            mem.I32(client+GL.playerState_s.damageYaw)=T6PmoveMath.Cvttss2si(angles.Y*reciprocal*256f);
        }
        ++mem.I32(client+GL.playerState_s.damageEvent);
        int delay=0;
        if(DvarBool("bg_serverDelayDamageKickForPing") && mem.I32(client+GL.playerState_s.damageCount)==0)
        {
            int slot=mem.I32(client+GL.playerState_s.clientNum);
            delay=(ClientPingSource ?? throw Trap(0x005001f0,"SV_GetClientPing requires the real acknowledged snapshot-frame latency owner"))(slot)/2;
        }
        mem.I32(time)=unchecked(level_time-20+delay);
        mem.I32(client+GL.playerState_s.damageCount)=count;
        mem.I32(blood)=0;
    }
}
