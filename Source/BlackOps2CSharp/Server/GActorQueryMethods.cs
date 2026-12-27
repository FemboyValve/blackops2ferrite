using System.Globalization;
using System.Numerics;
using T6.Content.Gsc;
using T6.Content.Loader;
using static T6.Content.Gsc.VarType;

namespace T6.Game;

// The Zombies actor query / state builtins (t6zm handlers; registered under the shared t6mp table keys the linker writes).
internal sealed partial class T6ServerGame
{
    void RegisterZombieActorQueryMethods()
    {
        Method(0x00844d80, (g, e) => g.ScrCmd_SetCharacterIndex(e));                         // t6zm 008430b0
        Method(0x00907420, (g, e) => g.ActorCmd_Teleport(e));                                // t6zm 00905800
        Method(0x00907710, (g, e) => g.ActorCmd_ForceTeleport(e));                           // t6zm 00905af0
        Method(0x009071e0, (g, e) => g.ActorCmd_CanSee(e));                                  // t6zm 009055c0
        Method(0x0090b100, (g, e) => g.ActorCmd_MayMoveToPoint(e));                          // t6zm 009094d0
        Method(0x0090b1d0, (g, e) => g.ActorCmd_MayMoveFromPointToPoint(e));                 // t6zm 009095a0
        Method(0x00908eb0, (g, e) => g.ActorCmd_GetNegotiationStartNode(e));                 // t6zm 00907290
        Method(0x009097e0, (g, e) => g.ActorCmd_NearNode(e));                                // t6zm 00907bc0
        Method(0x00909630, (g, e) => g.ActorCmd_IsInGoal(e));                                // t6zm 00907a10
        Method(0x00908e10, (g, e) => g.ActorCmd_CalcPathLength(e));                          // t6zm 009071f0
        Method(0x009099c0, (g, e) => g.ActorCmd_ClearEnemy(e));                              // t6zm 00907da0
        Method(0x009094d0, (g, e) => g.ActorCmd_ClearGoalVolume(e));                         // t6zm 009078b0
        Method(0x0090a430, (g, e) => g.ActorCmd_IsInScriptedState(e));                       // t6zm 00908800
        Method(0x009079d0, (g, e) => g.ActorCmd_AllowedStances(e));                          // t6zm 00905db0
        Method(0x00907ac0, (g, e) => g.ActorCmd_IsStanceAllowed(e));                         // t6zm 00905ea0
        Method(0x005b7690, (g, e) => g.ActorCmd_AllowPitchAngle(e));                         // t6zm 006bcea0
        Method(0x00906f80, (g, e) => g.ActorCmd_SetPitchOrient(e));                          // t6zm 00905360
        Method(0x00848de0, (g, e) => g.ScrCmd_SetPhysParams(e));                             // t6zm 00847900
        Method(0x00848f10, (g, e) => g.ScrCmd_SetPlayerCollision(e));                        // t6zm 00847a30
        Method(0x00848cc0, (g, e) => g.ScrCmd_Gib(e));                                       // t6zm 00847720
        Method(0x00844a00, (g, e) => g.ScrCmd_WorldToLocalCoords(e));                        // t6zm 00842d30
        Method(0x008448e0, (g, e) => g.ScrCmd_LocalToWorldCoords(e));                        // t6zm 00842c10
        Method(0x00858f40, (g, e) => g.ScrCmd_GetGroundEnt(e));                              // t6zm 00857ce0
        Method(0x0090af20, (g, e) => g.ActorCmd_SetFreeCameraLockOnAllowed(e));              // t6zm 009092f0
        Fn(0x00441740, g => g.GScr_LinkNodes());                                             // t6zm 00402040
        Fn(0x00446d00, g => g.GScr_UnlinkNodes());                                           // t6zm 0049dc30
        Fn(0x004e9820, g => g.GScr_NodesAreLinked());                                        // t6zm 005827b0
        Fn(0x008560b0, g => g.GScr_GetSnapshotIndexArray());                                 // t6zm 00854d40
        Fn(0x00856130, g => g.GScr_SnapshotAcknowledged());                                  // t6zm 00854dc0
        Fn(0x00858ae0, g => g.g_enableZombies = 1);                                          // t6zm 00857780 enablezombies
        Fn(0x00858ad0, g => g.g_enableZombies = 0);                                          // t6zm 00857770 disablezombies
    }

    // ===== t6zm 0061ed00: the method's entity (a class other than 0 is the object error "not an entity") =====
    uint GetEntityOfEntref(scr_entref_t entref)
    {
        if (entref.classnum != 0)
        {
            GscVm.Scr_ObjectError(inst, "not an entity");
            return 0;
        }
        return T6GameMemory.Ent(entref.entnum);
    }

    // ===== t6zm 008430b0: ScrCmd_SetCharacterIndex =====
    // A script mover (eType 6) keeps the index in the high byte of +72, an actor (eType 16) in the high byte of +6a.
    void ScrCmd_SetCharacterIndex(scr_entref_t entref)
    {
        uint ent = GetEntityOfEntref(entref);
        int index = GscVm.Scr_GetInt(inst, 0);
        int type = mem.I16(ent + GE.s_eType);
        if (type == 6)
            mem.U16(ent + 0x72) |= (ushort)((byte)index << 8);
        else if (type == 16)
            mem.U16(ent + 0x6a) |= (ushort)((byte)index << 8);
        else
            GscVm.Scr_Error(inst, $"SetCharacterIndex called on incompatible entity type {LinkEntityTypeNames[type]}\n", false);
    }

    // ===== t6zm 00905800: ActorCmd_Teleport =====
    // Refused (0) while a nearby teleport would leave the actor mid-stop, or when the first player's eye could see either
    // end of a far teleport; a far one also toggles the no-lerp flag.
    void ActorCmd_Teleport(scr_entref_t entref)
    {
        uint actor = Actor_ScriptMethodOwner(entref);
        uint ent = mem.U32(actor + 4);
        float[] position = new float[3], angles = new float[3];
        GscVm.Scr_GetVector(inst, 0, position);
        bool hasAngles = GscVm.Scr_GetNumParam(inst) > 1;
        if (hasAngles)
            GscVm.Scr_GetVector(inst, 1, angles);
        float distanceSq = TeleportDistanceSq(ent, position);
        if (mem.U32(ent + GL.gentity_t.tagInfo) != 0)
            mem.U32(ent + GE.s_eFlags) ^= 2;                                                   // 00905963
        else if (!(distanceSq > 100f))
        {
            if (Actor_HasPath(actor) && mem.I32(actor + 0x930) != 0)                            // 00905ab9 004cb0b0
            {
                GscVm.Scr_AddInt(inst, 0);
                return;
            }
        }
        else
        {
            uint player = G_FindClassname(0, scr_const["player"]);                             // 009058ef 0065f370
            if (player != 0 && mem.U32(player + GL.gentity_t.sentient) != 0)
            {
                float[] eye = Sentient_GetEye(mem.U32(player + GL.gentity_t.sentient));          // 0090590b 00495110
                int playerNumber = mem.I32(player + GE.s_number);
                if (PointCouldSeeSpawn(eye, position, playerNumber, entref.entnum) ||
                    PointCouldSeeSpawn(eye, ReadVec(ent + GE.r_currentOrigin), playerNumber, entref.entnum))
                {
                    GscVm.Scr_AddInt(inst, 0);
                    return;
                }
            }
            if (distanceSq > 16384f)
                mem.U32(ent + GE.s_eFlags) ^= 2;
        }
        Actor_TeleportTail(actor, ent, position, hasAngles ? angles : null, distanceSq, scriptOrient: true);
    }

    // ===== t6zm 00905af0: ActorCmd_ForceTeleport =====
    void ActorCmd_ForceTeleport(scr_entref_t entref)
    {
        uint actor = Actor_ScriptMethodOwner(entref);
        uint ent = mem.U32(actor + 4);
        float[] position = new float[3], angles = new float[3];
        GscVm.Scr_GetVector(inst, 0, position);
        bool hasAngles = GscVm.Scr_GetNumParam(inst) > 1;
        if (hasAngles)
            GscVm.Scr_GetVector(inst, 1, angles);
        float distanceSq = TeleportDistanceSq(ent, position);
        if (mem.U32(ent + GL.gentity_t.tagInfo) != 0)
            mem.U32(ent + GE.s_eFlags) ^= 2;
        Actor_TeleportTail(actor, ent, position, hasAngles ? angles : null, distanceSq, scriptOrient: false);
    }

    float TeleportDistanceSq(uint ent, float[] position)
    {
        float dy = mem.F32(ent + GE.r_currentOrigin + 4) - position[1];
        float dx = mem.F32(ent + GE.r_currentOrigin) - position[0];
        float dz = mem.F32(ent + GE.r_currentOrigin + 8) - position[2];
        return (dy * dy + dx * dx) + dz * dz;
    }

    // 00905967..00905ab6 / 00905bae..00905cc2: the shared teleport publication.
    void Actor_TeleportTail(uint actor, uint ent, float[] position, float[]? angles, float distanceSq, bool scriptOrient)
    {
        G_SetOrigin(ent, position);                                                             // 0090596d 005bb170
        for (uint k = 0; k < 12; k += 4)
        {
            mem.F32(actor + 0x1b9c + k) = 0f;                                                   // Physics.vVelocity
            mem.F32(actor + 0x1bbc + k) = 0f;                                                   // Physics.vWishDelta
        }
        if (mem.U8(actor + 0x9d8) != 0 && (!Actor_PointAtGoalPosition(position, actor + 0xb34) || distanceSq > 100f))
        {
            mem.U8(actor + 0x9d8) = 0;                                                          // combat.useEnemyGoal
            Actor_UpdateGoalPos(actor);                                                         // 009059dc 0045fba0
        }
        if (angles != null)
        {
            G_SetAngle(ent, angles);                                                            // 009059ef 005ecfc0
            float pitch = mem.F32(ent + GE.r_currentAngles), yaw = mem.F32(ent + GE.r_currentAngles + 4);
            Actor_SetDesiredAngles(actor + 0x1b4, pitch, yaw);                                  // CodeOrient 004d0620
            if (scriptOrient && mem.I32(actor + 0x1c4) == 1)
                Actor_SetDesiredAngles(actor + 0x1c4, mem.F32(ent + GE.r_currentAngles), mem.F32(ent + GE.r_currentAngles + 4));
            Actor_SetMotionLookAngles(actor, mem.F32(ent + GE.r_currentAngles), mem.F32(ent + GE.r_currentAngles + 4)); // 004ef890
        }
        if (mem.U32(mem.U32(actor + 4) + GL.gentity_t.tagInfo) == 0 && distanceSq > 100f)
        {
            uint sentient = mem.U32(actor + 8);
            mem.U8(sentient + 0x70) = 0;                                                        // 0069dd80 bNearestNodeValid
            Actor_ClearPath(actor);                                                             // 0054b450
            Sentient_NearestNode(sentient);                                                     // 005f87d0
        }
        GscVm.Scr_AddInt(inst, 1);
    }

    // t6zm 00566f00 (Actor_PointAtGoal) over a vector that is not in game memory. Both COMISS comparisons admit unordered.
    bool Actor_PointAtGoalPosition(float[] point, uint goal)
    {
        float z = point[2] - mem.F32(goal + 8), height = mem.F32(goal + 0x1c);
        if (z * z > height * height) return false;
        float y = mem.F32(goal + 4) - point[1];
        float x = mem.F32(goal) - point[0], radius = mem.F32(goal + 0x18);
        if (y * y + x * x > radius * radius) return false;
        uint volume = mem.U32(goal + 0x24);
        return volume == 0 || SV_EntityContact(point, point, volume);
    }

    // ===== t6zm 0065f370: G_Find(from, FOFS(classname), value) =====
    // The next in-use entity after from (0: the first) whose classname is the string; 0 past level.num_entities.
    uint G_FindClassname(uint from, ushort value)
    {
        for (int number = from == 0 ? 0 : T6GameMemory.EntNum(from) + 1; number < level_num_entities; ++number)
        {
            uint ent = T6GameMemory.Ent(number);
            if (mem.U8(ent + GE.r_inuse) == 0) continue;
            ushort name = mem.U16(ent + GE.classname);
            if (name != 0 && name == value) return ent;
        }
        return 0;
    }

    // ===== t6zm 005b5ed0: PointCouldSeeSpawn(eye, spawn, passEnt0, passEnt1) =====
    // Within the fog's opaque distance, a sight trace from the eye to any of 11 points of the actor box (-15 -15 0)..(15 15 72)
    // around the spawn that is not blocked (mask 0x1801, no static models / locational) means it could be seen.
    static readonly float[] SpawnVisibilityPoints =
    [
        0.5f, 0.5f, 0.8f, 0.5f, 0.5f, 0.5f, 0.5f, 0.5f, 0.2f, 0f, 0f, 1f, 0f, 1f, 1f, 1f, 1f, 1f,
        1f, 0f, 1f, 1f, 0f, 0f, 1f, 1f, 0f, 0f, 1f, 0f, 0f, 0f, 0f,
    ];

    bool PointCouldSeeSpawn(float[] eye, ReadOnlySpan<float> spawn, int passEntity0, int passEntity1)
    {
        float dx = eye[0] - spawn[0], dy = eye[1] - spawn[1], dz = eye[2] - spawn[2];
        if ((dy * dy + dx * dx) + dz * dz > LevelF32(GL.level_locals_t.fFogOpaqueDistSqrd))
            return false;
        var context = new SightContext(0x1801, passEntity0, passEntity1, StaticModels: false, Locational: false);
        int hit = 0;
        float[] point = new float[3];
        for (int i = 0; i < 33; i += 3)
        {
            point[0] = (15f - -15f) * SpawnVisibilityPoints[i] + (spawn[0] + -15f);
            point[1] = (15f - -15f) * SpawnVisibilityPoints[i + 1] + (spawn[1] + -15f);
            point[2] = (72f - 0f) * SpawnVisibilityPoints[i + 2] + (spawn[2] + 0f);
            SV_SightTracePoint(ref hit, eye, point, context);                                   // 005b5fec 004cadc0
            if (hit == 0)
                return true;
        }
        return false;
    }

    // ===== t6zm 009055c0: ActorCmd_CanSee =====
    void ActorCmd_CanSee(scr_entref_t entref)
    {
        uint actor = Actor_ScriptMethodOwner(entref);
        uint ent = Scr_GetEntity(0);                                                            // 009055f9 0069ae80
        int latency;
        if (GscVm.Scr_GetNumParam(inst) > 1)
            latency = GscVm.Scr_GetInt(inst, 1);
        else
        {
            latency = mem.I32(actor + 0x4c8);                                                   // sight.latency
            if (latency < 250) latency = 250;
        }
        uint sentient = mem.U32(ent + GL.gentity_t.sentient);
        bool visible = sentient != 0
            ? Actor_CanSeeSentient(actor, sentient, latency)                                   // 0090563c 00638900
            : Actor_CanSeeEntity(actor, ent);                                                   // 00905654 00553190
        GscVm.Scr_AddInt(inst, visible ? 1 : 0);
    }

    // ===== t6zm 00553190: Actor_CanSeeEntity =====
    // The busy field of view (+4c4) unless the actor is not busy (+a50 0) or the entity is its target (+3fc).
    bool Actor_CanSeeEntity(uint actor, uint ent)
    {
        float fov = mem.I32(actor + 0xa50) != 0 && (ent == 0 || Actor_GetTargetEntity(actor) != ent)
            ? mem.F32(actor + 0x4c4) : mem.F32(actor + 0x3fc);
        return Actor_CanSeeEntityEx(actor, ent, fov, mem.F32(actor + 0x400));                  // 005531d8 005c4ed0
    }

    // ===== t6zm 009094d0: ActorCmd_MayMoveToPoint =====
    void ActorCmd_MayMoveToPoint(scr_entref_t entref)
    {
        uint actor = Actor_ScriptMethodOwner(entref);
        float[] end = new float[3];
        GscVm.Scr_GetVector(inst, 0, end);
        bool checkDrop = GscVm.Scr_GetNumParam(inst) <= 1 || GscVm.Scr_GetInt(inst, 1) != 0;
        if (mem.U32(mem.U32(actor + 4) + GL.gentity_t.tagInfo) == 0)
        {
            // 00909563 00420de0: the sentient's entity origin.
            float[] start = ReadVec(mem.U32(mem.U32(actor + 8)) + GE.r_currentOrigin);
            if (MayMove_TraceCheck(actor, start, end, true, checkDrop))
            {
                mem.I32(actor + 0x990) = level_time;                                            // navigation.mayMoveTime
                GscVm.Scr_AddInt(inst, 1);
                return;
            }
        }
        GscVm.Scr_AddInt(inst, 0);
    }

    // ===== t6zm 009095a0: ActorCmd_MayMoveFromPointToPoint =====
    void ActorCmd_MayMoveFromPointToPoint(scr_entref_t entref)
    {
        uint actor = Actor_ScriptMethodOwner(entref);
        float[] start = new float[3], end = new float[3];
        GscVm.Scr_GetVector(inst, 0, start);
        GscVm.Scr_GetVector(inst, 1, end);
        bool checkDrop = GscVm.Scr_GetNumParam(inst) <= 2 || GscVm.Scr_GetInt(inst, 2) != 0;
        if (mem.U32(mem.U32(actor + 4) + GL.gentity_t.tagInfo) == 0 && MayMove_TraceCheck(actor, start, end, false, checkDrop))
        {
            mem.I32(actor + 0x990) = level_time;
            GscVm.Scr_AddInt(inst, 1);
            return;
        }
        GscVm.Scr_AddInt(inst, 0);
    }

    // ===== t6zm 00909340: MayMove_TraceCheck (actor @ESI, end @EDI, start, allowStartSolid, checkDrop) =====
    // A point trace 48 units above / below the end must not be all solid; with checkDrop the ground found there may lie at most
    // 32 below the start; then Path_PredictionTrace with the actor's step (10 prone, else 18).
    bool MayMove_TraceCheck(uint actor, float[] start, float[] end, bool allowStartSolid, bool checkDrop)
    {
        uint ent = mem.U32(actor + 4);
        int number = mem.I32(ent + GE.s_number);
        uint traceMask = mem.U32(actor + 0x1bf8);                                               // Physics.iTraceMask
        Vector3 top = new(end[0], end[1], end[2] + 48f), bottom = new(end[0], end[1], end[2] - 48f);
        T6Trace trace = GTraceWorld.HandlerTrace(top, Vector3.Zero, Vector3.Zero, bottom, number, traceMask | 0xa000); // 006f0360
        if (trace.AllSolid)
            return false;
        float step = mem.U8(actor + 0x1bf4) != 0 ? 10f : 18f;                                    // Physics.prone
        if (checkDrop)
        {
            float ground = (bottom.Z - top.Z) * trace.Fraction + top.Z;
            if (start[2] - ground > 32f)
                return false;
        }
        return Path_PredictionTrace(new(start[0], start[1], start[2]), new(end[0], end[1], end[2]), number,
            traceMask | 0x8004, out _, step, allowStartSolid, 0f, 0f, false, false);             // 009094b8 0060af00 (GActorTeamMove.cs)
    }

    // ===== t6zm 00907290: ActorCmd_GetNegotiationStartNode =====
    // With a path through a negotiation (00582720), the node of its negotiation point; nothing otherwise.
    void ActorCmd_GetNegotiationStartNode(scr_entref_t entref)
    {
        uint actor = Actor_ScriptMethodOwner(entref);
        if (!(mem.I16(actor + 0x8c0) > 0 && mem.I16(actor + 0x8c6) > 0))
            return;
        int negotiation = mem.I16(actor + 0x8c6);
        Scr_AddNode(mem.I32(actor + 0x558 + (uint)(negotiation * 0x1c)));                      // 009072f1 0054d090
    }

    // ===== t6zm 00907bc0: ActorCmd_NearNode =====
    void ActorCmd_NearNode(scr_entref_t entref)
    {
        uint actor = Actor_ScriptMethodOwner(entref);
        uint node = Scr_GetPathnode(0);                                                         // 00907bfa 004f3440
        GscVm.Scr_AddInt(inst, Actor_PointNearNode(mem.U32(actor + 4) + GE.r_currentOrigin, node) ? 1 : 0); // 0045dcb0
    }

    // ===== t6zm 00907a10: ActorCmd_IsInGoal =====
    void ActorCmd_IsInGoal(scr_entref_t entref)
    {
        uint actor = Actor_ScriptMethodOwner(entref);
        float[] point = new float[3];
        GscVm.Scr_GetVector(inst, 0, point);
        GscVm.Scr_AddInt(inst, Actor_PointAtGoalPosition(point, actor + 0xb34) ? 1 : 0);      // 00907a64 00566f00
    }

    // ===== t6zm 009071f0: ActorCmd_CalcPathLength =====
    // Finds a path to the point (Actor_FindPath 006573b0, negotiation links by species) and answers its point count.
    void ActorCmd_CalcPathLength(scr_entref_t entref)
    {
        uint actor = Actor_ScriptMethodOwner(entref);
        float[] point = new float[3];
        GscVm.Scr_GetVector(inst, 0, point);                                                    // 0090722e 00584310
        uint goal = ActorStackVector(point);                                                    // the caller's stack vec3_t
        Actor_FindPath(actor, goal, 0, mem.I32(actor + 0xc) != 1);                              // 00907250 006573b0
        GscVm.Scr_AddInt(inst, Actor_HasPathLength(actor) ? mem.I16(actor + 0x8c0) : 0);       // 00441700
    }

    // ===== t6zm 00907da0: ActorCmd_ClearEnemy =====
    // The target's last-known time is forgotten, the script-assigned enemy handle (+40) released when it is the target, then
    // Sentient_SetEnemy(none, notify).
    void ActorCmd_ClearEnemy(scr_entref_t entref)
    {
        uint actor = Actor_ScriptMethodOwner(entref);
        uint target = Actor_GetTargetSentient(actor);                                           // 00907dd4 004ced90
        if (target != 0)
        {
            mem.I32(Actor_SentientInfo(actor, target) + 0x10) = 0;
            mem.I32(actor + 0x42c) = 0;
        }
        uint sentient = mem.U32(actor + 8);
        ushort handle = mem.U16(sentient + 0x40);
        if (handle != 0 && Actor_GetTargetEntity(actor) == T6GameMemory.Ent(handle - 1))      // 00907e30 006bb690
            EntHandle_SetEnt(sentient + 0x40, 0);                                               // 00907e42 005ab590
        Sentient_SetEnemy(sentient, 0, true, false);                                            // 00907e50 004b51b0
    }

    // ===== t6zm 009078b0: ActorCmd_ClearGoalVolume =====
    void ActorCmd_ClearGoalVolume(scr_entref_t entref)
    {
        uint actor = Actor_ScriptMethodOwner(entref);
        mem.U32(actor + 0xb84) = 0;                                                             // scriptGoal.volume
    }

    // ===== t6zm 00908800: ActorCmd_IsInScriptedState (004ba5c0: AIS_SCRIPTEDANIM or AIS_NEGOTIATION in the stack) =====
    void ActorCmd_IsInScriptedState(scr_entref_t entref)
    {
        uint actor = Actor_ScriptMethodOwner(entref);
        GscVm.Scr_AddInt(inst, Actor_IsInStateStack(actor, 9) || Actor_IsInStateStack(actor, 11) ? 1 : 0);
    }

    // Stand / crouch / prone as the allowed-stance bits 1 / 2 / 4 (0 an unknown name).
    int Actor_StanceBit(uint token) =>
        token == scr_const["stand"] ? 1 : token == scr_const["crouch"] ? 2 : token == scr_const["prone"] ? 4 : 0;

    // ===== t6zm 00905db0: ActorCmd_AllowedStances =====
    void ActorCmd_AllowedStances(scr_entref_t entref)
    {
        uint actor = Actor_ScriptMethodOwner(entref);
        int count = (int)GscVm.Scr_GetNumParam(inst);
        mem.I32(actor + 0x500) = 0;
        for (int i = 0; i < count; ++i)
        {
            uint token = GscVm.Scr_GetConstString(inst, (uint)i);
            int bit = Actor_StanceBit(token);
            if (bit != 0)
                mem.I32(actor + 0x500) |= bit;
            else
                GscVm.Scr_Error(inst, $"invalid stance '{S(sl.SL_ConvertToString(token))}' in allowedStances()\n", false);
        }
        if (mem.I32(actor + 0x500) == 0)
        {
            mem.I32(actor + 0x500) = 7;
            GscVm.Scr_Error(inst, "no allowed stances given", false);
        }
    }

    // ===== t6zm 00905ea0: ActorCmd_IsStanceAllowed =====
    // The stance against the allowed stances, narrowed by the path's (or, without a path, the claimed node the actor is at).
    void ActorCmd_IsStanceAllowed(scr_entref_t entref)
    {
        uint actor = Actor_ScriptMethodOwner(entref);
        uint token = GscVm.Scr_GetConstString(inst, 0);
        int stance = Actor_StanceBit(token);
        if (stance == 0)
            GscVm.Scr_Error(inst, $"invalid stance '{S(sl.SL_ConvertToString(token))}' in isStanceAllowed()\n", false);
        int allowed = 7;
        if (Actor_HasPath(actor))
            allowed = Path_AllowedStancesForPath(actor + 0x540);                                // 00905f4f 0064deb0
        else
        {
            uint claimed = mem.U32(mem.U32(actor + 8) + 0x64);
            if (claimed != 0 && Actor_PointNearNode(mem.U32(actor + 4) + GE.r_currentOrigin, claimed))
                allowed = Path_AllowedStancesForNode(claimed);                                  // 00905f79 0062cb30
        }
        int actorAllowed = mem.I32(actor + 0x500);
        int mask = actorAllowed & allowed;
        if (mask == 0)
            mask = actorAllowed;
        GscVm.Scr_AddInt(inst, (stance & mask) != 0 ? 1 : 0);
    }

    // ===== t6zm 0062cb30: Path_AllowedStancesForNode (spawnflags 4 no stand, 8 no crouch, 0x10 no prone) =====
    int Path_AllowedStancesForNode(uint node)
    {
        uint flags = Database.Memory.U32(node + 4);
        int stances = (flags & 4) != 0 ? 6 : 7;
        if ((flags & 8) != 0) stances &= ~2;
        if ((flags & 0x10) != 0) stances &= ~4;
        return stances;
    }

    // ===== t6zm 0064deb0: Path_AllowedStancesForPath =====
    // From the last point (one earlier when it is not the final goal), back to the negotiation point, the first point on a node
    // whose type is outside 0x183dfc decides; a path wholly on such node types allows every stance.
    int Path_AllowedStancesForPath(uint path)
    {
        int i = mem.I16(path + 0x380) - 1;
        uint last = path + (uint)(i * 0x1c);
        if (!(mem.F32(path + 0x3e4) == mem.F32(last) && mem.F32(path + 0x3e8) == mem.F32(last + 4) &&
            mem.F32(path + 0x3ec) == mem.F32(last + 8)))
            --i;
        int negotiation = mem.I16(path + 0x386);
        bool CoverType(int point)
        {
            int node = mem.I32(path + (uint)(point * 0x1c) + 0x18);
            return node < 0 || ((1 << (Database.Memory.I32(PathNodeAt(PathNodes, node)) & 31)) & 0x183dfc) != 0;
        }
        while (i >= negotiation && CoverType(i))
            --i;
        if (i < negotiation)
        {
            i = mem.I16(path + 0x380) - 1;
            if (CoverType(i))
                return 7;
        }
        return Path_AllowedStancesForNode(PathNodeAt(PathNodes, mem.I32(path + (uint)(i * 0x1c) + 0x18)));
    }

    // ===== t6zm 006bcea0: ActorCmd_AllowPitchAngle =====
    void ActorCmd_AllowPitchAngle(scr_entref_t entref)
    {
        uint actor = Actor_ScriptMethodOwner(entref);
        mem.I32(actor + 0x198) = GscVm.Scr_GetInt(inst, 0) != 0 ? 1 : 0;                      // orientation.allowPitchAngle
    }

    // ===== t6zm 00905360: ActorCmd_SetPitchOrient (ProneInfo prone + orientPitch) =====
    void ActorCmd_SetPitchOrient(scr_entref_t entref)
    {
        uint actor = Actor_ScriptMethodOwner(entref);
        mem.U16(actor + 0x229) = 0x101;
    }

    // ===== t6zm 00847900: ScrCmd_SetPhysParams(radius, minZ, maxZ) =====
    // Zombies only, on an AI: the entity box (-r -r minZ)..(r r maxZ), copied into the actor's physics box.
    void ScrCmd_SetPhysParams(scr_entref_t entref)
    {
        if ((env_.SessionModeState() & 0x10) == 0)                                              // 00847905 00404600(4)
        {
            GscVm.Scr_Error(inst, "Invalid call to SetPhysParams()\n", false);
            return;
        }
        uint ent = GetEntityOfEntref(entref);
        if (mem.U32(ent + GL.gentity_t.actor) == 0)
            GscVm.Scr_Error(inst, "setphysparams must be called on an AI only.", false);
        float radius = (float)GscVm.Scr_GetFloat(inst, 0);
        float minZ = (float)GscVm.Scr_GetFloat(inst, 1);
        float maxZ = (float)GscVm.Scr_GetFloat(inst, 2);
        mem.F32(ent + GE.r_mins) = -radius;
        mem.F32(ent + GE.r_mins + 4) = -radius;
        mem.F32(ent + GE.r_mins + 8) = minZ;
        mem.F32(ent + GE.r_maxs) = radius;
        mem.F32(ent + GE.r_maxs + 4) = radius;
        mem.F32(ent + GE.r_maxs + 8) = maxZ;
        uint actor = mem.U32(ent + GL.gentity_t.actor);
        for (uint k = 0; k < 12; k += 4)
        {
            mem.U32(actor + 0x1bdc + k) = mem.U32(ent + GE.r_mins + k);                         // Physics.vMins
            mem.U32(actor + 0x1be8 + k) = mem.U32(ent + GE.r_maxs + k);                         // Physics.vMaxs
        }
    }

    // ===== t6zm 00847a30: ScrCmd_SetPlayerCollision =====
    // eFlags2 0x1000000 (no player collision) cleared to collide, set otherwise; a client's playerState too.
    void ScrCmd_SetPlayerCollision(scr_entref_t entref)
    {
        uint ent = GetEntityOfEntref(entref);
        bool collide = GscVm.Scr_GetInt(inst, 0) != 0;
        if (collide) mem.U32(ent + 8) &= 0xfeffffff;
        else mem.U32(ent + 8) |= 0x1000000;
        uint client = mem.U32(ent + GE.client);
        if (client == 0) return;
        if (collide) mem.U32(client + GL.playerState_s.eFlags2) &= 0xfeffffff;
        else mem.U32(client + GL.playerState_s.eFlags2) |= 0x1000000;
    }

    // ===== t6zm 00847720: ScrCmd_Gib(type, tags) =====
    // Event 0xe9 with the gib tags (each int 0..7 a bit) and the type ("freeze" 0x100, "up" 0x200).
    void ScrCmd_Gib(scr_entref_t entref)
    {
        uint ent = GetEntityOfEntref(entref);
        uint type = GscVm.Scr_GetConstString(inst, 0);
        int parm = type == scr_const["freeze"] ? 0x100 : type == scr_const["up"] ? 0x200 : 0;
        if (GscVm.Scr_GetPointerType(inst, 1) != (int)VAR_ARRAY)
            GscVm.Scr_ParamError(inst, 1, $"Parameter ({GscVm.Scr_GetTypeName(inst, 1)}) must be an array");
        uint array = GscVm.Scr_GetObject(inst, 1);
        var glob = inst.gScrVarGlob;
        int index = 0;
        for (uint child = glob.objectVariableChildren[array].firstChild; child != 0; child = glob.childVariableValue[child].nextSibling)
        {
            ref ChildVariableValue value = ref glob.childVariableValue[child];
            if (value.type != (int)VAR_INTEGER)                                                // 008477cd: the whole type byte
                GscVm.Scr_Error(inst, $"Array passed to gib contained member [{index}] - valid types are int.", false);
            else
            {
                uint tag = value.u;
                if (tag > 7)
                {
                    GscVm.Scr_Error(inst, "Gib tag array passed to 'Gib' contains value out of range 0 -> 7", false);
                    return;
                }
                parm |= 1 << (int)tag;
            }
            ++index;
        }
        G_AddEvent(ent, 0xe9, parm);                                                            // 0084781c 005970c0
    }

    // ===== t6zm 00842d30: ScrCmd_WorldToLocalCoords =====
    void ScrCmd_WorldToLocalCoords(scr_entref_t entref)
    {
        uint ent = GetEntityOfEntref(entref);
        float[] world = new float[3];
        GscVm.Scr_GetVector(inst, 0, world);
        Span<float> axis = stackalloc float[9];
        GscBuiltinsCommon.AnglesToAxis(ReadVec(ent + GE.r_currentAngles), axis);                // 00842d7d 00429360
        // 0061dec0 MatrixTransposeTransformVector43: the offset from the origin onto each axis.
        float x = world[0] - mem.F32(ent + GE.r_currentOrigin);
        float y = world[1] - mem.F32(ent + GE.r_currentOrigin + 4);
        float z = world[2] - mem.F32(ent + GE.r_currentOrigin + 8);
        float[] local =
        [
            (axis[1] * y + axis[0] * x) + axis[2] * z,
            (axis[4] * y + axis[3] * x) + axis[5] * z,
            (axis[7] * y + axis[6] * x) + axis[8] * z,
        ];
        GscVm.Scr_AddVector(inst, local);
    }

    // ===== t6zm 00842c10: ScrCmd_LocalToWorldCoords =====
    void ScrCmd_LocalToWorldCoords(scr_entref_t entref)
    {
        uint ent = GetEntityOfEntref(entref);
        float[] local = new float[3];
        GscVm.Scr_GetVector(inst, 0, local);
        Span<float> axis = stackalloc float[9];
        GscBuiltinsCommon.AnglesToAxis(ReadVec(ent + GE.r_currentAngles), axis);                // 00842c5d 00429360
        float[] world =
        [
            ((axis[3] * local[1] + axis[0] * local[0]) + axis[6] * local[2]) + mem.F32(ent + GE.r_currentOrigin),
            mem.F32(ent + GE.r_currentOrigin + 4) + ((axis[4] * local[1] + axis[1] * local[0]) + axis[7] * local[2]),
            mem.F32(ent + GE.r_currentOrigin + 8) + ((axis[5] * local[1] + axis[2] * local[0]) + axis[8] * local[2]),
        ];
        GscVm.Scr_AddVector(inst, world);
    }

    // ===== t6zm 00857ce0: ScrCmd_GetGroundEnt =====
    // A client's playerState ground entity, else the entity state's; an in-use entity below 0x3ff is returned.
    void ScrCmd_GetGroundEnt(scr_entref_t entref)
    {
        uint ent = GetEntityOfEntref(entref);
        uint client = mem.U32(ent + GE.client);
        int ground = client != 0 ? mem.I32(client + GL.playerState_s.groundEntityNum) : mem.I16(ent + GE.s_groundEntityNum);
        if (ground >= 0x3ff) return;
        uint groundEnt = T6GameMemory.Ent(ground);
        if (mem.U8(groundEnt + GE.r_inuse) != 0)
            Scr_AddEntity(groundEnt);                                                           // 00857d29 0055b500
    }

    // ===== t6zm 009092f0: ActorCmd_SetFreeCameraLockOnAllowed (the actor entity's +64) =====
    void ActorCmd_SetFreeCameraLockOnAllowed(scr_entref_t entref)
    {
        uint actor = Actor_ScriptMethodOwner(entref);
        mem.I32(mem.U32(actor + 4) + 0x64) = GscVm.Scr_GetInt(inst, 0) != 0 ? 1 : 0;
    }

    // ===== t6zm 00402040 / 0049dc30 / 005827b0 (server 007b7690 / 007b7780 / 007b7870): linknodes / unlinknodes / nodesarelinked =====
    void GScr_LinkNodes()
    {
        uint nodeFrom = Scr_GetPathnode(0);
        uint nodeTo = Scr_GetPathnode(1);
        XMemory zone = Database.Memory;
        int fromType = zone.I32(nodeFrom + (uint)L.pathnode_constant_t.type);
        int toType = zone.I32(nodeTo + (uint)L.pathnode_constant_t.type);
        bool isZombies = (env_.SessionModeState() & 0x10) != 0;
        if ((isZombies && (fromType == 0x11 || toType == 0x11)) || fromType == 0 || toType == 0)
            return;
        if ((zone.U32(nodeFrom + (uint)L.pathnode_constant_t.spawnflags) & 0x4000u) != 0 ||
            (zone.U32(nodeTo + (uint)L.pathnode_constant_t.spawnflags) & 0x4000u) != 0)
        {
            uint o1 = nodeFrom + (uint)L.pathnode_constant_t.vOrigin;
            uint o2 = nodeTo + (uint)L.pathnode_constant_t.vOrigin;
            string error = string.Format(
                CultureInfo.InvariantCulture,
                "Attempt to link to either a dynamically spawned node, or a node that is associated with one failed. n1 ({0:0.00}, {1:0.00}, {2:0.00}) n2 ({3:0.00}, {4:0.00}, {5:0.00})",
                zone.F32(o1), zone.F32(o1 + 4), zone.F32(o1 + 8),
                zone.F32(o2), zone.F32(o2 + 4), zone.F32(o2 + 8));
            GscVm.Scr_Error(inst, error, false);
            return;
        }
        Path_ResizedLinksAdd(nodeFrom, nodeTo);
    }

    void GScr_UnlinkNodes()
    {
        uint nodeFrom = Scr_GetPathnode(0);
        uint nodeTo = Scr_GetPathnode(1);
        XMemory zone = Database.Memory;
        int fromType = zone.I32(nodeFrom + (uint)L.pathnode_constant_t.type);
        int toType = zone.I32(nodeTo + (uint)L.pathnode_constant_t.type);
        bool isZombies = (env_.SessionModeState() & 0x10) != 0;
        if ((isZombies && (fromType == 0x11 || toType == 0x11)) || fromType == 0 || toType == 0)
            return;
        if ((zone.U32(nodeFrom + (uint)L.pathnode_constant_t.spawnflags) & 0x4000u) != 0 ||
            (zone.U32(nodeTo + (uint)L.pathnode_constant_t.spawnflags) & 0x4000u) != 0)
        {
            uint o1 = nodeFrom + (uint)L.pathnode_constant_t.vOrigin;
            uint o2 = nodeTo + (uint)L.pathnode_constant_t.vOrigin;
            string error = string.Format(
                CultureInfo.InvariantCulture,
                "Attempt to unlink from either a dynamically spawned node, or a node that is associated with one failed. n1 ({0:0.00}, {1:0.00}, {2:0.00}) n2 ({3:0.00}, {4:0.00}, {5:0.00})",
                zone.F32(o1), zone.F32(o1 + 4), zone.F32(o1 + 8),
                zone.F32(o2), zone.F32(o2 + 4), zone.F32(o2 + 8));
            GscVm.Scr_Error(inst, error, false);
            return;
        }
        Path_ResizedLinksRemove(nodeFrom, nodeTo);
    }

    void GScr_NodesAreLinked()
    {
        uint nodeFrom = Scr_GetPathnode(0);
        uint nodeTo = Scr_GetPathnode(1);
        GscVm.Scr_AddInt(inst, Path_AreNodesLinked(nodeFrom, nodeTo));
    }

    // ===== t6zm 00854d40 / 00854dc0: getsnapshotindexarray / snapshotacknowledged =====
    // Per client slot, an active client's (state 5) next snapshot index (client+18 + 1) compared against its acknowledged
    // index (client+5140), plus a level.time + 1000 timeout; the server's netchan snapshot sequence fields are not owned.
    // Recomp Scr_GetSnapshotIndexArray 005e78d0: an array of com_maxclients entries, each an active client's (state 5) netchan
    // outgoingSequence + 1 (undefined for any other slot), then one more entry: level.time + 1000. The port's message number of a
    // client is client_t.latency.OutgoingSequence (SvClientLatency.cs: the counter the netchan sequence follows).
    void GScr_GetSnapshotIndexArray()
    {
        GscVm.Scr_MakeArray(inst);
        int maxClients = Math.Min(DvarInt("com_maxclients"), svs_clients.Length);
        for (int i = 0; i < maxClients; ++i)
        {
            client_t client = svs_clients[i];
            if (client.state == 5) GscVm.Scr_AddInt(inst, unchecked(client.latency.OutgoingSequence + 1));
            else GscVm.Scr_AddUndefined(inst);
            GscVm.Scr_AddArray(inst);
        }
        GscVm.Scr_AddInt(inst, unchecked(level_time + 1000));
        GscVm.Scr_AddArray(inst);
    }

    // Recomp Scr_SnapshotAcknowledged 005e7a60: the parameter is an array (else "Parameter (%s) must be an array"). Entries below 0x12 are
    // per-client snapshot indices: an active client whose messageAcknowledge is still below its entry is not acknowledged (result
    // undefined); the entry at 0x12 and above is the timeout and, once level.time has reached it, makes the answer true again. The result
    // is 1 otherwise. The elements are read by their index key; a missing key counts as undefined (retail creates it undefined).
    void GScr_SnapshotAcknowledged()
    {
        if (GscVm.Scr_GetPointerType(inst, 0) != (int)VAR_ARRAY)
        {
            GscVm.Scr_ParamError(inst, 0, $"Parameter ({GscVm.Scr_GetTypeName(inst, 0)}) must be an array");
            return;
        }
        uint parent = GscVm.Scr_GetObject(inst, 0);
        uint count = inst.gScrVarGlob.objectVariableValue[parent].u_f_next;
        bool acknowledged = true;
        for (uint i = 0; count != 0 && i < count; ++i)
        {
            uint child = GscVariable.FindVariable(inst, parent, (i + 0xff800000u) & 0xffffff);
            if (child == 0) continue;
            ref var value = ref inst.gScrVarGlob.childVariableValue[child];
            if (value.type != (byte)VAR_INTEGER) continue;
            int entry = unchecked((int)value.u);
            if (i < 0x12)
            {
                if (i < (uint)svs_clients.Length && svs_clients[i].state == 5 && entry < svs_clients[i].latency.LastAcknowledgedSequence)
                    acknowledged = false;
            }
            else if (entry <= level_time) acknowledged = true;
        }
        if (acknowledged) GscVm.Scr_AddInt(inst, 1);
        else GscVm.Scr_AddUndefined(inst);
    }
}
