using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

// The actor's goal pathing: Actor_FindPathToGoal (t6zm 006d31c0) and its owners. actor_t offsets are the shared
// MP/ZM layout (navigation.Path +540, combat +9bc.., goal.codeGoal +b34, goal.scriptGoal +b60); path nodes live in
// zone memory (Database.Memory). Every owner below was transcribed from the ZM disassembly at the cited address,
// with the MP reconstruction (actor.cpp / source_part03/04.cpp) as the reading of the same source.
internal sealed partial class T6ServerGame
{
    const uint ActorCodeGoal = 0xb34;
    const float ActorNearNodeDist = 15f;                                                        // c7b948

    // A native stack vec3_t a script method hands to an owner reading game memory (one live at a time).
    const uint ActorStackVectorAddress = 0x7fcff000;
    bool actorStackMapped;
    uint ActorStackVector(float[] v)
    {
        if (!actorStackMapped)
        {
            mem.MapGlobal(ActorStackVectorAddress, 0x10, "actor method stack vec3_t");
            actorStackMapped = true;
        }
        WriteVec(ActorStackVectorAddress, v);
        return ActorStackVectorAddress;
    }

    Vector3 ActorOrigin(uint actor) => AIPhys_ReadVector(mem.U32(actor + 4) + GE.r_currentOrigin);
    Vector3 PathNodeOrigin(uint node) => new(Database.Memory.F32(node + 0x18), Database.Memory.F32(node + 0x1c),
        Database.Memory.F32(node + 0x20));
    bool Actor_HasPathLength(uint actor) => mem.I16(actor + 0x8c0) > 0;                       // 0061a7e0 on actor+540

    // Actor_PointAtGoal (00566f00) for a point held outside game memory (a path node origin, a local).
    bool Actor_PointAtGoalV(Vector3 point, uint goal)
    {
        float z = point.Z - mem.F32(goal + 8), height = mem.F32(goal + 0x1c);
        if (z * z > height * height) return false;
        float y = mem.F32(goal + 4) - point.Y, x = mem.F32(goal) - point.X, radius = mem.F32(goal + 0x18);
        if (y * y + x * x > radius * radius) return false;
        uint volume = mem.U32(goal + 0x24);
        return volume == 0 || SV_EntityContact([point.X, point.Y, point.Z], [point.X, point.Y, point.Z], volume);
    }

    // ===== t6zm 00689ff0: Actor_StartTeamMoveWait (ECX) =====  navigation.iTeamMoveWaitTime = level.time + c7b914 (500)
    void Actor_StartTeamMoveWait(uint actor) => mem.I32(actor + 0x96c) = level_time + 500;

    // ===== t6zm 0062ed80: Actor_HadPath (ECX) =====
    bool Actor_HadPath(uint actor) =>
        mem.I32(actor + 0x918) == level_time || (Actor_HasPathLength(actor) && mem.I32(actor + 0x914) < level_time);

    // ===== t6zm 006ea710: Path_NeedsReplacement (path ECX) =====
    // The current link was disconnected, or the path was truncated (flags 4) and is at most 8 points long.
    bool Path_NeedsReplacement(uint path) =>
        Path_CurrentLinkDisconnected(path) || ((mem.U32(path + 0x3d0) & 4) != 0 && mem.I16(path + 0x380) <= 8);

    // ===== t6zm 0048fb60: Actor_KnowAboutEnemy (ECX) =====
    // The target sentient's last known position is under 10 s old (sentientInfo[].lastKnownPosTime, +10).
    bool Actor_KnowAboutEnemy(uint actor)
    {
        uint target = Actor_GetTargetSentient(actor);                                          // 0048fb63 004ced90
        if (target == 0) return false;
        int time = mem.I32(Actor_SentientInfo(actor, target) + 0x10);
        return time != 0 && level_time - time < 10000;
    }

    // ===== t6zm 008f94a0: Actor_ShouldHoldGroundAgainstEnemy (ECX) =====
    // A wounded (health < 20) client or actor target within 256 units: hold ground (no claimed node).
    bool Actor_ShouldHoldGroundAgainstEnemy(uint actor)
    {
        ushort target = mem.U16(mem.U32(actor + 8) + 0x3c);
        if (target == 0) return false;
        uint enemy = T6GameMemory.Ent(target - 1);
        if (mem.U32(enemy + GE.client) == 0 && mem.U32(enemy + GL.gentity_t.actor) == 0) return false;
        if (mem.I32(enemy + GE.health) >= 20) return false;
        Vector3 d = AIPhys_ReadVector(enemy + GE.r_currentOrigin) - ActorOrigin(actor);
        return 65536f > d.Y * d.Y + d.X * d.X + d.Z * d.Z;                                       // c05654
    }

    // ===== t6zm 008fac80: Actor_FindClaimedNode (actor @ESI) =====
    uint Actor_FindClaimedNode(uint actor)
    {
        uint sentient = mem.U32(actor + 8);
        ushort target = mem.U16(sentient + 0x3c);
        if (mem.I32(actor + 0xa04) == 1) return 0;                                              // AI_COMBAT_NO_COVER
        uint claimed = mem.U32(sentient + 0x64);
        bool inGoal = claimed != 0 && Actor_PointAtGoalV(PathNodeOrigin(claimed), actor + ActorCodeGoal);
        if (target == 0 && mem.U32(actor + 0xb54) != 0) return 0;                               // codeGoal.node
        if (level_time > mem.I32(actor + 0x338) && Actor_ShouldHoldGroundAgainstEnemy(actor))   // nodeSelect.nextFindBestCoverTime
            return 0;
        return inGoal ? mem.U32(sentient + 0x64) : 0;
    }

    // ===== t6zm 008fab90: Actor_ResetLookahead (actor @ESI) =====
    void Actor_ResetLookahead(uint actor)
    {
        uint claimed = mem.U32(mem.U32(actor + 8) + 0x64);
        if (claimed != 0)
        {
            // Actor_ExitingClaimNode inline: the actor still stands on its claimed node (cover types 60 units,
            // other non-excluded types 30).
            int type = Database.Memory.I32(claimed);
            uint bit = 1u << (type & 31);
            float radius = 0f;
            bool exiting = false;
            if ((bit & 0x801fc) != 0) { radius = 60f; exiting = true; }                        // c7b934
            else if ((bit & 0x183dfc) == 0) { radius = 30f; exiting = true; }                  // bdaf44
            if (exiting)
            {
                Vector3 origin = ActorOrigin(actor), node = PathNodeOrigin(claimed);
                float z = origin.Z - node.Z;
                if (!(z * z > 6400f))
                {
                    float y = node.Y - origin.Y, x = node.X - origin.X;
                    if (radius * radius >= y * y + x * x)
                    {
                        mem.U32(actor + 0x910) |= 0x200;
                        return;
                    }
                }
            }
        }
        if (Actor_HadPath(actor) && mem.U8(actor + 0xb8c) == 0) return;                         // goal.goalPosChanged
        if (mem.I32(actor + 0x26a4) != 0) return;                                               // Physics.stairsState
        float amount = mem.F32(actor + 0x904);                                                   // 00554bd0
        if (1024f > amount || amount > 32768f)
            mem.U32(actor + 0x910) |= 0x80;
    }

    // ===== t6zm 005f62e0: Path_InitPathFindInput(input, actor) =====
    // The managed PathFindInput carries the remaining (zero) defaults of every caller.
    static PathFindInput Actor_NewPathFindInput(T6ServerGame game, uint actor) => new()
    {
        Path = actor + 0x540,
        SearchEntity = game.mem.I32(game.mem.U32(actor + 4) + GE.s_number),
        Team = game.mem.I32(game.mem.U32(actor + 8) + 4),
    };

    // ===== t6zm 005632b0: Sentient_NearestNodeSuppressed(sentient @ECX, blockPlanes @EDX) =====
    // Every caller in this build passes an empty PathBlockPlanes (iPlaneCount 0): the plain nearest node.
    uint Sentient_NearestNodeSuppressed(uint sentient) => Sentient_NearestNode(sentient);    // 005632e4 005f87d0

    // ===== t6zm 008f9310: Actor_HandleInvalidPath (actor @ESI, goal by value) =====
    void Actor_HandleInvalidPath(uint actor)
    {
        mem.I32(actor + 0x968) = level_time + 500;                                              // navigation.pathWaitTime
        if (mem.U8(actor + 0x9d9) != 0) return;                                                 // combat.useMeleeAttackSpot
        Actor_StartTeamMoveWait(actor);
        GscVm_AddVector(pathAttemptGoalPos);                                                    // 008f9337 Scr_AddVector(g_pathAttemptGoalPos)
        GscVm.Scr_NotifyNum(inst, mem.I32(mem.U32(actor + 4) + GE.s_number), 0, scr_const["bad_path"], 1);
    }

    void GscVm_AddVector(Vector3 v) => GscVm.Scr_AddVector(inst, [v.X, v.Y, v.Z]);

    // ===== t6zm 006573b0: Actor_FindPath(actor @ECX, goal @EDX, goalNode, allowNegotiationLinks, unused) =====
    bool Actor_FindPath(uint actor, uint goal, uint goalNode, bool allowNegotiationLinks)
    {
        uint ent = mem.U32(actor + 4);
        uint path = actor + 0x540;
        Vector3 goalPos = AIPhys_ReadVector(goal);
        if (mem.U32(ent + GL.gentity_t.tagInfo) != 0)
        {
            if (mem.U16(actor + 0x8c0) != 0) Actor_ClearPath(actor);
            return true;
        }
        Vector3 origin = ActorOrigin(actor);
        if (Actor_HasPathLength(actor))
        {
            if (!Path_NeedsReplacement(path))
            {
                Vector3 final = AIPhys_ReadVector(actor + 0x8d0);
                float z = final.Z - goalPos.Z;
                if (!(z * z > 6400f))
                {
                    float x = goalPos.X - final.X, y = goalPos.Y - final.Y;
                    if (4f >= y * y + x * x) return true;
                }
            }
        }
        else
        {
            float z = origin.Z - goalPos.Z;
            if (!(z * z > 6400f))
            {
                float x = goalPos.X - origin.X, y = goalPos.Y - origin.Y;
                if (4f >= y * y + x * x) return true;
            }
        }
        Actor_ClearPath(actor);                                                                 // 00657499 0054b450
        Actor_ResetLookahead(actor);                                                            // 0065749e 008fab90
        var input = Actor_NewPathFindInput(this, actor);
        input.StartPosition = ent + GE.r_currentOrigin;
        input.GoalPosition = goal;
        input.AllowNegotiationLinks = allowNegotiationLinks ? 1 : 0;
        input.UseChokePoints = mem.U8(actor + 0x93a) != 0 ? 1 : 0;
        float radius = mem.F32(actor + 0x1be8);                                                  // Physics.vMaxs.x
        if (radius > ActorNearNodeDist)
        {
            input.Radius = radius;
            input.Height = mem.F32(actor + 0x1bf0);                                              // Physics.vMaxs.z
            mem.U32(path + 0x3d0) |= 0x20000;
        }
        else
            mem.U32(path + 0x3d0) &= 0xfffdffff;
        uint sentient = mem.U32(actor + 8);
        mem.U8(sentient + 0x70) = 0;                                                            // bNearestNodeValid
        input.NodeFrom = Sentient_NearestNodeSuppressed(sentient);
        if (input.NodeFrom == 0) return false;
        if (goalNode != 0 && (Database.Memory.U32(goalNode + 4) & 1) == 0)
            input.NodeTo = goalNode;
        else
        {
            uint flags = mem.U32(path + 0x3d0);
            uint typeFlags = (flags & 0x20000) != 0 ? 0x100000u : (flags & 0x10000) << 5;
            input.NodeTo = Path_NearestNodeNotCrossPlanes([goalPos.X, goalPos.Y, goalPos.Z], new PathSortEntry[64], 0xfffffffeu,
                192f, null, out _, 0x40, true, input.SearchEntity, input.Radius, input.Height, typeFlags);
            if (input.NodeTo == 0) return false;
        }
        using (T6Profile.Scope(T6ProfileScopes.ActorThinkStateFindpathAstar)) Path_FindPath(ref input);   // 00657635 0061a9c0
        return Actor_HasPathLength(actor);
    }

    // ===== t6zm 008f9360: Actor_GetNodeOffset (node @EAX, actor @EDI) =====
    void Actor_GetNodeOffset(uint actor, uint node)
    {
        var zone = Database.Memory;
        uint bit = 1u << (zone.I32(node) & 31);
        if (mem.U8(actor + 0x521) == 0 || (bit & 0xc0) == 0)
        {
            Vector3 origin = PathNodeOrigin(node);
            WriteVec(actor + 0x998, [origin.X, origin.Y, origin.Z]);                             // navigation.nodeOffsetPos
            mem.F32(actor + 0x994) = 0f;                                                        // navigation.nodeOffsetDist
            return;
        }
        throw Trap(0x008f9382, "Actor_GetNodeOffset: the cover-node side offset (node types 6/7 with anim.moveMode set) is not ported");
    }

    // ===== t6zm 004a4410: Actor_FindPathToClaimNode(actor @ECX, node @EDX, allowNegotiationLinks, unused) =====
    bool Actor_FindPathToClaimNode(uint actor, uint node, bool allowNegotiationLinks)
    {
        if (!Actor_HasPathLength(actor) && level_time < mem.I32(actor + 0x968))
        {
            mem.U32(actor + 0x97c) = 0;
            mem.U32(actor + 0x980) = 0;
            return false;
        }
        byte[] backup = mem.Bytes(actor + 0x998, 12).ToArray();
        Actor_GetNodeOffset(actor, node);                                                       // 004a447f 008f9360
        float near = mem.I32(actor + 0xc) == 1 ? 50f : ActorNearNodeDist;                           // c4930c / c7b948
        Vector3 origin = ActorOrigin(actor), offset = AIPhys_ReadVector(actor + 0x998);
        float z = origin.Z - offset.Z;
        if (!(z * z > 6400f))
        {
            float y = offset.Y - origin.Y, x = offset.X - origin.X;
            if (near * near >= y * y + x * x) return true;
        }
        if (mem.F32(actor + 0x994) > 0f) node = 0;
        bool found = Actor_FindPath(actor, actor + 0x998, node, allowNegotiationLinks);
        if (Actor_HasPathLength(actor)) return true;
        mem.U32(actor + 0x97c) = 0;
        mem.U32(actor + 0x980) = 0;
        if (!found) Actor_HandleInvalidPath(actor);
        backup.CopyTo(mem.Bytes(actor + 0x998, 12));
        return found;
    }

    // ===== t6zm 008fc500: Actor_TryPathToNode(actor @EAX, node) =====
    bool Actor_TryPathToNode(uint actor, uint node)
    {
        uint origin = mem.U32(actor + 4) + GE.r_currentOrigin;
        if (!Actor_FindPathToClaimNode(actor, node, mem.I32(actor + 0xc) != 1))
        {
            Path_MarkNodeInvalid(node, mem.I32(mem.U32(actor + 8) + 4), 5000);                  // 008fc639 0052dba0
            Actor_StartTeamMoveWait(actor);
            return false;
        }
        // 008fc535: a path found this frame keeps the node unless 00683ed0 (a constant 1 in this build) refuses it.
        if (Actor_HasPathLength(actor) || mem.U8(actor + 0x9d8) == 0) return true;
        if (!Actor_PointAtGoal(origin, actor + ActorCodeGoal) || !Actor_PointNearNode(origin, node))
        {
            mem.U8(actor + 0x9d8) = 0;
            Actor_UpdateGoalPos(actor);
        }
        Actor_StartTeamMoveWait(actor);
        return true;
    }

    // ===== t6zm 008fc290: Actor_TryPathToArrivalPos (actor @ESI) =====
    void Actor_TryPathToArrivalPos(uint actor)
    {
        uint path = actor + 0x540;
        byte[] backup = mem.Bytes(path, 0x414).ToArray();                                       // 008fc298 006286f0 (pathBackup 02e04f00)
        if (Actor_FindPath(actor, actor + 0x2b4, 0, mem.I32(actor + 0xc) != 1)) return;
        Actor_ClearPath(actor);
        // 004b0740 Path_Restore: the backup comes back and its negotiation node regains the user the clear released.
        backup.CopyTo(mem.Bytes(path, 0x414));
        if (mem.I16(path + 0x380) > 0 && mem.I16(path + 0x386) > 0)
        {
            uint node = PathNodeAt(PathNodes, mem.I32(path + (uint)(mem.I16(path + 0x386) * 0x1c) + 0x18));
            BitConverter.TryWriteBytes(Database.Memory.Span(node + 0x6e, 2), unchecked((short)(Database.Memory.I16(node + 0x6e) + 1)));
        }
        mem.I32(actor + 0x2b0) = 0;
        mem.I32(actor + 0x2ac) = 0;
    }

    // ===== t6zm 008fba40: Actor_FindPathToGoalDirectInternal (actor @EAX) =====
    bool Actor_FindPathToGoalDirectInternal(uint actor)
    {
        uint path = actor + 0x540, goal = actor + ActorCodeGoal;
        if (Actor_HasPathLength(actor))
        {
            if (!Path_NeedsReplacement(path) && Actor_PointAtGoalV(AIPhys_ReadVector(actor + 0x8d0), goal))
                return true;
            if (mem.U16(actor + 0x8c0) != 0) Actor_ClearPath(actor);
        }
        else if (mem.F32(actor + 0x9d4) == 0f && Actor_PointAtGoalV(ActorOrigin(actor), goal))   // combat.meleeAttackDist
            return true;
        float sideMove = MathF.Abs(mem.F32(actor + 0x988));
        float limit = mem.F32(actor + 0xb4c) - 15f;
        if (sideMove > limit) sideMove = limit;
        if (!(0f < sideMove))
            return Actor_FindPath(actor, goal, 0, mem.I32(actor + 0xc) != 1);
        throw Trap(0x008fbc38, "Actor_FindPathToGoalDirectInternal: a sideMove goal offset (Path_FindCloseNode + Path_PredictionTrace endpoint) is not ported");
    }

    // ===== t6zm 00548410: Actor_FindPathToGoalDirect (ECX) =====
    void Actor_FindPathToGoalDirect(uint actor)
    {
        if (!Actor_HasPathLength(actor) && level_time < mem.I32(actor + 0x968))
        {
            mem.U32(actor + 0x97c) = 0;
            mem.U32(actor + 0x980) = 0;
            return;
        }
        bool found;
        using (T6Profile.Scope(T6ProfileScopes.ActorThinkStateFindpathSearch)) found = Actor_FindPathToGoalDirectInternal(actor);
        if (Actor_HasPathLength(actor)) return;
        mem.U32(actor + 0x97c) = 0;
        mem.U32(actor + 0x980) = 0;
        if (!found) Actor_HandleInvalidPath(actor);
    }

    // ===== t6zm 008fc310: Actor_SetupFindPathToGoal (actor @ESI, &canUseEnemyGoal) =====
    bool Actor_SetupFindPathToGoal(uint actor, out bool canUseEnemyGoal)
    {
        canUseEnemyGoal = false;
        uint ent = mem.U32(actor + 4);
        if (mem.U32(ent + GL.gentity_t.tagInfo) != 0)
        {
            if (mem.U16(actor + 0x8c0) != 0) Actor_ClearPath(actor);
            return false;
        }
        if (mem.I32(actor + 0x918) != level_time &&
            !(Actor_HasPathLength(actor) && mem.I32(actor + 0x914) < level_time) &&
            level_time < mem.I32(actor + 0x96c))
            return false;
        if (mem.F32(actor + 0x53c) > 0f && Actor_BadPlace_IsPointInAnyBadPlace(actor + ActorCodeGoal))
        {
            if (Actor_HasPathLength(actor))
            {
                Actor_ClearPath(actor);
                Actor_StartTeamMoveWait(actor);
            }
            return false;
        }
        if (mem.U8(actor + 0xb8f) != 0)                                                          // goal.fixedNode
            throw Trap(0x006f5c30, "Actor_FindPathToFixedNode (goal.fixedNode) is not ported");
        canUseEnemyGoal = Actor_KnowAboutEnemy(actor);                                          // 008fc409 0048fb60
        if (!canUseEnemyGoal) mem.U8(actor + 0x9d8) = 0;                                        // combat.useEnemyGoal
        float oldX = mem.F32(actor + 0xb34), oldY = mem.F32(actor + 0xb38), oldZ = mem.F32(actor + 0xb3c);
        Actor_UpdateGoalPos(actor);                                                             // 008fc44a 0045fba0
        bool same = mem.F32(actor + 0xb34) == oldX && mem.F32(actor + 0xb38) == oldY && mem.F32(actor + 0xb3c) == oldZ;
        mem.U8(actor + 0xb8c) = same ? (byte)0 : (byte)1;                                       // goal.goalPosChanged
        if (!same)
        {
            mem.I32(actor + 0x338) = 0;                                                         // nodeSelect.nextFindBestCoverTime
            GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["goal_changed"], 0);
        }
        if (Actor_KeepClaimedNode(actor))                                                       // 008fc4c2 00688a00
        {
            if (Actor_HasPathLength(actor))
            {
                Actor_ClearPath(actor);
                Actor_StartTeamMoveWait(actor);
            }
            return false;
        }
        return true;
    }

    // ===== t6zm 0066b090: Path_DistanceGreaterThan(path @ECX, dist) =====
    bool Path_DistanceGreaterThan(uint path, float dist)
    {
        float total = mem.F32(path + 0x3c8) + mem.F32(path + 0x3c0);                            // fLookaheadDistToNextNode + fLookaheadDist
        if (mem.I16(path + 0x386) != 0) total += 128f;                                          // bc6164
        if (total > dist) return true;
        int next = mem.I16(path + 0x388);
        if (next == 0) return false;
        int i = next - 1;
        if (i == mem.I16(path + 0x380) - 2)
        {
            total += mem.F32(path + 0x3e0);                                                     // fCurrLength
            if (total > dist) return true;
            --i;
        }
        for (; i >= 0; --i)
        {
            total += mem.F32(path + (uint)(i * 0x1c) + 0x14);                                   // pts[i].fOrigLength
            if (total > dist) return true;
        }
        return false;
    }

    // ===== t6zm 008fbf50: Actor_CheckStop(actor @EAX, canUseEnemyGoal, node) =====
    bool Actor_CheckStop(uint actor, bool canUseEnemyGoal, uint node)
    {
        ushort target = mem.U16(mem.U32(actor + 8) + 0x3c);
        if (target == 0) return false;
        uint enemy = mem.U32(T6GameMemory.Ent(target - 1) + GL.gentity_t.sentient);
        if (enemy == 0 || !Actor_HasPathLength(actor)) return false;
        uint enemyEnt = mem.U32(enemy);
        Vector3 origin = ActorOrigin(actor), enemyOrigin = AIPhys_ReadVector(enemyEnt + GE.r_currentOrigin);
        // Actor_EnemyInPathFightDist inline: within combat.pathEnemyFightDist horizontally and the goal height vertically.
        float fight = mem.F32(actor + 0x9d0);
        Vector3 d = enemyOrigin - origin;
        if (d.Y * d.Y + d.X * d.X >= fight * fight) return false;
        if (MathF.Abs(d.Z) > mem.F32(actor + 0xb50)) return false;
        if (node != 0)
        {
            Vector3 n = PathNodeOrigin(node);
            float z = origin.Z - n.Z;
            if (!(z * z > 6400f))
            {
                float x = n.X - origin.X, y = n.Y - origin.Y;
                if (225f >= y * y + x * x) return false;                                        // c310cc
            }
        }
        if (mem.I32(actor + 0x2b0) != 0)                                                         // arrivalInfo.animscriptOverrideRunTo
        {
            Vector3 runTo = AIPhys_ReadVector(actor + 0x2b4);
            float z = origin.Z - runTo.Z;
            if (!(z * z > 6400f))
            {
                float x = runTo.X - origin.X, y = runTo.Y - origin.Y;
                if (900f >= y * y + x * x) return false;                                        // c0a248
            }
        }
        if (!Actor_CanSeeEnemy(actor)) return false;                                            // 008fc0c4 004e1440
        float dirX = mem.F32(actor + 0x8e8), dirY = mem.F32(actor + 0x8ec), dist = mem.F32(actor + 0x900);
        Vector2 look = new(dirX * dist + origin.X, dirY * dist + origin.Y);
        float ex = look.X - enemyOrigin.X, ey = look.Y - enemyOrigin.Y;
        if (dirY * ey + dirX * ex > 0f && dist * dist > ey * ey + ex * ex)
        {
            if (canUseEnemyGoal && mem.U8(actor + 0x9d8) == 0)
            {
                mem.U8(actor + 0x9d8) = 1;
                Actor_UpdateGoalPos(actor);
            }
            return true;
        }
        uint goal = actor + ActorCodeGoal;
        if (Actor_PointAtGoalV(origin, goal) && Actor_CanSeeEnemy(actor))
        {
            if (node == 0) return true;
            Vector3 n = PathNodeOrigin(node);
            float x = n.X - enemyOrigin.X, y = n.Y - enemyOrigin.Y;
            if (Path_DistanceGreaterThan(actor + 0x540, MathF.Sqrt(y * y + x * x))) return true;
        }
        if (!canUseEnemyGoal || mem.U8(actor + 0x9d8) != 0 || Actor_PointAtGoalV(origin, goal)) return false;
        if (!Actor_IsAlongPath(actor, enemyOrigin, look)) return false;                        // 008fc20e 008fad70
        mem.U8(actor + 0x9d8) = 1;
        Actor_UpdateGoalPos(actor);
        uint claimed = mem.U32(mem.U32(actor + 8) + 0x64);
        if (claimed != 0 && Actor_PointAtGoalV(PathNodeOrigin(claimed), goal))
            return node != mem.U32(mem.U32(actor + 8) + 0x64);
        if (node != 0 && Actor_PointAtGoalV(PathNodeOrigin(node), goal)) return false;
        return true;
    }

    // ===== t6zm 008fad70: Actor_IsAlongPath(actor @EDI, enemy origin, lookahead point) =====
    // The enemy is near the actor (pathEnemyLookahead +9cc, plus 256 (c22440) unless the path was cleared this frame or
    // an existing path is past its path time), or within that distance of the lookahead segment, the lookahead next
    // point's segment, or an earlier point's segment while the summed lengths stay under pathEnemyFightDist (+9d0).
    bool Actor_IsAlongPath(uint actor, Vector3 enemy, Vector2 look)
    {
        float radius = mem.F32(actor + 0x9cc);
        if (mem.I32(actor + 0x918) != level_time && (!Actor_HasPathLength(actor) || mem.I32(actor + 0x914) >= level_time))
            radius += 256f;                                                                     // 008fadbd c22440
        float radiusSq = radius * radius;
        uint entity = mem.U32(actor + 4);
        float ox = enemy.X - mem.F32(entity + GE.r_currentOrigin), oy = enemy.Y - mem.F32(entity + GE.r_currentOrigin + 4);
        if (radiusSq > oy * oy + ox * ox) return true;
        // One segment test: a point ahead of the segment start along dir, within length, is measured perpendicular;
        // one behind it by distance to the start.
        bool Near(float startX, float startY, float dirX, float dirY, float length)
        {
            float dx = startX - enemy.X, dy = startY - enemy.Y;
            float along = dirX * dx + dirY * dy;
            if (along >= length) return false;                                                  // COMISS/JAE
            float distanceSq;
            if (0f >= along) distanceSq = dy * dy + dx * dx;
            else
            {
                float cross = dirY * dx - dirX * dy;
                distanceSq = cross * cross;
            }
            return radiusSq > distanceSq;
        }
        float lookaheadDist = mem.F32(actor + 0x900);
        if (Near(look.X, look.Y, mem.F32(actor + 0x8e8), mem.F32(actor + 0x8ec), lookaheadDist)) return true;
        int index = mem.I16(actor + 0x8c8);                                                     // Path.lookaheadNextNode
        uint point = actor + 0x540 + (uint)(index * 0x1c);
        float nextDist = mem.F32(actor + 0x908);                                                // fLookaheadDistToNextNode
        if (Near(mem.F32(point), mem.F32(point + 4), mem.F32(point + 0xc), mem.F32(point + 0x10), nextDist)) return true;
        float total = nextDist + lookaheadDist;
        float fightDist = mem.F32(actor + 0x9d0);
        if (!(fightDist > total)) return false;                                                 // COMISS/JAE
        while (true)
        {
            if (--index < 0) return false;
            point = actor + 0x540 + (uint)(index * 0x1c);
            float length = mem.F32(point + 0x14);
            if (Near(mem.F32(point), mem.F32(point + 4), mem.F32(point + 0xc), mem.F32(point + 0x10), length)) return true;
            total = length + total;
            if (!(fightDist > total)) return false;                                             // COMISS/JB loops
        }
    }

    // ===== t6zm 008fb010: Actor_CheckStopOnGoalChange(actor @ESI, params) =====
    bool Actor_CheckStopOnGoalChange(uint actor, bool hadPath, Vector3 lastLookaheadDir, Vector3 lastPathGoal,
        uint node, uint prevNode)
    {
        if (actor == 0 || (mem.U8(actor) & 1) == 0 || !Actor_HasPathLength(actor)) return false;
        if (!Actor_PointAtGoal(mem.U32(actor + 4) + GE.r_currentOrigin, actor + ActorCodeGoal)) return false;
        if ((!hadPath || node == 0 || prevNode == 0 || node == prevNode) && mem.I32(actor + 0xa08) != level_time)
            return false;                                                                       // combat.exposedResumeTime
        if (hadPath)
        {
            Vector3 d = AIPhys_ReadVector(actor + 0x8d0) - lastPathGoal;                       // 008fb0f7 00483380
            if (!(d.X * d.X + d.Y * d.Y + d.Z * d.Z > 10000f)) return false;                   // d660f4
            Vector3 dir = AIPhys_ReadVector(actor + 0x8e8);
            if (lastLookaheadDir.Y * dir.Y + lastLookaheadDir.X * dir.X + lastLookaheadDir.Z * dir.Z > 0.5f) return false;   // d660f0
        }
        return Actor_GetTargetSentient(actor) != 0 && Actor_CanSeeEnemy(actor) && Actor_CanShootEnemy(actor, 250);
    }

    // ===== t6zm 005e00e0: Actor_CanShootEnemy(actor @ECX, latency @EDX) =====
    bool Actor_CanShootEnemy(uint actor, int latency)
    {
        throw Trap(0x005e00e0, "Actor_CanShootEnemy is not ported");
    }

    // ===== t6zm 006d31c0: Actor_FindPathToGoal (ECX) =====
    void Actor_FindPathToGoal(uint actor)
    {
        if (!Actor_SetupFindPathToGoal(actor, out bool canUseEnemyGoal)) return;
        uint sentient = mem.U32(actor + 8);
        uint prevClaimNode = mem.U32(sentient + 0x64);
        uint node = Actor_FindClaimedNode(actor);                                               // 006d31e1 008fac80
        bool stop = false;
        if (mem.I32(actor + 0x2b0) != 0)
            Actor_TryPathToArrivalPos(actor);                                                   // 006d31f1 008fc290
        else if (node != 0)
        {
            bool hadPath = false;
            Vector3 lastDir = default, lastGoal = default;
            if (Actor_HasPathLength(actor))
            {
                lastDir = AIPhys_ReadVector(actor + 0x8e8);
                lastGoal = AIPhys_ReadVector(actor + 0x8d0);
                hadPath = true;
            }
            if (!Actor_TryPathToNode(actor, node))                                              // 006d3273 008fc500
                node = 0;
            else if (level_time < mem.I32(actor + 0xa0c))                                       // combat.stopPathTime
                stop = true;
            else if (Actor_CheckStopOnGoalChange(actor, hadPath, lastDir, lastGoal, node, prevClaimNode))
            {
                mem.I32(actor + 0xa0c) = level_time + 2000;
                stop = true;
            }
        }
        else if (mem.U8(actor + 0x9d8) == 0)
            Actor_FindPathToGoalDirect(actor);                                                  // 006d331c 00548410
        else
        {
            mem.U8(actor + 0x9d8) = 0;
            Actor_UpdateGoalPos(actor);
            stop = Actor_HadPath(actor);                                                        // 006d3331 0062ed80
        }
        if (!stop && !Actor_CheckStop(actor, canUseEnemyGoal, node))                            // 006d3349 008fbf50
        {
            if (node != 0 || Actor_HasPathLength(actor))
                Sentient_ClaimNode(sentient, node);                                             // 006d3370 0048a8e0
            if (mem.U8(actor + 0xb8c) != 0) return;
            uint claimed = mem.U32(sentient + 0x64);
            bool changed = claimed != 0 && prevClaimNode != claimed;
            if (!changed) return;
            mem.U8(actor + 0xb8c) = 1;
            GscVm.Scr_NotifyNum(inst, mem.I32(mem.U32(actor + 4) + GE.s_number), 0, scr_const["goal_changed"], 0);
            return;
        }
        // 006d32a8: stop: clear the path and wait for the team.
        Actor_ClearPath(actor);
        Actor_StartTeamMoveWait(actor);
    }
}
