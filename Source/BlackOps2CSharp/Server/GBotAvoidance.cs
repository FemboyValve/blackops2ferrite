using System.Numerics;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    readonly T6Avoidance avoidance = new();
    // Initialized zero in the unchanged client (021b3de0); its only direct reference is
    // AvoidUpdateOne's read at 00481186. Retain the original disabled production lane.
    const bool AvoidStaticEnabled = false;
    T6CollisionMap? avoidanceCollision;
    int engineNavCrowdReadTime = int.MinValue;
    void AvoidReset()
    {
        avoidance.Reset();
        avoidanceCollision = null;
        EngineNavCrowd?.Clear();
        engineNavCrowdReadTime = int.MinValue;
    }
    byte AvoidAllocate(int entity, Vector3 origin, float radius, float maxSpeed, bool stubborn) =>
        avoidance.Allocate(DvarBool("g_avoidEnabled"), entity, origin, radius, maxSpeed, stubborn);
    int AvoidTeam(int number)
    {
        uint entity = T6GameMemory.Ent(number);
        if (mem.U16(entity + GE.s_eType) == 1)
            return mem.I32(mem.U32(entity + GE.client) + GC.sess_cs + GL.clientState_s.team);
        return mem.U16(entity + GE.s_lerp + GL.LerpEntityState.faction) & 15;
    }
    T6Avoidance.Plane[] AvoidStaticPlanes(T6Avoidance.Agent agent, float inverseHorizon)
    {
        if (!AvoidStaticEnabled) return [];
        avoidanceCollision ??= new T6CollisionMap(T6ClipMap.Parse(LevelCollision.ClipMapBlob));
        return T6Avoidance.StaticPlanes(avoidanceCollision, agent, inverseHorizon);
    }
    void AvoidFreeEntity(uint entity)
    {
        int entNum = mem.I32(entity + GE.s_number);
        if (entNum != 0x3fe)
            EngineNavCrowd?.RemoveAgent(entNum);
        byte handle = mem.U8(entity + GL.gentity_t.avoidHandle);
        if (handle == T6Avoidance.Invalid || entNum == 0x3fe) return;
        avoidance.Free(handle);
        mem.U8(entity + GL.gentity_t.avoidHandle) = T6Avoidance.Invalid;
    }
    void AvoidDisableEntity(uint entity) => avoidance.Disable(mem.U8(entity + GL.gentity_t.avoidHandle));

    // Bot_ShouldAvoid00571cb0 / client0081e540. A ladder negotiation, mantle or
    // ladder movement retains the source lookahead direction, while still updating avoidance state.
    bool BotShouldAvoid(uint record, uint entity, uint client)
    {
        int negotiation = mem.I16(record + 0x43e);
        if (mem.I16(record + 0x438) > 0 && negotiation > 0 && mem.I16(record + 0x440) == negotiation)
        {
            int nodeIndex = mem.I32(record + 0xb8 + (uint)negotiation * 28 + 24);
            if (nodeIndex >= 0)
            {
                uint node = PathNodeAt(PathNodes, nodeIndex);
                if ((Database.Memory.U32(node + (uint)T6.Content.Loader.L.pathnode_constant_t.spawnflags) & 0x800000) != 0)
                    return false;
            }
        }
        return (mem.U32(client + GL.playerState_s.pm_flags) & 0xc) == 0
            && mem.I32(client + GC.sess_cs + GL.clientState_s.team) != 0;
    }

    internal static bool BotAvoidTraceAdmission(Vector3 currentOrigin, Vector3 lookahead, Vector3 avoided,
        Func<Vector3, Vector3, T6Trace> trace)
    {
        float x = avoided.X - lookahead.X, y = avoided.Y - lookahead.Y;
        if (!(225f < y * y + x * x)) return true;
        Vector3 start = new(currentOrigin.X, currentOrigin.Y, currentOrigin.Z + 18f);
        Vector3 end = new(avoided.X, avoided.Y, avoided.Z + 18f);
        T6Trace result = trace(start, end);
        if (result.StartSolid || result.AllSolid) return false;
        if (result.Fraction < 1f)
        {
            float portion = result.Fraction * 0.5f;
            x = currentOrigin.X - (start.X + (end.X - start.X) * portion);
            y = currentOrigin.Y - (start.Y + (end.Y - start.Y) * portion);
            if (y * y + x * x < 225f) return false;
        }
        return true;
    }
    bool BotUpdateAvoidance(uint record, out Vector3 direction)
    {
        uint entity = mem.U32(record), client = mem.U32(entity + GE.client);
        Vector3 position = BotVector(client + GL.playerState_s.origin);
        Vector3 velocity = BotVector(client + GL.playerState_s.velocity);
        Vector3 originalDirection = BotVector(record + 0x460);
        Vector3 lookahead = originalDirection * mem.F32(record + 0x478) + position;
        Vector3 avoided = lookahead;
        float speed = MathF.Sqrt(velocity.X * velocity.X + velocity.Y * velocity.Y);
        byte avoidHandle = mem.U8(entity + GL.gentity_t.avoidHandle);
        bool usedEngineCrowd = false;
        if (EngineNavCrowd is { IsAvailable: true } crowd)
        {
            if (engineNavCrowdReadTime != level_time)
            {
                engineNavCrowdReadTime = level_time;
                crowd.StepRead();
            }
            int entNum = mem.I32(entity + GE.s_number);
            T6Avoidance.Agent? avoidAgent = avoidance.Get(avoidHandle);
            float agentRadius = avoidAgent?.Radius ?? 30f;
            float agentMaxSpeed = avoidAgent?.MaxSpeed ?? MathF.Max(speed, 100f);
            crowd.SyncAgent(entNum, position, lookahead, agentRadius, agentMaxSpeed, shareRoute: true);
            if (crowd.TryGetGuidance(entNum, out Vector2 desiredVel, out bool goalUnreachable)
                && !goalUnreachable
                && float.IsFinite(desiredVel.X) && float.IsFinite(desiredVel.Y))
            {
                float desiredSpeed = MathF.Sqrt(desiredVel.X * desiredVel.X + desiredVel.Y * desiredVel.Y);
                if (desiredSpeed > 0.01f)
                {
                    float dx = lookahead.X - position.X, dy = lookahead.Y - position.Y;
                    float lookaheadDist2D = MathF.Sqrt(dx * dx + dy * dy);
                    float scale = lookaheadDist2D > 1f ? lookaheadDist2D : desiredSpeed;
                    float inv = 1f / desiredSpeed;
                    avoided.X = desiredVel.X * inv * scale + position.X;
                    avoided.Y = desiredVel.Y * inv * scale + position.Y;
                    usedEngineCrowd = true;
                }
            }
        }
        if (!usedEngineCrowd)
        {
            avoidance.UpdateGoal(avoidHandle, position, velocity, ref avoided, ref speed,
                mem.I32(client + GC.sess_cs + GL.clientState_s.team), AvoidTeam, AvoidStaticPlanes);
        }
        direction = originalDirection;
        if (BotShouldAvoid(record, entity, client))
        {
            direction = avoided - position;
            float length = MathF.Sqrt(direction.X * direction.X + direction.Y * direction.Y + direction.Z * direction.Z);
            float inverse = 1f / (length > 0 ? length : 1f);
            direction = new(direction.X * inverse, direction.Y * inverse, direction.Z * inverse);
        }
        return BotAvoidTraceAdmission(BotVector(entity + GE.r_currentOrigin), lookahead, avoided,
            (start, end) => T6CmTrace.StaticHandlerTrace(LevelCollision.Geometry, start, Vector3.Zero, Vector3.Zero, end, 0x20000));
    }
}
