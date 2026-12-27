using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // ZM005b8a00 deliberately returns an unused or non-sentient script target.
    // Only an in-use sentient with nonpositive health is rejected.
    uint Actor_GetScriptTarget(uint actor)
    {
        ushort handle = mem.U16(mem.U32(actor + 8) + 0x40);
        if (handle == 0) return 0;
        uint entity = T6GameMemory.Ent(handle - 1);
        return mem.U8(entity + GE.r_inuse) != 0 && mem.U32(entity + GL.gentity_t.sentient) != 0 &&
            mem.I32(entity + GE.health) <= 0 ? 0 : entity;
    }

    // Preflight managed failures before native attack-count/handle publication.
    // Real event reception and goal owners preflight before publication.
    void Sentient_PreflightSetEnemy(uint self, uint enemy, bool notify)
    {
        uint entity = mem.U32(self), actor = mem.U32(entity + GL.gentity_t.actor);
        ushort handle = mem.U16(self + 0x3c);
        uint previous = handle == 0 ? 0 : T6GameMemory.Ent(handle - 1);
        int time = mem.I32(self + 0x2c);
        if (previous != 0 && notify && time != 0 &&
            (time <= level_time || (previous != enemy && mem.U32(previous + GL.gentity_t.sentient) != 0)))
            Actor_PreflightNewEnemyTeamEvent(self);
        if (previous == enemy || actor == 0) return;
        if (mem.U8(actor + 0x9d8) != 0)
            Actor_PreflightGoalPosition(actor, clearEnemyGoal: true);
        if (notify && Scr_IsSystemActive()) _ = scr_const["enemy"];
        uint target = enemy == 0 ? 0 : mem.U32(enemy + GL.gentity_t.sentient);
        if (target == 0) return;
        uint info = Actor_SentientInfo(actor, target);
        bool eyeNeeded = mem.U8(actor + 0x9c4) != 0 ||
            (mem.U8(info) != 0 && mem.I32(info + 8) == level_time);
        if (eyeNeeded)
            Sentient_PreflightEye(target);
    }

    // Check unsupported eye consumers without updating eye caches or enemy
    // handles/counts. WorldObject, vehicle, then player is actual ZM dispatch order.
    void Sentient_PreflightEye(uint sentient)
    {
        uint entity = mem.U32(sentient);
        if (mem.U32(entity + GL.gentity_t.actor) != 0)
        {
            if ((env_.SessionModeState() & 0x10) == 0)
                throw Trap(0x00500550, "Sentient eye preflight: MP actor eye ownership is not ported");
            return;
        }
        if (mem.U32(entity + GL.gentity_t.vehicle) != 0)
            throw Trap(0x00495110, "Sentient eye preflight: vehicle eye ownership is not ported");
        uint client = mem.U32(entity + GE.client);
        if (client == 0)
            throw Trap(0x00495110, "Sentient eye preflight: missing actor, vehicle or player eye owner");
        if (mem.I32(client + GL.playerState_s.deltaTime) != 0) return;
        if ((mem.U32(client + GL.playerState_s.linkFlags) & LinkFlags.Fixed) != 0)
            throw Trap(0x00469d4e, "Sentient eye preflight: view-linked player tag ownership is not ported");
        if ((mem.U32(client + GL.playerState_s.eFlags) & EntityFlags.TurretMask) == 0 &&
            (mem.U32(client + GL.playerState_s.eFlags) & EntityFlags.InVehicle) != 0)
            throw Trap(0x00469dcc, "Sentient eye preflight: player vehicle view ownership is not ported");
    }

    // ZM004b51b0. Zombies has no MP Path_Clear branch here.
    void Sentient_SetEnemy(uint self, uint enemy, bool notify, bool resetThreatUpdate)
    {
        Sentient_PreflightSetEnemy(self, enemy, notify);
        uint entity = mem.U32(self), actor = mem.U32(entity + GL.gentity_t.actor);
        ushort handle = mem.U16(self + 0x3c);
        uint previous = handle == 0 ? 0 : T6GameMemory.Ent(handle - 1);
        if (previous != 0 && notify && mem.I32(self + 0x2c) != 0 && mem.I32(self + 0x2c) <= level_time)
        {
            Actor_BroadcastNewEnemyTeamEvent(self);
            mem.I32(self + 0x2c) = 0;
        }
        if (previous == enemy)
        {
            if (previous == 0 && actor != 0) mem.U8(actor + 0xa4c) = 0;
            return;
        }
        uint previousSentient = previous == 0 ? 0 : mem.U32(previous + GL.gentity_t.sentient);
        if (previousSentient != 0)
        {
            if (notify && mem.I32(self + 0x2c) != 0)
            {
                Actor_BroadcastNewEnemyTeamEvent(self);
                mem.I32(self + 0x2c) = 0;
            }
            mem.I32(previousSentient + 0x30)--;
        }
        uint target = enemy == 0 ? 0 : mem.U32(enemy + GL.gentity_t.sentient);
        if (target != 0) mem.I32(target + 0x30)++;
        mem.I32(self + 0x2c) = target != 0 ? unchecked(level_time + 1000) : 0;
        EntHandle_SetEnt(self + 0x3c, enemy);
        if (notify && Scr_IsSystemActive())
            GscVm.Scr_NotifyNum(inst, mem.I32(entity + GE.s_number), 0, scr_const["enemy"], 0);
        if (actor == 0) return;
        if (enemy == 0) mem.U8(actor + 0xa4c) = 0;
        else if (mem.I32(actor + 0xa00) < 2) mem.I32(actor + 0xa00) = 2;
        if (mem.U8(actor + 0x9d8) != 0) Actor_ClearEnemyGoal(actor);
        if (resetThreatUpdate && enemy == 0 && previous != 0) mem.I32(actor + 0xa68) = 0;
        mem.U32(actor + 0x42c) = mem.U32(actor + 0x428) = mem.U32(actor + 0x154) = 0;
        if (target != 0)
        {
            uint info = Actor_SentientInfo(actor, target);
            if (mem.U8(info) == 0) mem.U32(info + 4) = 0;
        }
        bool resetCover = previous == 0;
        if (previous != 0 && enemy != 0)
        {
            float x = mem.F32(enemy + 0x134) - mem.F32(previous + 0x134);
            float y = mem.F32(enemy + 0x138) - mem.F32(previous + 0x138);
            float z = mem.F32(enemy + 0x13c) - mem.F32(previous + 0x13c);
            resetCover = ((y * y + x * x) + z * z) > 262144f;
        }
        if (resetCover) mem.U32(actor + 0x2d8) = mem.U32(actor + 0x334) = 0;
        if (mem.U8(actor + 0x9c4) != 0 && target != 0)
        {
            mem.U8(actor + 0x408) = 1;
            WriteVec(actor + 0x40c, Sentient_GetEye(target));
        }
        else
        {
            mem.U8(actor + 0x408) = 0;
            Actor_UpdateLastEnemySightPos(actor);
        }
        handle = mem.U16(self + 0x3c);
        mem.I32(entity + 0x60) = handle == 0 ? 0x3ff : handle - 1;
    }

    // ZM00564a20: the current visible timestamp permits real eye publication.
    void Actor_UpdateLastEnemySightPos(uint actor)
    {
        uint target = Actor_GetTargetSentient(actor);
        if (target == 0) return;
        uint info = Actor_SentientInfo(actor, target);
        if (mem.U8(info) == 0 || mem.I32(info + 8) != level_time) return;
        mem.U8(actor + 0x408) = 1;
        WriteVec(actor + 0x40c, Sentient_GetEye(target));
    }
}
