using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    bool BotHasLookAt(uint record) => (BotSourceNegotiationFlags(record) & 0xc00000) == 0 &&
        (mem.U16(record + BotRecordButtons) & BotLookAtFlag) != 0;
    internal void TestBotProjectMovement(uint entity, Vector3 direction, int speed, T6UserCmd cmd) => BotProjectMovement(entity, direction, speed, cmd);
    void BotClaimPath(uint record)
    {
        int team = mem.I32(mem.U32(mem.U32(record) + GE.client) + GC.sess_cs + GL.clientState_s.team);
        if (team is < 1 or > 8) return;
        for (int i = 0; i < mem.I16(record + 0x43a); ++i)
        {
            int index = mem.I32(record + 0xb8 + (uint)(i * 28) + 24);
            if (index < 0) continue;
            uint node = PathNodeAt(PathNodes, index), users = Database.Memory.U32(node + 0x4c);
            int shift = (team - 1) * 4;
            uint mask = 0xfu << shift;
            Database.Memory.W32(node + 0x4c, (users & ~mask) | (((users & mask) >> shift) + 1u << shift));
        }
    }
    static Vector3 BotNormalized(Vector3 direction)
    {
        float length = MathF.Sqrt(direction.Y * direction.Y + direction.X * direction.X + direction.Z * direction.Z);
        float inverse = 1f / (length > 0f ? length : 1f);
        return new(direction.X * inverse, direction.Y * inverse, direction.Z * inverse);
    }

    // Bot_GetMaxSpeed00571910. Speed is narrowed before the movement projection.
    internal static int BotMaxSpeed(int pathLength, float distance, bool lookAt, float desiredYaw, float baseYaw)
    {
        if (pathLength < 1) return 0;
        int speed = (int)(Math.Clamp(distance * 0.015625f, 0.5f, 1f) * 127f);
        if (!lookAt)
        {
            float error = MathF.Abs(T6BotSteering.WrappedDelta(desiredYaw, baseYaw));
            float yawScale = 1f - error * BitConverter.Int32BitsToSingle(0x3c6a0ea1);
            speed = Math.Min(speed, (int)(Math.Clamp(yawScale, 0.5f, 1f) * 127f));
        }
        return speed;
    }

    void BotProjectMovement(uint entity, Vector3 direction, int speed, T6UserCmd cmd)
    {
        Span<float> axes = stackalloc float[9];
        Vector3 angles = BotVector(entity + GE.r_currentAngles);
        GscBuiltinsCommon.AnglesToAxis([angles.X, angles.Y, angles.Z], axes);
        // Source AnglesToAxis supplies forward/left/up; commands negate left.
        float forward = (axes[1] * direction.Y + axes[0] * direction.X) + axes[2] * direction.Z;
        float left = (axes[4] * direction.Y + axes[3] * direction.X) + axes[5] * direction.Z;
        cmd.Forwardmove = (sbyte)(int)(speed * Math.Clamp(forward, -1f, 1f));
        cmd.Rightmove = (sbyte)(int)(-speed * Math.Clamp(left, -1f, 1f));
    }

    // Bot_UpdateMovement005720e0: real retained entity axes, negotiation and sprint ownership.
    void BotUpdateMovement(uint record, uint client, T6UserCmd cmd)
    {
        uint flags = mem.U32(client + GL.playerState_s.pm_flags);
        if ((flags & 4) != 0) { cmd.Forwardmove = cmd.Rightmove = 0; return; }
        if ((flags & 8) != 0) { cmd.Forwardmove = 127; cmd.Rightmove = 0; return; }
        if (!BotUpdateAvoidance(record, out Vector3 direction)) { cmd.Forwardmove = cmd.Rightmove = 0; return; }
        int speed = BotMaxSpeed(mem.I16(record + 0x438), mem.F32(record + 0x478),
            BotHasLookAt(record), mem.F32(record + 0x9c), mem.F32(record + 0xac));
        uint entity = mem.U32(record);
        uint negotiation = BotSourceNegotiationFlags(record);
        if (negotiation != 0)
        {
            int index = mem.I16(record + 0x43e) - 1;
            if ((negotiation & 0x2000000) == 0 && mem.F32(record + 0x478) < 64f)
            {
                if (BotSourceAtNegotiationBegin(record, client))
                {
                    float[] body = G_GetPlayerBodyViewOrigin(client);
                    direction = BotNormalized(BotVector(record + 0xb8 + (uint)(index * 28)) - new Vector3(body[0], body[1], body[2]));
                }
                speed = 64;
            }
            else if ((negotiation & 0x2000000) != 0 && (mem.U16(record + BotRecordButtons) & 0x10) != 0)
            {
                speed = 127;
                direction = BotNormalized(BotVector(record + 0xb8 + (uint)(index * 28)) - BotVector(entity + GE.r_currentOrigin));
            }
        }
        BotProjectMovement(entity, direction, speed, cmd);
        bool sprintCandidate = speed != 0 && MathF.Abs(T6BotSteering.WrappedDelta(mem.F32(record + 0x9c), mem.F32(record + 0xac))) < 5f
            && mem.F32(record + 0x478) >= DvarFloat("bot_SprintDistance");
        int start = mem.I32(client + GL.playerState_s.sprintState + GL.SprintState.lastSprintStart);
        int end = mem.I32(client + GL.playerState_s.sprintState + GL.SprintState.lastSprintEnd);
        if (!sprintCandidate)
        {
            if (start != 0 && end < start && level_time - start < 3000) cmd.ButtonBits0 |= 0x40000000;
            return;
        }
        int state = mem.I32(client + GL.playerState_s.weaponstate);
        int stance = T6Prone.EffectiveStance(mem.I32(client + GL.playerState_s.viewHeightTarget), mem.I32(client + GL.playerState_s.waterlevel));
        if (state is not (>= 0xb and <= 0x12) && stance == 0) cmd.ButtonBits0 |= 0x40000000;
    }

    bool BotSourceAtNegotiationBegin(uint record, uint client)
    {
        int begin = mem.I16(record + 0x43e);
        if (mem.I16(record + 0x438) <= 0 || begin <= 0 || begin != mem.I16(record + 0x440) || BotSourceNegotiationEnded(record, client)) return false;
        Vector3 previous = BotVector(record + 0xb8 + (uint)((begin - 1) * 28));
        Vector3 next = BotVector(record + 0xb8 + (uint)(begin * 28));
        Vector3 origin = BotVector(mem.U32(record) + GE.r_currentOrigin);
        return Vector3.Distance(origin, previous) < Vector3.Distance(next, previous) + 0.5f;
    }

    // Retail bot_navigation.cpp:350-366: at a negotiation start node whose spawnflags lack 0x2000000
    // (e.g. mantle 0x800000), skip Bot_FarthestSeenNode and face pts[wNegotiationStartNode - 1] directly.
    internal (uint Node, uint NegotiationFlags) BotSelectNavigationFacingNode(uint record)
    {
        int negotiationStart = mem.I16(record + 0x43e);
        if (negotiationStart >= 1 && mem.I16(record + 0x440) == negotiationStart)
        {
            int startNodeIndex = mem.I32(record + 0xb8 + (uint)(negotiationStart * 28) + 24);
            uint spawnflags = startNodeIndex < 0 ? 0 : Database.Memory.U32(PathNodeAt(PathNodes, startNodeIndex) + (uint)T6.Content.Loader.L.pathnode_constant_t.spawnflags);
            if ((spawnflags & 0x2000000) == 0)
            {
                int endNodeIndex = mem.I32(record + 0xb8 + (uint)((negotiationStart - 1) * 28) + 24);
                uint endNode = endNodeIndex < 0 ? 0 : PathNodeAt(PathNodes, endNodeIndex);
                return (endNode, (spawnflags & 0x800000) != 0 ? 0x800000u : 0u);
            }
            return (BotFarthestSeenNode(record, negotiation: true), 0u);
        }
        return (BotFarthestSeenNode(record, negotiation: false), 0u);
    }

    void BotNavigationSteer(uint record, uint client, T6UserCmd cmd)
    {
        if (mem.I16(record + 0x438) <= 0) return;
        (uint facingNode, uint negotiation) = BotSelectNavigationFacingNode(record);
        Vector3 facing = facingNode == 0 ? BotVector(record + 0x460) : BotNodePosition(facingNode) -
            BotNavigationFacingOrigin(mem.U32(record), client, negotiation);
        float distance = mem.F32(record + 0x478);
        int smoothing = mem.I32(record + 0x48c) == level_time || distance < 64f ? 1 : distance < 128f ? 2 : 4;
        BotSteer(record, client, facing, cmd, smoothing);
    }

    // Bot_Seek00573770. Path request throttling belongs to GetPathToGoal;
    // a rejected request still fails the current goal and releases its ownership.
    void BotSeek(uint record, uint client, uint goal, T6UserCmd cmd)
    {
        Vector3 target = BotVector(goal);
        float radius = mem.F32(goal + 0x10);
        bool needsRoute = mem.I16(record + 0x438) < 1 || Vector3.DistanceSquared(BotVector(record + 0x448), target) >= radius * radius;
        if (needsRoute && !BotBuildRoute(record, target, mem.U32(goal + 0xc)))
        {
            if (mem.I32(goal + 0x1c) != 0)
            {
                BotClearPath(record);
                ushort notify = mem.U16(goal + 0x18);
                if (notify != 0) BotGoalFailureNotify(record, notify);
                mem.I32(goal + 0x1c) = 0;
            }
            if (mem.I16(record + 0x438) < 1) return;
            BotUpdateLookahead(record);
            if (BotHasLookAt(record)) BotUpdateSteeringOnly(record, client, cmd);
            else BotNavigationSteer(record, client, cmd);
            BotUpdateMovement(record, client, cmd);
            return;
        }
        if (mem.I16(record + 0x438) > 0 && Vector3.DistanceSquared(BotVector(record + 0x448), BotVector(mem.U32(record) + GE.r_currentOrigin)) < radius * radius)
        {
            ushort notify = mem.U16(goal + 0x18);
            if (mem.I32(goal + 0x1c) != 0 && notify != 0)
            {
                GscVm.Scr_AddConstString(inst, scr_const["goal"]);
                GscVm.Scr_NotifyNum(inst, mem.I32(mem.U32(record) + GE.s_number), 0, notify, 1);
            }
            return;
        }
        if (BotSourceAtNegotiationBegin(record, client))
        {
            uint negotiation = BotSourceNegotiationFlags(record);
            if ((mem.U32(client + GL.playerState_s.pm_flags) & 4) == 0 && (negotiation & 0x800000) != 0)
            {
                // Source notifies the real script owner at the actual glass hit.
                if ((mem.U32(client + GL.playerState_s.mantleState + GL.MantleState.flags) & 0x10) == 0 &&
                    (mem.U16(record + BotRecordButtons) & 0x10) != 0 &&
                    (svs_clients[mem.I32(mem.U32(record) + GE.s_number)].lastCmd.ButtonBits0 & CmdJump) == 0 && level_time % 1000 == 0)
                    BotMantleGlassTrace(record, client);
                cmd.ButtonBits0 |= CmdJump;
            }
            mem.U16(record + BotRecordButtons) |= 0x10;
        }
        if (BotSourceNegotiationEnded(record, client))
        {
            int index = mem.I16(record + 0x43e) - 1;
            int node = mem.I32(record + 0xb8 + (uint)(index * 28) + 24);
            mem.U16(record + BotRecordButtons) &= unchecked((ushort)~0x10);
            BotBuildRoute(record, target, mem.U32(goal + 0xc), PathNodeAt(PathNodes, node));
            return;
        }
        BotUpdateLookahead(record);
        if (!BotHasLookAt(record)) BotNavigationSteer(record, client, cmd);
        BotUpdateMovement(record, client, cmd);
    }

    void BotMantleGlassTrace(uint record, uint client)
    {
        uint entity = mem.U32(record);
        float[] body = G_GetPlayerBodyViewOrigin(client);
        Vector3 start = new(body[0], body[1], body[2]);
        Vector3 angles = BotVector(entity + GE.r_currentAngles);
        Span<float> axis = stackalloc float[9];
        GscBuiltinsCommon.AnglesToAxis([angles.X, angles.Y, angles.Z], axis);
        Vector3 end = new(axis[0] * 64f + start.X, axis[1] * 64f + start.Y, axis[2] * 64f + start.Z);
        T6Trace trace = G_LocationalTrace(start, end, mem.I32(client + GL.playerState_s.clientNum), 0x11);
        if (trace.HitType != T6TraceHitType.Glass) return;
        Vector3 point = new((end.X - start.X) * trace.Fraction + start.X,
            (end.Y - start.Y) * trace.Fraction + start.Y, (end.Z - start.Z) * trace.Fraction + start.Z);
        GscVm.Scr_AddVector(inst, [point.X, point.Y, point.Z]);
        GscVm.Scr_NotifyNum(inst, mem.I32(entity + GE.s_number), 0, scr_const["glass"], 1);
    }
}
