using T6.Content.Loader;
using System.Numerics;

namespace T6.Game;

// The enemy-facing arms of Actor_DecideOrientation (t6zm 005253f0): AI_ORIENT_TO_ENEMY (3) -> 0049c4f0,
// AI_ORIENT_TO_ENEMY_OR_MOTION (4) -> 005e6fe0 then 00903b20, AI_ORIENT_TO_ENEMY_OR_MOTION_SIDESTEP (5) -> 00903cc0.
// The selected ai_orient_t (+1c4 script, else +1b4 code) is the `orientation` argument throughout.
internal sealed partial class T6ServerGame
{
    // ===== t6zm 004ee090: Actor_IsInExposedReacquire (ECX): AIS_EXPOSED with substate 0x66 / 0x67 =====
    bool Actor_IsInExposedReacquire(uint actor)
    {
        uint level = mem.U32(actor + 0x40);
        if (mem.I32(actor + 0x10 + level * 4) != 1) return false;
        int sub = mem.I32(actor + 0x28 + level * 4);
        return sub is 0x66 or 0x67;
    }

    // |path.vFinalGoal - path.vStartPos|^2 (+8d0 / +8dc), Y before X before Z as 0049c521 / 005e7041 add them.
    float Actor_PathGoalFromStartSquared(uint actor)
    {
        float x = mem.F32(actor + 0x8d0) - mem.F32(actor + 0x8dc);
        float y = mem.F32(actor + 0x8d4) - mem.F32(actor + 0x8e0);
        float z = mem.F32(actor + 0x8d8) - mem.F32(actor + 0x8e4);
        float sum = y * y + x * x;
        return sum + z * z;
    }

    // ===== t6zm 00566c00: Actor_GetTargetPosition (ECX, out EDX): the target entity's current origin =====
    Vector3 Actor_GetTargetPosition(uint actor)
    {
        uint entity = Actor_GetTargetEntity(actor);
        return new(mem.F32(entity + GE.r_currentOrigin), mem.F32(entity + GE.r_currentOrigin + 4),
            mem.F32(entity + GE.r_currentOrigin + 8));
    }

    // ===== t6zm 00424000 -> 00600dc0: Actor_GetLastKnownEnemyPosWithDuration(actor, enemy, 0) =====
    // A sentient enemy that is not visible and was last known more than 0 ms ago is faced at its last known position
    // (sentient_info +1c); anything else at its current origin.
    Vector3 Actor_GetLastKnownEnemyPos(uint actor, uint enemy)
    {
        uint sentient = mem.U32(enemy + GL.gentity_t.sentient);
        if (sentient != 0)
        {
            uint info = Actor_SentientInfo(actor, sentient);                                     // 00600dcd 0068da50
            int time = mem.I32(info + 0x10);
            if (mem.U8(info) == 0 && time > 0 && level_time - time > 0)
                return new(mem.F32(info + 0x1c), mem.F32(info + 0x20), mem.F32(info + 0x24));
        }
        return new(mem.F32(enemy + GE.r_currentOrigin), mem.F32(enemy + GE.r_currentOrigin + 4),
            mem.F32(enemy + GE.r_currentOrigin + 8));
    }

    // ===== t6zm 0049c4f0: Actor_FaceEnemy (ECX actor, EDX orientation) =====
    void Actor_FaceEnemy(uint actor, uint orientation)
    {
        mem.U8(actor + 0x1aa) = 0;                                                              // orientation.faceMotion
        uint enemy = Actor_GetTargetEntity(actor);                                              // 0049c500 006bb690
        if (enemy == 0)
        {
            Actor_FaceLikelyEnemyPath(actor, orientation);                                      // 0049c50d 00564fd0
            return;
        }
        // 0049c518: in the exposed reacquire substates a path shorter than 64 (d664f4 4096) faces the enemy itself.
        if (!Actor_IsInExposedReacquire(actor) || !(4096f > Actor_PathGoalFromStartSquared(actor)))
        {
            uint target = Actor_GetTargetSentient(actor);                                       // 0049c57b 004ced90
            if (target != 0)
            {
                uint info = Actor_SentientInfo(actor, target);
                if (mem.U8(info) == 0)
                {
                    Actor_FaceVectorSnapToMovementQuadrant(actor, new(mem.F32(info + 0x1c), mem.F32(info + 0x20),
                        mem.F32(info + 0x24)), orientation, false);                             // 0049c5bb 009036f0
                    return;
                }
            }
        }
        Vector3 position = Actor_GetLastKnownEnemyPos(actor, Actor_GetTargetEntity(actor));    // 0049c5cd 006bb690, 00424000
        Actor_FaceVectorSnapToMovementQuadrant(actor, position, orientation, true);            // 0049c5e4 009036f0
    }

    // ===== t6zm 005e6fe0: Actor_ShouldFaceMotion (ECX) =====
    bool Actor_ShouldFaceMotion(uint actor)
    {
        if (!Actor_HasPath(actor)) return false;                                                // 005e6fe6 004cb0b0
        // UCOMISS against vec2_origin (c78b9c): an unordered velocity component is "not equal".
        if (mem.I32(actor + 0x914) > level_time && mem.F32(actor + 0x1b9c) == 0f && mem.F32(actor + 0x1ba0) == 0f)
            return false;
        if (Actor_GetTargetEntity(actor) == 0) return true;                                     // 005e7031 006bb690
        if (4096f > Actor_PathGoalFromStartSquared(actor)) return false;                        // d664f4
        if (!Actor_RecentlySeeEnemy(actor)) return true;                                        // 005e7094 00633260
        Vector3 target = Actor_GetTargetPosition(actor);                                        // 005e70a3 00566c00
        uint entity = mem.U32(actor + 4);
        // 00483380 Vec3DistanceSq on the x87 stack (53-bit precision control): ((dx*dx + dy*dy) + dz*dz).
        double dx = (double)target.X - mem.F32(entity + GE.r_currentOrigin);
        double dy = (double)target.Y - mem.F32(entity + GE.r_currentOrigin + 4);
        double dz = (double)target.Z - mem.F32(entity + GE.r_currentOrigin + 8);
        double distance = dx * dx + dy * dy + dz * dz;
        return distance > mem.F32(actor + 0x1a4);                                               // maxFaceEnemyDistSq, FCOMIP/JBE
    }

    // ===== t6zm 005de030: Path_MayFaceEnemy (ECX path, EDX enemy direction; the pushed origin is unread) =====
    bool Path_MayFaceEnemy(uint path, Vector3 direction)
    {
        int elapsed = level_time - mem.I32(path + 0x3d4);
        if (elapsed < 300) return true;
        if (!Path_DistanceGreaterThan(path, 128f)) return true;                                 // 005de05d 0066b090
        float dot = mem.F32(path + 0x3ac) * direction.Y + direction.X * mem.F32(path + 0x3a8);
        dot = (dot + 1f) * 0.5f;
        if (72f - dot * 48f > mem.F32(path + 0x3c0)) return false;
        return !((float)elapsed >= dot * 3500f + 1500f);
    }

    // ===== t6zm 00903cc0: Actor_FaceEnemyOrMotionSidestep (ESI actor, EAX orientation) =====
    // Unlike the MP owner there is no 300 ms path-age gate here: Path_MayFaceEnemy owns it.
    void Actor_FaceEnemyOrMotionSidestep(uint actor, uint orientation)
    {
        if (Actor_HasPath(actor) && !(mem.F32(actor + 0x1b9c) == 0f && mem.F32(actor + 0x1ba0) == 0f))
        {
            Vector3 target = Actor_GetTargetPosition(actor);                                    // 00903d04 00566c00
            uint entity = mem.U32(actor + 4);
            float x = target.X - mem.F32(entity + GE.r_currentOrigin);
            float y = target.Y - mem.F32(entity + GE.r_currentOrigin + 4);
            float z = target.Z - mem.F32(entity + GE.r_currentOrigin + 8);
            float length = MathF.Sqrt(y * y + x * x + z * z);
            if (-length >= 0f) length = 1f;
            float scale = 1f / length;
            if (!Path_MayFaceEnemy(actor + 0x540, new(scale * x, y * scale, z * scale)))         // 00903db0 005de030
            {
                Actor_FaceMotion(actor, orientation);                                           // 00903dbb 00903b20
                return;
            }
        }
        Actor_FaceEnemy(actor, orientation);                                                    // 00903dc9 0049c4f0
    }

    // ===== t6zm 00535790: Actor_GetMoveHistoryAverage (ECX actor, out EDX): the ten slots summed in order, z 0 =====
    // The ai_showPaths read (006a74c0) is discarded.
    Vector2 Actor_GetMoveHistorySum(uint actor)
    {
        float x = 0f, y = 0f;
        for (uint i = 0; i < 10; ++i)
        {
            x = mem.F32(actor + 0xba4 + i * 8) + x;
            y = mem.F32(actor + 0xba8 + i * 8) + y;
        }
        return new(x, y);
    }

    // ===== t6zm 00903590: Actor_CheckGunBlockedByWallWhileMoving (ESI actor, EDI dir, predicted position) =====
    bool Actor_CheckGunBlockedByWallWhileMoving(uint actor, Vector3 position, Vector2 direction)
    {
        var context = new SightContext(0x2821011, StaticModels: false, Locational: false);     // 004d8fd0
        if (mem.I32(actor + 0x2b0) == 0)                                                        // arrivalInfo.animscriptOverrideRunTo
        {
            uint entity = mem.U32(actor + 4);
            float x = mem.F32(actor + 0x8d0) - mem.F32(entity + GE.r_currentOrigin);
            float y = mem.F32(actor + 0x8d4) - mem.F32(entity + GE.r_currentOrigin + 4);
            float z = mem.F32(actor + 0x8d8) - mem.F32(entity + GE.r_currentOrigin + 8);
            float sum = y * y + x * x;
            if (1024f > sum + z * z) return false;                                              // c1c35c
        }
        Actor_UpdateEyeInformation(actor);                                                      // 00903646 0068c3e0
        float eyeZ = mem.F32(actor + 0x24c);
        float[] start = [position.X, position.Y, eyeZ];
        float[] end = [direction.X * 40f + position.X, direction.Y * 40f + position.Y, eyeZ - 5f];
        // The hit slot is the position argument's own stack slot: a stack address is never a cached brush number.
        int hit = 0;
        SV_SightTraceCapsule(ref hit, start, [-10f, -10f, -10f], [10f, 10f, 10f], end, context); // 009036bf 005fb290
        if (hit == 0) return false;
        mem.U8(actor + 0x1ab) = 1;                                                              // orientation.gunBlockedByWall
        return true;
    }

    // g_quadrantThresholds (c7d10c): forwardDot, sideDot per previous relative direction (+1a9).
    static readonly float[] ActorQuadrantThresholds =
    [
        BitConverter.Int32BitsToSingle(0x3f441893), BitConverter.Int32BitsToSingle(unchecked((int)0xbf249ba6)),
        BitConverter.Int32BitsToSingle(0x3f249ba6), BitConverter.Int32BitsToSingle(unchecked((int)0xbf249ba6)),
        BitConverter.Int32BitsToSingle(0x3f5db22d), BitConverter.Int32BitsToSingle(unchecked((int)0xbf441893)),
        BitConverter.Int32BitsToSingle(0x3f5db22d), BitConverter.Int32BitsToSingle(unchecked((int)0xbf441893)),
    ];

    // ===== t6zm 009036f0: Actor_FaceVectorSnapToMovementQuadrant (ECX actor, EAX look-at, orientation, visible) =====
    void Actor_FaceVectorSnapToMovementQuadrant(uint actor, Vector3 lookAt, uint orientation, bool enemyVisible)
    {
        _ = DvarInt("ai_showPaths");                                                            // 00903709 006a74c0
        uint entity = mem.U32(actor + 4);
        Vector3 origin = new(mem.F32(entity + GE.r_currentOrigin), mem.F32(entity + GE.r_currentOrigin + 4),
            mem.F32(entity + GE.r_currentOrigin + 8));
        Vector3 dir;
        if (!Actor_HasPath(actor))                                                              // 00903713 004cb0b0
            dir = new(lookAt.X - origin.X, lookAt.Y - origin.Y, lookAt.Z - origin.Z);
        else
        {
            float moveX, moveY, moveZ = 0f;
            float lookX = mem.F32(actor + 0x8e8), lookY = mem.F32(actor + 0x8ec);
            if (mem.U8(actor + 0xba0) != 0) { moveX = lookX; moveY = lookY; }                  // goal.moveHistoryConsistent
            else
            {
                Vector2 sum = Actor_GetMoveHistorySum(actor);                                   // 00903761 00535790
                float length = MathF.Sqrt(sum.Y * sum.Y + sum.X * sum.X);
                if (-length >= 0f) length = 1f;
                float inverse = 1f / length;
                moveX = sum.X * inverse; moveY = sum.Y * inverse;
                if (BitConverter.Int32BitsToSingle(0x3f34fdf4) > lookY * moveY + lookX * moveX)
                { moveX = lookX; moveY = lookY; }
            }
            float gx = mem.F32(actor + 0x8d0) - origin.X, gy = mem.F32(actor + 0x8d4) - origin.Y,
                gz = mem.F32(actor + 0x8d8) - origin.Z;
            float goal = gy * gy + gx * gx;
            Vector3 position = goal + gz * gz > 225f
                ? new(moveX * 15f + origin.X, moveY * 15f + origin.Y, moveZ * 15f + origin.Z)
                : origin;
            float dx = lookAt.X - position.X, dy = lookAt.Y - position.Y, dz = lookAt.Z - position.Z;
            float lookDist = MathF.Sqrt(dy * dy + dx * dx);
            float scale = 1f / (-lookDist >= 0f ? 1f : lookDist);
            dx *= scale; dy *= scale;
            float dot = dy * moveY + dx * moveX;
            int previous = mem.U8(actor + 0x1a9);
            float outX, outY;
            if (dot > ActorQuadrantThresholds[previous * 2])
            {
                if (!enemyVisible) Actor_CheckGunBlockedByWallWhileMoving(actor, position, new(dx, dy));
                outX = moveX; outY = moveY;
                mem.U8(actor + 0x1a8) = 1;
            }
            else if (dot > ActorQuadrantThresholds[previous * 2 + 1])
            {
                if (dy * moveX - dx * moveY > 0f) { outX = -moveY; outY = moveX; mem.U8(actor + 0x1a8) = 2; }
                else { outX = moveY; outY = -moveX; mem.U8(actor + 0x1a8) = 3; }
                if (!enemyVisible && Actor_CheckGunBlockedByWallWhileMoving(actor, position, new(outX, outY)))
                {
                    if (dot > 0f) { outX = moveX; outY = moveY; mem.U8(actor + 0x1a8) = 1; }
                    else { outX = -moveX; outY = -moveY; mem.U8(actor + 0x1a8) = 4; }
                }
            }
            else
            {
                if (!enemyVisible) Actor_CheckGunBlockedByWallWhileMoving(actor, position, new(dx, dy));
                outX = -moveX; outY = -moveY;
                mem.U8(actor + 0x1a8) = 4;
            }
            dir = new(outX * lookDist, outY * lookDist, dz);
        }
        Vector3 angles = T6Angles.VecToAngles(dir);                                             // 00903ac2 006d9c60
        Actor_SetDesiredAngles(orientation, angles.X, angles.Y);                                // 00580250 x3
    }

    // ===== t6zm 00564fd0: Actor_FaceLikelyEnemyPath (ECX actor, EDX orientation) =====
    void Actor_FaceLikelyEnemyPath(uint actor, uint orientation)
    {
        if (mem.I32(actor + 0x424) > level_time) return;                                        // sight.faceLikelyEnemyPathNeedCheckTime
        if (Actor_GetAnglesToLikelyEnemyPath(actor))                                            // 00564fe9 00636bf0
        {
            Actor_SetDesiredAngles(orientation, mem.F32(actor + 0x418), mem.F32(actor + 0x41c));
            return;
        }
        uint node = mem.U32(mem.U32(actor + 8) + 0x64);                                         // pClaimedNode
        if (node == 0 || (Database.Memory.U32(node + 4) & 0x8000) == 0) return;
        uint entity = mem.U32(actor + 4);
        if (!Actor_NearNode(new(mem.F32(entity + GE.r_currentOrigin), mem.F32(entity + GE.r_currentOrigin + 4),
                mem.F32(entity + GE.r_currentOrigin + 8)), node)) return;                       // 00565062 0045dcb0
        Actor_SetDesiredAngles(orientation, 0f, Database.Memory.F32(node + 0x24));              // 00565083 004d0620
    }

    // ===== t6zm 0045dcb0 (ECX position, EDX node): within 80 vertically (c3e258 6400) and 15 horizontally (225) =====
    bool Actor_NearNode(Vector3 position, uint node)
    {
        XMemory m = Database.Memory;
        float z = position.Z - m.F32(node + 0x20);
        if (z * z > 6400f) return false;
        float x = m.F32(node + 0x18) - position.X, y = m.F32(node + 0x1c) - position.Y;
        return 225f >= y * y + x * x;
    }

    // ===== t6zm 006a4a30: the angles from the actor to sight.faceLikelyEnemyPathNode (+42c) into +418 =====
    void Actor_SetAnglesToLikelyEnemyPathNode(uint actor)
    {
        uint node = mem.U32(actor + 0x42c), entity = mem.U32(actor + 4);
        XMemory m = Database.Memory;
        float x = m.F32(node + 0x18) - mem.F32(entity + GE.r_currentOrigin);
        float y = m.F32(node + 0x1c) - mem.F32(entity + GE.r_currentOrigin + 4);
        float z = m.F32(node + 0x20) - mem.F32(entity + GE.r_currentOrigin + 8);
        float planar = y * y + x * x;
        if (planar >= 1f)                                                                       // COMISS/JB: unordered copies the angles
        {
            Vector3 angles = T6Angles.VecToAngles(new(x, y, z));                                // 006a4a95 006d9c60
            mem.F32(actor + 0x418) = angles.X; mem.F32(actor + 0x41c) = angles.Y; mem.F32(actor + 0x420) = angles.Z;
            return;
        }
        mem.U32(actor + 0x418) = mem.U32(entity + GE.r_currentAngles);
        mem.U32(actor + 0x41c) = mem.U32(entity + GE.r_currentAngles + 4);
        mem.U32(actor + 0x420) = mem.U32(entity + GE.r_currentAngles + 8);
    }

    // The enemy-team flags of 00636c0f, indexed by the actor's team: allies/axis/... each see every other team but neutral.
    static readonly int[] ActorLikelyEnemyTeamFlags = [0, 0x1fc, 0x1fa, 0x1f6, 0x1ee, 0x1de, 0x1be, 0x17e, 0xfe, 0];

    // ===== t6zm 00460f50 (ECX own sentient, EDX other): the other sentient is ignored =====
    bool Sentient_IsIgnoredBy(uint own, uint other) =>
        mem.U8(other + 0x14) != 0 || (mem.U32(mem.U32(other) + GE.flags) & 4) != 0 ||
        Sentient_GetThreatBias(mem.I32(other + 0x10), mem.I32(own + 0x10)) == int.MinValue;

    uint Actor_LikelyEnemyPathNearestNode(uint sentient, uint consumer)
    {
        uint node = Sentient_NearestNode(sentient);                                             // 005f87d0
        if (node == 0)
            throw Trap(consumer, "Path_NodesVisible (00507030) indexes its cache with a null nearest node");
        return node;
    }

    // ===== t6zm 00636bf0: Actor_GetAnglesToLikelyEnemyPath (ECX) =====
    bool Actor_GetAnglesToLikelyEnemyPath(uint actor)
    {
        uint sentient = mem.U32(actor + 8);
        if (mem.U8(sentient + 0x15) != 0) return false;                                         // bIgnoreAll
        int team = mem.I32(sentient + 4);
        if ((uint)team >= (uint)ActorLikelyEnemyTeamFlags.Length)
            throw Trap(0x00636c53, $"Actor_GetAnglesToLikelyEnemyPath: team {team} outside the ten-entry flag table");
        int teamFlags = ActorLikelyEnemyTeamFlags[team];
        if (mem.U32(actor + 0x42c) != 0)
        {
            if (mem.I32(actor + 0x424) > level_time) return true;
            if (mem.I32(actor + 0x428) > level_time &&
                Actor_ThreatNodesVisible(Actor_LikelyEnemyPathNearestNode(sentient, 0x00636c85), mem.U32(actor + 0x42c)))
            {
                Actor_SetAnglesToLikelyEnemyPathNode(actor);                                    // 00636c93 006a4a30
                mem.I32(actor + 0x424) = level_time + 500;
                return true;
            }
        }
        else if (mem.I32(actor + 0x428) > level_time) return false;
        float bestDistance = float.MaxValue;                                                    // c006e0
        uint best = 0;
        mem.U32(actor + 0x42c) = 0;
        uint pool = LevelU32(GL.level_locals_t.sentients);
        uint entity = mem.U32(actor + 4);
        for (uint i = 0; i < SentientCount; ++i)
        {
            uint other = pool + i * SentientSize;
            if (mem.U8(other + 0x80) == 0) continue;                                            // inuse
            if ((teamFlags & (1 << (mem.I32(other + 4) & 0x1f))) == 0) continue;
            if (Sentient_IsIgnoredBy(mem.U32(actor + 8), other)) continue;                      // 00636d16 00460f50
            ushort owner = mem.U16(mem.U32(actor + 8) + 8);                                     // scriptOwner
            uint otherEntity = mem.U32(other);
            if (owner != 0 && otherEntity == T6GameMemory.Ent(owner - 1)) continue;
            // 00636d48 00420de0: the other sentient's entity origin.
            float y = mem.F32(entity + GE.r_currentOrigin + 4) - mem.F32(otherEntity + GE.r_currentOrigin + 4);
            float x = mem.F32(entity + GE.r_currentOrigin) - mem.F32(otherEntity + GE.r_currentOrigin);
            float z = mem.F32(entity + GE.r_currentOrigin + 8) - mem.F32(otherEntity + GE.r_currentOrigin + 8);
            float distance = y * y + x * x;
            distance += z * z;
            if (mem.U32(otherEntity + GE.client) != 0) distance *= 0.25f;                       // be4e7c
            if (bestDistance > distance) { bestDistance = distance; best = other; }
        }
        if (best == 0)
        {
            mem.I32(actor + 0x428) = mem.I32(actor + 0x424) = level_time + 500;
            return false;
        }
        uint info = Actor_SentientInfo(actor, best);
        uint node = Path_FindFacingNode(Sentient_NearestNode(mem.U32(actor + 8)), best, info);  // 00636e17 006b5030
        if (node == 0)
        {
            mem.I32(actor + 0x428) = mem.I32(actor + 0x424) = level_time + 3000;
            return false;
        }
        mem.U32(actor + 0x42c) = node;
        Actor_SetAnglesToLikelyEnemyPathNode(actor);                                            // 00636e48 006a4a30
        mem.I32(actor + 0x428) = level_time + 3000;
        mem.I32(actor + 0x424) = level_time + 500;
        return true;
    }
}
