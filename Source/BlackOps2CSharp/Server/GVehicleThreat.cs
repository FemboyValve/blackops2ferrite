using System.Numerics;
using T6.Content.Gsc;
using VD = T6.Content.Loader.L.VehicleDef;
using VH = T6.Game.GL.vehicle_t;
using VP = T6.Game.GL.vehicle_physic_t;

namespace T6.Game;

// ============================================================================
// Sentient vehicle sight, visibility cache, threat selection and script methods
// (retail Vehicle\vehicle_threat.cpp, g_vehicle_script_cmd.cpp, CIL_library):
//   - vehcansee             (t6mp 00621b80 / server 006273a0)
//   - vehseenrecently       (t6mp 0046c890 / server 006274a0)
//   - vehclearenemy         (t6mp 005e85e0 / server 006275e0) [GAME2-01]
//   - vehsetentitytarget    (t6mp 00869660 / server 00627840)
//   - vehclearentitytarget  (t6mp 00698110 / server 00627990) [GAME2-02]
//   - Vehicle_UpdateSightImpl  (t6mp 005e7290 / server 006422e0)
//   - Vehicle_UpdateThreatImpl (t6mp 006261b0 / server 00642600)
//   - Vehicle_DissociateSentientImpl (t6mp 00459e50 / server 00642c00)
// ============================================================================

internal sealed partial class T6ServerGame
{
    // ActorSight (+0x1264) and ActorThreat (+0x1344) offsets inside vehicle_t.
    // (VehSightFovDot 0x1264, VehSightMaxDistSqrd 0x1268, VehSightFovDotBusy 0x132c, VehSightLatency 0x1330
    // live in GVehicleMethodsMisc.cs.)
    const uint VehSightIgnoreCloseFoliage = VH.sight + 0x08;       // 0x126c
    const uint VehSightFaceLikelyEnemyPathNode = VH.sight + 0x30;  // 0x1294
    const uint VehSightTraceCount = VH.sight + 0x34;               // 0x1298

    const uint VehThreatHasThreateningEnemy = VH.threat + 0x00;    // 0x1344
    const uint VehThreatPacifist = VH.threat + 0x04;               // 0x1348
    const uint VehThreatPacifistWait = VH.threat + 0x08;           // 0x134c
    const uint VehThreatUpdateTime = VH.threat + 0x18;             // 0x135c
    const uint VehThreatFavoriteEnemy = VH.threat + 0x1c;          // 0x1360
    const uint VehThreatHighlyAwareRadius = VH.threat + 0x28;      // 0x136c

    static readonly float VehThreatScoreToScriptScale = BitConverter.UInt32BitsToSingle(0x3915cbec); // 1 / 7000

    internal void RegisterVehicleThreatBuiltins()
    {
        Method(0x00621b80, (g, e) => g.CMD_VEH_CanSeeImpl(e));            // vehcansee
        Method(0x0046c890, (g, e) => g.CMD_VEH_SeenRecentlyImpl(e));      // vehseenrecently
        Method(0x005e85e0, (g, e) => g.CMD_VEH_ClearEnemyImpl(e));        // vehclearenemy
        Method(0x00869660, (g, e) => g.CMD_VEH_SetEntityTargetImpl(e));   // vehsetentitytarget
        Method(0x00698110, (g, e) => g.CMD_VEH_ClearEntityTargetImpl(e)); // vehclearentitytarget
    }

    internal uint Vehicle_SentientInfo(uint veh, uint sentient)
    {
        uint pool = LevelU32(GL.level_locals_t.sentients);
        if (sentient < pool || sentient >= pool + SentientCount * SentientSize ||
            (sentient - pool) % SentientSize != 0)
            throw new ArgumentOutOfRangeException(nameof(sentient));
        int slot = (int)((sentient - pool) / SentientSize);
        return veh + VH.sentientInfo + (uint)(slot * ActorSentientInfoSize);
    }

    uint Vehicle_GetTargetEntity(uint veh)
    {
        uint sentient = mem.U32(veh + VH.sentient);
        if (sentient == 0) return 0;
        ushort handle = mem.U16(sentient + 0x3c);
        return handle == 0 ? 0 : T6GameMemory.Ent(handle - 1);
    }

    float Vehicle_EntityFovDot(uint veh, uint ent)
    {
        if (mem.I32(veh + VehThreatHasThreateningEnemy) == 0)
            return mem.F32(veh + VehSightFovDot);
        if (ent != 0 && Vehicle_GetTargetEntity(veh) == ent)
            return mem.F32(veh + VehSightFovDot);
        return mem.F32(veh + VehSightFovDotBusy);
    }

    // Clear enemy on a vehicle sentient, observing GAME2-01:
    // retail saves the target sentient pointer BEFORE both AI_EV_NEW_ENEMY broadcasts and decrements
    // attackerCount (+0x30) on that SAVED target sentient pointer, then clears targetEnt and notifies "enemy".
    void Vehicle_ClearSentientEnemy(uint sentient, bool notify, bool resetThreatUpdate)
    {
        uint entity = mem.U32(sentient);
        uint actor = mem.U32(entity + GL.gentity_t.actor);
        ushort targetHandle = mem.U16(sentient + 0x3c);
        if (targetHandle == 0)
        {
            if (actor != 0) mem.U8(actor + 0xa4c) = 0;
            return;
        }
        // GAME2-01: save target sentient before any broadcast/callback can mutate targetEnt or ent->sentient.
        uint savedTargetSentient = mem.U32(T6GameMemory.Ent(targetHandle - 1) + GL.gentity_t.sentient);
        if (notify && mem.I32(sentient + 0x2c) != 0 && mem.I32(sentient + 0x2c) <= level_time)
        {
            Actor_BroadcastNewEnemyTeamEvent(sentient);
            mem.I32(sentient + 0x2c) = 0;
        }
        if (savedTargetSentient != 0)
        {
            if (notify && mem.I32(sentient + 0x2c) != 0)
            {
                Actor_BroadcastNewEnemyTeamEvent(sentient);
                mem.I32(sentient + 0x2c) = 0;
            }
            mem.I32(savedTargetSentient + 0x30)--;
        }
        mem.I32(sentient + 0x2c) = 0;
        EntHandle_SetEnt(sentient + 0x3c, 0);
        if (notify && Scr_IsSystemActive())
            GscVm.Scr_NotifyNum(inst, mem.I32(entity + GE.s_number), 0, scr_const["enemy"], 0);
        if (actor != 0)
        {
            mem.U8(actor + 0xa4c) = 0;
            if (mem.U8(actor + 0x9d8) != 0) Actor_ClearEnemyGoal(actor);
            if (resetThreatUpdate) mem.I32(actor + 0xa68) = 0;
            if ((env_.SessionModeState() & 0x10) == 0) Actor_ClearPath(actor);
            mem.U32(actor + 0x42c) = mem.U32(actor + 0x428) = mem.U32(actor + 0x154) = 0;
            mem.U8(actor + 0x408) = 0;
            Actor_UpdateLastEnemySightPos(actor);
            ushort cur = mem.U16(sentient + 0x3c);
            mem.I32(entity + 0x60) = cur == 0 ? 0x3ff : cur - 1;
        }
    }

    // Set enemy on a vehicle sentient (for vehicle threat & vehsetentitytarget).
    void Vehicle_SetSentientEnemy(uint sentient, uint enemy, bool notify, bool resetThreatUpdate)
    {
        if (enemy == 0)
        {
            Vehicle_ClearSentientEnemy(sentient, notify, resetThreatUpdate);
            return;
        }
        uint entity = mem.U32(sentient);
        ushort oldHandle = mem.U16(sentient + 0x3c);
        uint previous = oldHandle == 0 ? 0 : T6GameMemory.Ent(oldHandle - 1);
        uint savedPrevSentient = previous == 0 ? 0 : mem.U32(previous + GL.gentity_t.sentient);
        if (previous != 0 && notify && mem.I32(sentient + 0x2c) != 0 && mem.I32(sentient + 0x2c) <= level_time)
        {
            Actor_BroadcastNewEnemyTeamEvent(sentient);
            mem.I32(sentient + 0x2c) = 0;
        }
        if (previous == enemy)
            return;
        if (savedPrevSentient != 0)
        {
            if (notify && mem.I32(sentient + 0x2c) != 0)
            {
                Actor_BroadcastNewEnemyTeamEvent(sentient);
                mem.I32(sentient + 0x2c) = 0;
            }
            mem.I32(savedPrevSentient + 0x30)--;
        }
        uint targetSentient = mem.U32(enemy + GL.gentity_t.sentient);
        if (targetSentient != 0)
            mem.I32(targetSentient + 0x30)++;
        mem.I32(sentient + 0x2c) = targetSentient != 0 ? unchecked(level_time + 1000) : 0;
        EntHandle_SetEnt(sentient + 0x3c, enemy);
        if (notify && Scr_IsSystemActive())
            GscVm.Scr_NotifyNum(inst, mem.I32(entity + GE.s_number), 0, scr_const["enemy"], 0);
    }

    // ===== t6mp 00621b80 (server 006273a0): CMD_VEH_CanSee: vehcansee(ent [, latency]) =====
    internal void CMD_VEH_CanSeeImpl(scr_entref_t entref)
    {
        uint vehEnt = ScriptVehicleOfEntref(entref);
        uint veh = VehicleOf(vehEnt);
        uint ent = Scr_GetEntity(0);
        int latency;
        if (GscVm.Scr_GetNumParam(inst) < 2)
        {
            latency = mem.I32(veh + VehSightLatency);
            if (latency < 250) latency = 250;
        }
        else
        {
            latency = GscVm.Scr_GetInt(inst, 1);
        }
        uint otherSentient = mem.U32(ent + GL.gentity_t.sentient);
        bool visible;
        if (otherSentient != 0)
        {
            uint info = Vehicle_SentientInfo(veh, otherSentient);
            int lastUpdate = mem.I32(info + 4);
            if (lastUpdate != 0 && level_time <= unchecked(lastUpdate + latency))
                visible = mem.U8(info) != 0;
            else
                visible = Vehicle_CanSeeEntity(veh, mem.U32(otherSentient));
        }
        else
        {
            visible = Vehicle_CanSeeEntity(veh, ent);
        }
        GscVm.Scr_AddInt(inst, visible ? 1 : 0);
    }

    // ===== t6mp 0046c890 (server 006274a0): CMD_VEH_SeenRecently: vehseenrecently(ent, timeSeconds) =====
    internal void CMD_VEH_SeenRecentlyImpl(scr_entref_t entref)
    {
        uint vehEnt = ScriptVehicleOfEntref(entref);
        uint veh = VehicleOf(vehEnt);
        uint ent = Scr_GetEntity(0);
        uint otherSentient = mem.U32(ent + GL.gentity_t.sentient);
        if (otherSentient == 0)
        {
            GscVm.Scr_AddInt(inst, Vehicle_CanSeeEntity(veh, ent) ? 1 : 0);
            return;
        }
        float seconds = (float)GscVm.Scr_GetFloat(inst, 1);
        int windowMs = T6GrenadeMath.Cvttss2si(seconds * 1000.0f);
        uint info = Vehicle_SentientInfo(veh, otherSentient);
        int lastUpdate = mem.I32(info + 4);
        if (lastUpdate == 0 || unchecked(lastUpdate + windowMs) < level_time)
        {
            GscVm.Scr_AddInt(inst, Vehicle_CanSeeEntity(veh, mem.U32(otherSentient)) ? 1 : 0);
            return;
        }
        int lastVis = mem.I32(info + 8);
        GscVm.Scr_AddInt(inst, lastVis != 0 && level_time <= unchecked(lastVis + windowMs) ? 1 : 0);
    }

    // ===== t6mp 005e85e0 (server 006275e0): CMD_VEH_ClearEnemy: vehclearenemy() =====
    // Forgets lastKnownPosTime of current enemy, clears faceLikelyEnemyPathNode, releases scriptTargetEnt
    // if it matches targetEnt, then clears enemy observing GAME2-01.
    internal void CMD_VEH_ClearEnemyImpl(scr_entref_t entref)
    {
        uint vehEnt = ScriptVehicleOfEntref(entref);
        uint veh = VehicleOf(vehEnt);
        uint sentient = mem.U32(veh + VH.sentient);
        ushort targetHandle = mem.U16(sentient + 0x3c);
        if (targetHandle != 0)
        {
            uint targetSentient = mem.U32(T6GameMemory.Ent(targetHandle - 1) + GL.gentity_t.sentient);
            if (targetSentient != 0)
            {
                mem.I32(Vehicle_SentientInfo(veh, targetSentient) + 0x10) = 0;
                mem.U32(veh + VehSightFaceLikelyEnemyPathNode) = 0;
            }
        }
        ushort scriptHandle = mem.U16(sentient + 0x40);
        if (scriptHandle != 0)
        {
            ushort curTargetHandle = mem.U16(sentient + 0x3c);
            uint curTargetEnt = curTargetHandle == 0 ? 0 : T6GameMemory.Ent(curTargetHandle - 1);
            if (curTargetEnt == T6GameMemory.Ent(scriptHandle - 1))
                EntHandle_SetEnt(sentient + 0x40, 0);
        }
        Vehicle_ClearSentientEnemy(mem.U32(veh + VH.sentient), notify: true, resetThreatUpdate: false);
    }

    // ===== t6mp 00869660 (server 00627840): CMD_VEH_SetEntityTarget: vehsetentitytarget(ent [, threat [, tag]]) =====
    internal void CMD_VEH_SetEntityTargetImpl(scr_entref_t entref)
    {
        uint vehEnt = ScriptVehicleOfEntref(entref);
        uint veh = VehicleOf(vehEnt);
        uint targetEnt = 0;
        float threat = 1.0f;
        uint numParams = GscVm.Scr_GetNumParam(inst);
        ushort tag = 0;
        bool hasTag = false;
        if (numParams == 1)
        {
            targetEnt = Scr_GetEntity(0);
        }
        else if (numParams == 2 || numParams == 3)
        {
            if (numParams == 3)
            {
                tag = (ushort)GscVm.Scr_GetConstLowercaseString(inst, 2);
                hasTag = true;
            }
            float rawThreat = (float)GscVm.Scr_GetFloat(inst, 1);
            // Retail 006278c9..006278eb clamp: [0, 1], preserving NaN.
            threat = 1.0f;
            if (!(0.0f <= rawThreat - 1.0f))
                threat = rawThreat;
            if (0.0f <= -rawThreat)
                threat = 0.0f;
            targetEnt = Scr_GetEntity(0);
        }
        uint sentient = mem.U32(veh + VH.sentient);
        if (sentient == 0)
        {
            GscVm.Scr_Error(inst, $"entity {mem.I32(veh + VH.entNum)} is not a sentient\n", false);
            return;
        }
        if (hasTag)
            mem.U16(sentient + 0x44) = tag;
        EntHandle_SetEnt(sentient + 0x40, targetEnt);
        mem.F32(sentient + 0x48) = threat;
        if (mem.F32(sentient + 0x48) == 1.0f)
            Vehicle_SetSentientEnemy(sentient, targetEnt, notify: true, resetThreatUpdate: true);
    }

    // ===== t6mp 00698110 (server 00627990): CMD_VEH_ClearEntityTarget: vehclearentitytarget() =====
    // Observes GAME2-02: fires "enemy" notify FIRST while clearing matching targetEnt, THEN reloads
    // sentient from the retained vehicle pointer to clear scriptTargetEnt (+0x40) and scriptTargetTag (+0x44).
    internal void CMD_VEH_ClearEntityTargetImpl(scr_entref_t entref)
    {
        uint vehEnt = ScriptVehicleOfEntref(entref);
        uint veh = VehicleOf(vehEnt);
        uint sentient = mem.U32(veh + VH.sentient);
        if (sentient == 0)
        {
            GscVm.Scr_Error(inst, $"entity {mem.I32(veh + VH.entNum)} is not a sentient\n", false);
            return;
        }
        ushort scriptHandle = mem.U16(sentient + 0x40);
        if (scriptHandle != 0)
        {
            ushort targetHandle = mem.U16(sentient + 0x3c);
            uint targetEnt = targetHandle == 0 ? 0 : T6GameMemory.Ent(targetHandle - 1);
            if (targetEnt == T6GameMemory.Ent(scriptHandle - 1))
                Vehicle_ClearSentientEnemy(sentient, notify: true, resetThreatUpdate: true);
        }
        // GAME2-02: reload sentient from retained vehicle pointer AFTER notification.
        uint retainedSentient = mem.U32(veh + VH.sentient);
        if (retainedSentient != 0)
        {
            EntHandle_SetEnt(retainedSentient + 0x40, 0);
            mem.U16(retainedSentient + 0x44) = 0;
        }
    }

    // ===== server 00642270: Vehicle_CanSeeEntity(self, ent) =====
    internal bool Vehicle_CanSeeEntity(uint veh, uint ent) =>
        Vehicle_CanSeeEntityEx(veh, ent, Vehicle_EntityFovDot(veh, ent), mem.F32(veh + VehSightMaxDistSqrd));

    // ===== server 00641fa0: Vehicle_CanSeeEntityEx(self, ent, fovDot, fMaxDistSqrd) =====
    internal bool Vehicle_CanSeeEntityEx(uint veh, uint ent, float fovDot, float fMaxDistSqrd)
    {
        uint selfSentient = mem.U32(veh + VH.sentient);
        uint otherSentient = mem.U32(ent + GL.gentity_t.sentient);
        Span<float> eyePos = stackalloc float[3];
        Span<float> targetPos = stackalloc float[3];
        uint info = 0;
        bool visible;
        int entNum = mem.I32(ent + GE.s_number);

        if (otherSentient == 0)
        {
            if (G_DObjGetWorldTagPos(ent, scr_const["tag_eye"], out Vector3 tag))
            {
                targetPos[0] = tag.X; targetPos[1] = tag.Y; targetPos[2] = tag.Z;
            }
            else
            {
                Entity_GetShootAtPos(ent).CopyTo(targetPos);
                if (mem.U32(ent + GL.gentity_t.vehicle) != 0)
                {
                    Sentient_GetEye(selfSentient).CopyTo(eyePos);
                    Vehicle_GetLookAtPosition(ent, eyePos, targetPos);
                }
            }
            Sentient_GetEye(selfSentient).CopyTo(eyePos);
            visible = Vehicle_PointInFovAndRange(veh, eyePos, targetPos, fovDot, fMaxDistSqrd) &&
                Vehicle_SightTrace(veh, eyePos, targetPos, entNum);
        }
        else
        {
            info = Vehicle_SentientInfo(veh, otherSentient);
            Sentient_GetEye(otherSentient).CopyTo(targetPos);
            Sentient_GetEye(selfSentient).CopyTo(eyePos);
            if (mem.U32(ent + GL.gentity_t.vehicle) != 0)
                Vehicle_GetLookAtPosition(ent, eyePos, targetPos);
            float maxDist = mem.F32(otherSentient + 0x24) * mem.F32(otherSentient + 0x24);
            if (fMaxDistSqrd - maxDist < 0.0f)
                maxDist = fMaxDistSqrd;
            visible = Vehicle_PointInFovAndRange(veh, eyePos, targetPos, fovDot, maxDist) &&
                Vehicle_SightTrace(veh, eyePos, targetPos, entNum);
        }

        float normalFov = Vehicle_EntityFovDot(veh, ent);
        float maxSightDistSqrd = mem.F32(veh + VehSightMaxDistSqrd);
        bool publish;
        if (!visible)
        {
            if (normalFov < fovDot || fMaxDistSqrd < maxSightDistSqrd)
                return false;
            publish = true;
        }
        else
        {
            publish = !(fovDot < normalFov) && !(maxSightDistSqrd < fMaxDistSqrd);
        }
        if (otherSentient != 0 && publish)
            Vehicle_UpdateVisCache(veh, ent, info, visible);
        if (!visible)
            return false;

        uint otherActor = mem.U32(ent + GL.gentity_t.actor);
        if (otherActor != 0)
        {
            float actorMaxDist = mem.F32(otherActor + 0x400);
            float selfMaxVisSq = mem.F32(selfSentient + 0x24) * mem.F32(selfSentient + 0x24);
            if (actorMaxDist - selfMaxVisSq < 0.0f)
                selfMaxVisSq = actorMaxDist;
            Actor_UpdateVisCache(otherActor, mem.U32(selfSentient), selfMaxVisSq == 0.0f);
        }
        return true;
    }

    // ===== server 00641ee0: Vehicle_UpdateVisCache(self, ent, pInfo, bVisible) =====
    void Vehicle_UpdateVisCache(uint veh, uint ent, uint info, bool bVisible)
    {
        bool wasVisible = mem.U8(info) != 0;
        mem.U8(info) = bVisible ? (byte)1 : (byte)0;
        mem.I32(info + 4) = level_time;
        if (!bVisible)
            return;
        mem.I32(info + 8) = level_time;
        if (!wasVisible && Vehicle_GetTargetEntity(veh) == ent && Scr_IsSystemActive())
        {
            uint selfEnt = mem.U32(mem.U32(veh + VH.sentient));
            GscVm.Scr_NotifyNum(inst, mem.I32(selfEnt + GE.s_number), 0, scr_const["enemy_visible"], 0);
        }
        mem.I32(info + 0x14) = 0; // attackTime
        Vehicle_GetPerfectInfo(veh, mem.U32(ent + GL.gentity_t.sentient));
    }

    // ===== server 006415d0: Vehicle_GetPerfectInfo(self, other) =====
    internal void Vehicle_GetPerfectInfo(uint veh, uint otherSentient)
    {
        uint info = Vehicle_SentientInfo(veh, otherSentient);
        uint ent = mem.U32(otherSentient);
        mem.I32(info + 0x10) = level_time;
        mem.F32(info + 0x1c) = mem.F32(ent + GE.r_currentOrigin);
        mem.F32(info + 0x20) = mem.F32(ent + GE.r_currentOrigin + 4);
        mem.F32(info + 0x24) = mem.F32(ent + GE.r_currentOrigin + 8);
        mem.U32(info + 0x28) = mem.U32(otherSentient + 0x6c); // pNearestNode
    }

    // ===== server 00642c00 (t6mp 00459e50): Vehicle_DissociateSentient(self, other) =====
    internal void Vehicle_DissociateSentientImpl(uint veh, uint otherSentient)
    {
        mem.Clear(Vehicle_SentientInfo(veh, otherSentient), ActorSentientInfoSize);
        uint sentient = mem.U32(veh + VH.sentient);
        if (sentient == 0) return;
        ushort targetHandle = mem.U16(sentient + 0x3c);
        uint targetSentient = targetHandle == 0 ? 0 : mem.U32(T6GameMemory.Ent(targetHandle - 1) + GL.gentity_t.sentient);
        if (otherSentient == targetSentient)
            Vehicle_ClearSentientEnemy(sentient, notify: true, resetThreatUpdate: true);
    }

    // ===== server 00641b00: PointInFovAndRange(self, vEyePos, vPoint, fovDot, fMaxDistSqrd) =====
    bool Vehicle_PointInFovAndRange(uint veh, ReadOnlySpan<float> eyePos, ReadOnlySpan<float> point, float fovDot, float fMaxDistSqrd)
    {
        float dx = point[0] - eyePos[0];
        float dy = point[1] - eyePos[1];
        float dz = point[2] - eyePos[2];
        float distSq = dy * dy + dx * dx + dz * dz;
        if (fMaxDistSqrd != 0.0f && (fMaxDistSqrd < distSq || LevelF32(GL.level_locals_t.fFogOpaqueDistSqrd) < distSq))
            return false;
        if (fovDot != 0.0f)
        {
            uint ent = T6GameMemory.Ent(mem.I32(veh + VH.entNum));
            double yawRad = ((float)mem.I16(ent + VehGunYaw) * VehShortToAngle + mem.F32(veh + VH.phys + VP.angles + 4)) * VehDegToRad;
            float cosYaw = (float)Math.Cos(yawRad);
            float sinYaw = (float)Math.Sin(yawRad);
            double pitchRad = ((float)mem.I16(ent + VehGunPitch) * VehShortToAngle + mem.F32(veh + VH.phys + VP.angles)) * VehDegToRad;
            float cosPitch = (float)Math.Cos(pitchRad);
            float sinPitch = (float)Math.Sin(pitchRad);
            float dot = cosPitch * cosYaw * dx + dy * cosPitch * sinYaw + dz * -sinPitch;
            if (dot < 0.0f)
                return false;
            if (dot * dot < distSq * fovDot * fovDot)
                return false;
        }
        return true;
    }

    // ===== server 00641c90: Vehicle_SightTrace(self, start, end, passEntNum) =====
    bool Vehicle_SightTrace(uint veh, ReadOnlySpan<float> start, ReadOnlySpan<float> end, int passEntNum)
    {
        mem.I32(veh + VehSightTraceCount) = unchecked(mem.I32(veh + VehSightTraceCount) + 1);
        uint selfEnt = mem.U32(mem.U32(veh + VH.sentient));
        var ctx = new SightContext(0, mem.I32(selfEnt + GE.s_number), passEntNum, StaticModels: false, Locational: false);
        float foliageDist = Dvar("ai_foliageIngoreDist") != null
            ? DvarFloat("ai_foliageIngoreDist")
            : Dvar("ai_foliageSeeThroughDist") != null ? DvarFloat("ai_foliageSeeThroughDist") : 0.0f;
        int hit = 0;
        if (mem.I32(veh + VehSightIgnoreCloseFoliage) == 0)
        {
            float dx = end[0] - start[0], dy = end[1] - start[1], dz = end[2] - start[2];
            uint mask = foliageDist * foliageDist <= dy * dy + dx * dx + dz * dz ? 0x2809803u : 0x2809801u;
            SV_SightTracePoint(ref hit, start, end, ctx with { Mask = mask });
        }
        else
        {
            Span<float> split = stackalloc float[3];
            Actor_SightFoliageSplit(start, end, foliageDist, split);
            SV_SightTracePoint(ref hit, split, end, ctx with { Mask = 0x2809803u });
            if (hit != 0) return false;
            SV_SightTracePoint(ref hit, start, split, ctx with { Mask = 0x2809801u });
        }
        return hit == 0;
    }

    // ===== server 00641850: GetVehicleLookAtPosition(ent, viewPos, lookAtPos) =====
    void Vehicle_GetLookAtPosition(uint ent, ReadOnlySpan<float> viewPos, Span<float> lookAtPos)
    {
        float vx = viewPos[0] - lookAtPos[0];
        float vy = viewPos[1] - lookAtPos[1];
        float vz = viewPos[2] - lookAtPos[2];
        Span<float> axis = stackalloc float[9];
        GscBuiltinsCommon.AnglesToAxis([mem.F32(ent + GE.r_currentAngles), mem.F32(ent + GE.r_currentAngles + 4), mem.F32(ent + GE.r_currentAngles + 8)], axis);
        Span<float> halfSize = stackalloc float[3];
        halfSize[0] = (mem.F32(ent + GE.r_maxs) - mem.F32(ent + GE.r_mins)) * 0.5f;
        halfSize[1] = (mem.F32(ent + GE.r_maxs + 4) - mem.F32(ent + GE.r_mins + 4)) * 0.5f;
        halfSize[2] = (mem.F32(ent + GE.r_maxs + 8) - mem.F32(ent + GE.r_mins + 8)) * 0.5f;
        Span<float> localEnd = stackalloc float[3];
        localEnd[0] = axis[1] * vy + axis[0] * vx + axis[2] * vz;
        localEnd[1] = axis[4] * vy + axis[3] * vx + axis[5] * vz;
        localEnd[2] = axis[7] * vy + axis[6] * vx + axis[8] * vz;
        Span<float> contact = stackalloc float[3];
        if (LineSegmentIntersectCenteredAABBSide(halfSize, localEnd, contact, 0, 1, 2) ||
            LineSegmentIntersectCenteredAABBSide(halfSize, localEnd, contact, 1, 2, 0) ||
            LineSegmentIntersectCenteredAABBSide(halfSize, localEnd, contact, 2, 0, 1))
        {
            float cx = contact[0] - localEnd[0], cy = contact[1] - localEnd[1], cz = contact[2] - localEnd[2];
            float contactDist = MathF.Sqrt(cy * cy + cx * cx + cz * cz);
            float dx = lookAtPos[0] - viewPos[0], dy = lookAtPos[1] - viewPos[1], dz = lookAtPos[2] - viewPos[2];
            float len = MathF.Sqrt(dy * dy + dx * dx + dz * dz);
            float invLen = 1.0f / (len > 0.0f || float.IsNaN(len) ? len : 1.0f);
            lookAtPos[0] = dx * invLen * contactDist + viewPos[0];
            lookAtPos[1] = dy * invLen * contactDist + viewPos[1];
            lookAtPos[2] = dz * invLen * contactDist + viewPos[2];
        }
    }

    // ===== server 007ae370: LineSegmentIntersectCenteredAABBSide =====
    static bool LineSegmentIntersectCenteredAABBSide(ReadOnlySpan<float> halfSize, ReadOnlySpan<float> lineEnd, Span<float> contact, int side, int axis1, int axis2)
    {
        if (lineEnd[side] == 0.0f) return false;
        float t = halfSize[side] / MathF.Abs(lineEnd[side]);
        contact[0] = lineEnd[0] * t;
        contact[1] = lineEnd[1] * t;
        contact[2] = lineEnd[2] * t;
        return MathF.Abs(contact[axis1]) < halfSize[axis1] && MathF.Abs(contact[axis2]) < halfSize[axis2];
    }

    // ===== t6mp 005e7290 (server 006422e0): Vehicle_UpdateSight(veh) =====
    internal void Vehicle_UpdateSightImpl(uint veh)
    {
        uint selfSentient = mem.U32(veh + VH.sentient);
        if (selfSentient == 0) return;
        int teamMask = EnemyTeamFlags(mem.I32(selfSentient + 4));
        var candidates = new List<ActorSightCandidate>(SentientCount);
        float vx = mem.F32(veh + VH.phys + VP.origin);
        float vy = mem.F32(veh + VH.phys + VP.origin + 4);
        float vz = mem.F32(veh + VH.phys + VP.origin + 8);
        for (uint s = Sentient_FirstSentient(teamMask); s != 0; s = Sentient_NextSentient(s, teamMask))
        {
            selfSentient = mem.U32(veh + VH.sentient);
            uint otherEnt = mem.U32(s);
            uint selfEnt = mem.U32(selfSentient);
            if (mem.I32(otherEnt + GE.s_number) == mem.I32(selfEnt + GE.s_number)) continue;
            ushort ownerHandle = mem.U16(selfSentient + 8);
            if (ownerHandle != 0 && otherEnt == T6GameMemory.Ent(ownerHandle - 1)) continue;
            float dx = mem.F32(otherEnt + GE.r_currentOrigin) - vx;
            float dy = mem.F32(otherEnt + GE.r_currentOrigin + 4) - vy;
            float dz = mem.F32(otherEnt + GE.r_currentOrigin + 8) - vz;
            float distSq = dy * dy + dx * dx + dz * dz;
            if (distSq == 0.0f) continue;
            int lastUpdate = mem.I32(Vehicle_SentientInfo(veh, s) + 4);
            candidates.Add(new(s, Actor_SightMetric(distSq, unchecked(level_time - lastUpdate)), distSq));
        }
        ActorSightCandidate[] sorted = candidates.ToArray();
        if (sorted.Length > 1)
            Actor_SortSight(sorted, 0, sorted.Length - 1);
        int traceCount = mem.I32(veh + VehSightTraceCount);
        foreach (var c in sorted)
        {
            int latency = c.DistanceSquared <= 262144.0f ? 0 : mem.I32(veh + VehSightLatency);
            int lastUpdate = mem.I32(Vehicle_SentientInfo(veh, c.Sentient) + 4);
            if (lastUpdate == 0 || unchecked(lastUpdate + latency) < level_time)
            {
                uint otherEnt = mem.U32(c.Sentient);
                Vehicle_CanSeeEntityEx(veh, otherEnt, Vehicle_EntityFovDot(veh, otherEnt), mem.F32(veh + VehSightMaxDistSqrd));
            }
            if (mem.I32(veh + VehSightTraceCount) != traceCount) break;
        }
        if (mem.F32(veh + VehThreatHighlyAwareRadius) != 0.0f)
            Vehicle_UpdateNearbyEnemyInfo(veh, sorted);
    }

    // ===== server 00641630: Vehicle_UpdateNearbyEnemyInfo(self, enemyList, enemyCount) =====
    void Vehicle_UpdateNearbyEnemyInfo(uint veh, ReadOnlySpan<ActorSightCandidate> enemyList)
    {
        float radius = mem.F32(veh + VehThreatHighlyAwareRadius);
        float radiusSq = radius * radius;
        foreach (var c in enemyList)
        {
            if (radiusSq <= c.DistanceSquared) continue;
            Vehicle_GetPerfectInfo(veh, c.Sentient);
        }
    }

    // ===== server 00641540: Vehicle_IncrementThreatTime(self) =====
    void Vehicle_IncrementThreatTime(uint veh)
    {
        int interval = Dvar("ai_threatUpdateInterval") != null ? DvarInt("ai_threatUpdateInterval") : 0;
        if (interval == 0) return;
        int next = unchecked(mem.I32(veh + VehThreatUpdateTime) + interval);
        mem.I32(veh + VehThreatUpdateTime) = next;
        if (next <= level_time)
        {
            int rem = next % interval;
            mem.I32(veh + VehThreatUpdateTime) = unchecked((level_time / interval + 1) * interval + rem);
        }
    }

    // ===== server 00641250: Vehicle_IsFullyAware(self, enemy, isCurrentEnemy) =====
    bool Vehicle_IsFullyAware(uint veh, uint enemySentient, bool isCurrentEnemy)
    {
        uint info = Vehicle_SentientInfo(veh, enemySentient);
        if (!isCurrentEnemy)
            return unchecked(level_time - mem.I32(info + 0x10)) < 10000;
        uint enemyEnt = mem.U32(enemySentient);
        float dx = mem.F32(enemyEnt + GE.r_currentOrigin) - mem.F32(info + 0x1c);
        float dy = mem.F32(enemyEnt + GE.r_currentOrigin + 4) - mem.F32(info + 0x20);
        float dz = mem.F32(enemyEnt + GE.r_currentOrigin + 8) - mem.F32(info + 0x24);
        if (dy * dy + dx * dx + dz * dz < 4096.0f)
        {
            uint selfSentient = mem.U32(veh + VH.sentient);
            uint node0 = mem.U32(selfSentient + 0x64);
            if (node0 == 0) node0 = Sentient_NearestNode(selfSentient);
            uint node1 = Sentient_NearestNode(enemySentient);
            if (node0 != 0 && node1 != 0 && Actor_ThreatNodesVisible(node0, node1))
                return true;
        }
        return false;
    }

    // ===== server 00641330: Vehicle_UpdateSingleThreat(self, enemy, enemyDist) =====
    int Vehicle_UpdateSingleThreat(uint veh, uint enemySentient, float enemyDist)
    {
        uint info = Vehicle_SentientInfo(veh, enemySentient);
        if (mem.I32(veh + VehThreatPacifist) != 0 &&
            (mem.I32(info + 0xc) == 0 || mem.I32(veh + VehThreatPacifistWait) <= unchecked(level_time - mem.I32(info + 0xc))))
            return int.MinValue;
        uint selfSentient = mem.U32(veh + VH.sentient);
        int groupBias = Sentient_GetThreatBias(mem.I32(enemySentient + 0x10), mem.I32(selfSentient + 0x10));
        if (groupBias == int.MinValue)
            return int.MinValue;
        uint curTargetEnt = Vehicle_GetTargetEntity(veh);
        bool isCurrentEnemy = curTargetEnt != 0 && mem.U32(curTargetEnt + GL.gentity_t.sentient) == enemySentient;
        bool visible = mem.U8(info) != 0;
        bool fullyAware = visible || Vehicle_IsFullyAware(veh, enemySentient, isCurrentEnemy);
        bool remembered = !fullyAware && isCurrentEnemy && unchecked(level_time - mem.I32(info + 0x10)) < 10000;
        int awarenessScore = visible ? 1000 : fullyAware ? 500 : remembered ? 250 : 0;
        int distScore = Actor_ThreatDistanceScore(enemyDist);
        int score = unchecked(mem.I32(enemySentient + 0xc) + groupBias + awarenessScore + distScore);
        if (isCurrentEnemy)
        {
            uint enemyEnt = mem.U32(enemySentient);
            if (fullyAware)
            {
                bool lowHealthClient = mem.U32(enemyEnt + GE.client) != 0 &&
                    (double)mem.I32(enemyEnt + GE.health) < (double)mem.I32(enemyEnt + GE.maxHealth) * 0.8;
                return unchecked(score + (lowHealthClient ? 1000 : 500));
            }
            score = unchecked(score + (remembered ? 200 : 250));
        }
        return score;
    }

    // ===== t6mp 006261b0 (server 00642600): Vehicle_UpdateThreat(veh) =====
    internal void Vehicle_UpdateThreatImpl(uint veh)
    {
        uint selfSentient = mem.U32(veh + VH.sentient);
        if (selfSentient == 0) return;
        if (Dvar("ai_threatUpdateInterval") != null && DvarInt("ai_threatUpdateInterval") != 0)
        {
            if (level_time < mem.I32(veh + VehThreatUpdateTime))
                return;
            Vehicle_IncrementThreatTime(veh);
        }
        mem.I32(veh + VehThreatHasThreateningEnemy) = 0;

        uint scriptTarget = 0;
        ushort scriptHandle = mem.U16(selfSentient + 0x40);
        if (scriptHandle != 0)
        {
            uint stEnt = T6GameMemory.Ent(scriptHandle - 1);
            if (mem.U8(stEnt + GE.r_inuse) == 0 || mem.U32(stEnt + GL.gentity_t.sentient) == 0 || mem.I32(stEnt + GE.health) > 0)
                scriptTarget = stEnt;
        }

        if (mem.U8(selfSentient + 0x15) != 0) // bIgnoreAll
        {
            ushort curHandle = mem.U16(selfSentient + 0x3c);
            if (curHandle != 0 && T6GameMemory.Ent(curHandle - 1) != scriptTarget)
                Vehicle_ClearSentientEnemy(selfSentient, notify: true, resetThreatUpdate: true);
            return;
        }
        if (scriptTarget != 0 && mem.F32(selfSentient + 0x48) == 1.0f)
        {
            Vehicle_SetSentientEnemy(selfSentient, scriptTarget, notify: true, resetThreatUpdate: true);
            return;
        }

        int teamMask = EnemyTeamFlags(mem.I32(selfSentient + 4));
        int bestScore = int.MinValue + 1;
        uint bestEnt = 0;
        bool hasGoodEnemy = false;
        float vx = mem.F32(veh + VH.phys + VP.origin);
        float vy = mem.F32(veh + VH.phys + VP.origin + 4);
        float vz = mem.F32(veh + VH.phys + VP.origin + 8);
        uint sentientPool = LevelU32(GL.level_locals_t.sentients);

        for (uint candidate = Sentient_FirstSentient(teamMask); candidate != 0; candidate = Sentient_NextSentient(candidate, teamMask))
        {
            uint info = Vehicle_SentientInfo(veh, candidate);
            int lastKnownPosTime = mem.I32(info + 0x10);
            mem.U8(info + 0x18) = 0; // surprised
            if (lastKnownPosTime <= 0 || mem.U8(candidate + 0x14) != 0) continue; // bIgnoreMe
            uint otherEnt = mem.U32(candidate);
            if ((mem.U32(otherEnt + GE.flags) & 4) != 0) continue; // FL_NOTARGET
            uint client = mem.U32(otherEnt + GE.client);
            if (client != 0 && mem.I32(client + 0x5410) != 0) continue; // SESS_STATE_PLAYING == 0
            if (candidate == selfSentient) continue;

            ushort ownerHandle = mem.U16(selfSentient + 8);
            if (ownerHandle != 0 && otherEnt == T6GameMemory.Ent(ownerHandle - 1)) continue;
            if (mem.U32(otherEnt + GL.gentity_t.actor) != 0 && ownerHandle != 0)
            {
                ushort otherOwnerHandle = mem.U16(candidate + 8);
                if (otherOwnerHandle != 0 && ownerHandle == otherOwnerHandle) continue;
            }
            if (client != 0 && (mem.U32(client + GL.playerState_s.eFlags) & 0x4000) != 0)
            {
                int lockedEntNum = mem.I16(client + 0x474);
                uint lockedVeh = mem.U32(T6GameMemory.Ent(lockedEntNum) + GL.gentity_t.vehicle);
                if (lockedVeh != 0 && Database.Memory.I32(VehicleDefs.Def(mem.I16(lockedVeh + VH.defIndex)) + VD.remoteControl) == 0)
                    continue;
            }

            int lastVis = mem.I32(info + 8);
            bool seenRecently = lastVis != 0 && unchecked(level_time - lastVis) <= 9999;
            int lastAttack = mem.I32(info + 0xc);
            bool attackedRecently = lastAttack != 0 && unchecked(level_time - lastAttack) <= 9999;
            float dx = mem.F32(info + 0x1c) - vx;
            float dy = mem.F32(info + 0x20) - vy;
            float dz = mem.F32(info + 0x24) - vz;
            float dist = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
            bool closeKnown = dist < 512.0f && unchecked(level_time - lastKnownPosTime) <= 9999;
            bool isGood = (seenRecently || attackedRecently || closeKnown) && level_time >= mem.I32(info + 0x14);

            if (isGood || !hasGoodEnemy)
            {
                int threat = Vehicle_UpdateSingleThreat(veh, candidate, dist);
                ushort favHandle = mem.U16(veh + VehThreatFavoriteEnemy);
                bool isFavorite = favHandle != 0 && candidate == sentientPool + (uint)(favHandle - 1) * SentientSize;
                if (threat != int.MinValue && (bestScore < threat || (!hasGoodEnemy && isGood) || isFavorite))
                {
                    bestScore = isFavorite ? 0x7ffffffe : threat;
                    bestEnt = otherEnt;
                    hasGoodEnemy = isGood;
                }
            }
        }

        mem.I32(veh + VehThreatHasThreateningEnemy) = hasGoodEnemy ? 1 : 0;
        uint selected = scriptTarget;
        if (scriptTarget == 0 || mem.F32(selfSentient + 0x48) <= (float)bestScore * VehThreatScoreToScriptScale)
            selected = bestEnt;
        Vehicle_SetSentientEnemy(selfSentient, selected, notify: true, resetThreatUpdate: true);
    }
}
