using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

// The path-end owners of a code-moved actor (t6zm): Actor_PathEndActions 008f9720, Actor_SkipPathEndActions 008f9570
// (which starts a negotiation traversal: AIS_NEGOTIATION 11) and Actor_IsMovingToMeleeAttack 008f9540. path_t is
// actor+540: pts[32] of 0x1c (vOrigPoint +0, iNodeNum +18), wPathLen +380, wNegotiationStartNode +386, flags +3d0,
// iPathEndTime actor+930, pathEndAnimDistSq actor+934, pathEndAnimNotified actor+938.
internal sealed partial class T6ServerGame
{
    // ===== t6zm 008f9540: Actor_IsMovingToMeleeAttack (ECX) =====
    // meleeAttackDist (+9d4) not 0 (UCOMISS: unordered counts as not equal), useEnemyGoal (+9d8), useMeleeAttackSpot (+9d9).
    bool Actor_IsMovingToMeleeAttack(uint actor) =>
        mem.F32(actor + 0x9d4) != 0f && mem.U8(actor + 0x9d8) != 0 && mem.U8(actor + 0x9d9) != 0;

    // pts[wNegotiationStartNode].vOrigPoint - the entity origin.
    Vector3 Actor_NegotiationPointDelta(uint actor)
    {
        uint entity = mem.U32(actor + 4);
        uint point = actor + 0x540 + (uint)(mem.I16(actor + 0x8c6) * 0x1c);
        return new(mem.F32(point) - mem.F32(entity + GE.r_currentOrigin),
            mem.F32(point + 4) - mem.F32(entity + GE.r_currentOrigin + 4),
            mem.F32(point + 8) - mem.F32(entity + GE.r_currentOrigin + 8));
    }

    // ===== t6zm 006539f0: Path_GetNegotiationScript (ECX path, EDX scr_animscript_t) =====
    // The negotiation start node's authored animscript function (+14) and name (+10); no end function.
    void Path_GetNegotiationScript(uint path, uint script)
    {
        int index = mem.I32(path + (uint)(mem.I16(path + 0x386) * 0x1c) + 0x18);
        if ((uint)index >= (uint)PathNodesInUse)
            throw Trap(0x00653a08, "Path_GetNegotiationScript: the negotiation start point has no loaded node");
        uint node = PathNodeAt(PathNodes, index);                                               // 00653a08 004b60c0
        mem.U32(script) = Database.Memory.U32(node + 0x14);
        mem.U32(script + 4) = 0;
        sl.Scr_SetString(ref mem.U16(script + 8), Database.Memory.U16(node + 0x10));            // 00653a22 005b68f0
    }

    // ===== t6zm 008f9570: Actor_SkipPathEndActions (actor @ESI) =====
    bool Actor_SkipPathEndActions(uint actor)
    {
        if (mem.I32(actor + 0x930) != 0) return false;
        if (mem.I32(actor + 0x1bb0) == 0 && mem.U16(actor + 0x1ba8) == 0x3ff) return true;      // no ground
        uint path = actor + 0x540;
        if ((mem.U32(path + 0x3d0) & 0x40) == 0) return true;                                  // 008f95a6 00643680
        if (mem.I16(path + 0x386) <= 0)                                                         // 008f95b9 0062ba10
        {
            if (mem.U8(actor + 0x938) != 0 || mem.I32(actor + 0x2b0) != 0) return true;
            return Actor_IsMovingToMeleeAttack(actor);                                          // 008f970a 008f9540
        }
        Vector3 delta = Actor_NegotiationPointDelta(actor);
        float vx = mem.F32(actor + 0x1b9c), vy = mem.F32(actor + 0x1ba0), vz = mem.F32(actor + 0x1ba4);
        float speed = vy * vy + vx * vx;
        speed += vz * vz;
        float reach = speed * BitConverter.Int32BitsToSingle(0x3ba3d70a) + BitConverter.Int32BitsToSingle(0x358637bd);
        float planar = delta.Y * delta.Y + delta.X * delta.X;
        if (!(reach >= planar)) return true;                                                    // COMISS/JB
        // 008f966b tu13_zm_check_traversal_max_z (FCOMIP/JAE, then COMISS/JA): a limit that is not <= 0 refuses a node
        // at least that far vertically.
        float maximum = Actor_TraversalMaximumZ();
        if (!(0f >= maximum) && !(maximum > MathF.Abs(delta.Z))) return false;
        if (!Actor_PushState(actor, 11)) return true;                                           // 008f96ab 004abd20
        Path_GetNegotiationScript(path, actor + 0x510);                                         // 008f96c0 006539f0
        mem.F32(actor + 0x1bbc) = delta.X;
        mem.F32(actor + 0x1bc0) = delta.Y;
        mem.F32(actor + 0x1bc4) = delta.Z;
        return true;
    }

    // ===== t6zm 008f9720: Actor_PathEndActions (actor @EAX) =====
    void Actor_PathEndActions(uint actor)
    {
        float endDistSq = mem.F32(actor + 0x934);
        if (endDistSq > 0f)
        {
            uint entity = mem.U32(actor + 4);
            float y = mem.F32(entity + GE.r_currentOrigin + 4) - mem.F32(actor + 0x8d4);
            float x = mem.F32(entity + GE.r_currentOrigin) - mem.F32(actor + 0x8d0);
            float distance = y * y + x * x;
            int number = mem.I32(entity + GE.s_number);
            if (mem.U8(actor + 0x938) != 0)
            {
                if (distance > endDistSq)
                {
                    GscVm.Scr_NotifyNum(inst, number, 0, scr_const["run"], 0);                  // 008f978a 0069f070
                    mem.U8(actor + 0x938) = 0;
                }
            }
            else if (endDistSq > distance && (mem.U32(actor + 0x540 + 0x3d0) & 1) != 0 &&      // 008f97aa 006b9e70
                !Actor_IsMovingToMeleeAttack(actor))
            {
                GscVm.Scr_AddFloat(inst, MathF.Sqrt(distance));                                 // 008f97cc 004e3500
                GscVm.Scr_NotifyNum(inst, number, 0, scr_const["stop_soon"], 1);                // 008f97df 0069f070
                mem.U8(actor + 0x938) = 1;
            }
        }
        if (Actor_SkipPathEndActions(actor)) return;                                            // 008f97ee 008f9570
        if (mem.F32(actor + 0x934) > 0f) return;
        Vector3 delta = Actor_NegotiationPointDelta(actor);
        if (mem.I32(actor + 0x930) == 0)
        {
            float planar = delta.Y * delta.Y + delta.X * delta.X;
            // UCOMISS/JNP: only an ordered zero skips the flags test.
            if (planar != 0f || float.IsNaN(planar))
                if ((mem.U32(actor + 0x540 + 0x3d0) & 1) == 0) return;                          // 008f9897 006b9e70
            float vx = mem.F32(actor + 0x1b9c), vy = mem.F32(actor + 0x1ba0);
            float speed = vx * vx + vy * vy;
            if (planar > speed * 0.0625f) return;                                               // bf2030
            mem.I32(actor + 0x930) = level_time + 500;
        }
        int remaining = unchecked(mem.I32(actor + 0x930) - level_time);
        if (remaining <= 0)
        {
            Actor_ClearPath(actor);                                                             // 008f990b 0054b450
            mem.I32(actor + 0x930) = 0;
            mem.F32(actor + 0x1bbc) = delta.X;
            mem.F32(actor + 0x1bc0) = delta.Y;
            mem.F32(actor + 0x1bc4) = delta.Z;
            return;
        }
        float slopeScale = 1f;
        if (mem.I32(actor + 0x1bb0) != 0) slopeScale /= mem.F32(actor + 0x1bb4);
        float frameFraction = 50f / remaining;                                                  // c4930c
        float scale = (2f - frameFraction) * frameFraction * slopeScale;                        // c4dc88
        mem.F32(actor + 0x1bbc) = delta.X * scale;
        mem.F32(actor + 0x1bc0) = delta.Y * scale;
        mem.F32(actor + 0x1bc4) = delta.Z * scale;
    }

    // ===== t6zm 00582720: Path_HasNegotiationStart (ECX path): wPathLen > 0 and wNegotiationStartNode > 0 =====
    bool Path_HasNegotiationStart(uint path) => mem.I16(path + 0x380) > 0 && mem.I16(path + 0x386) > 0;

    // ===== t6zm 00532380: Actor_Zombie_Negotiation_Start (ECX) =====
    bool Actor_Zombie_Negotiation_Start(uint actor)
    {
        if (!Path_HasNegotiationStart(actor + 0x540)) return false;                             // 00532389 00582720
        Actor_SetOrientMode(actor, 1);                                                          // 0053239b 005afdd0 AI_ORIENT_DONT_CHANGE
        mem.I32(actor + 0x51c) = 2;
        mem.U8(actor + 0x200) = 1;
        mem.F32(actor + 0x9a4) = 0f;                                                            // navigation.prevMoveDir
        mem.F32(actor + 0x9a8) = 0f;
        return true;
    }

    // ===== t6zm 004869e0: Actor_SetAnimScriptWithGoalWeight (ECX actor, EDX script, anim mode, goal weight) =====
    // The script's own anim mode (+52c) when it set one, else the given mode; move mode 0; then the goal weight (+524).
    void Actor_SetAnimScriptWithGoalWeight(uint actor, uint descriptor, int animMode, bool goalWeight)
    {
        int mode = mem.I32(actor + 0x52c);
        Actor_SetAnimScript(actor, descriptor, 0, mode != 0 ? mode : animMode);                 // 006728a0
        mem.U8(actor + 0x524) = goalWeight ? (byte)1 : (byte)0;
    }

    // ===== t6zm 0040c100: Actor_Zombie_Negotiation_Think (ECX) =====
    int Actor_Zombie_Negotiation_Think(uint actor)
    {
        // The anim mode by the traversal's move mode (+51c): 1 -> 4, 3 -> 5, else 6.
        int moveMode = mem.I32(actor + 0x51c);
        int animMode = moveMode == 1 ? 4 : moveMode == 3 ? 5 : 6;
        Actor_SetAnimScriptWithGoalWeight(actor, Actor_CustomAnimScript(actor), animMode, true); // 0040c12d 004869e0
        mem.U32(actor) &= 0xfffffff7;
        mem.U8(actor + 0x1aa) = 1;                                                              // orientation.faceMotion
        if (Actor_IsAnimScriptAlive(actor))                                                     // 0040c13e 00654010
        {
            Actor_PreThink(actor);                                                              // 0040c201 006b6d10
            Actor_UpdateOriginAndAngles(actor);                                                 // 0040c208 005ff9a0
            BG_Actor_UpdateAnimationState(-1, mem.U32(actor + 4));                              // 0040c23a 00507260
            return ActorThinkDone;
        }
        // The traversal's script ended: the node before the negotiation start becomes the nearest node.
        uint path = actor + 0x540;
        if (Path_HasNegotiationStart(path))                                                     // 0040c151 00582720
        {
            int index = mem.I32(path + (uint)((mem.I16(path + 0x386) - 1) * 0x1c) + 0x18);
            if ((uint)index >= (uint)PathNodesInUse)
                throw Trap(0x0040c172, "Actor_Negotiation_Think: the point before the negotiation start has no loaded node");
            uint sentient = mem.U32(actor + 8);
            mem.U32(sentient + 0x6c) = PathNodeAt(PathNodes, index);                           // 0040c172 004b60c0
            mem.U8(sentient + 0x71) = 0;
            mem.U8(sentient + 0x70) = 1;
        }
        mem.Clear(actor + 0x1bbc, 12);                                                          // Physics.vWishDelta
        mem.Clear(actor + 0x1b9c, 12);                                                          // Physics.vVelocity
        // 0040c1d8 00461ea0 YawVectors2D(+164): prevMoveDir = (cos, sin) of the yaw in degrees (c51074), x87 fsincos.
        T6View.SinCos(mem.F32(actor + 0x164) * BitConverter.Int32BitsToSingle(0x3c8efa35), out float sin, out float cos);
        mem.F32(actor + 0x9a4) = cos;
        mem.F32(actor + 0x9a8) = sin;
        Actor_RecalcPath(actor);                                                                // 0040c1e2 00577f60
        Actor_PopState(actor);                                                                  // 0040c1e9 00682590
        return ActorThinkRepeat;
    }
}
