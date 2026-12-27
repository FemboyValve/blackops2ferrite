using System.Numerics;

namespace T6.Game;

// The actor team move: Actor_GetTeamMoveStatus (t6zm 0090b4a0) and its dodge / pile-up owners. Transcribed from the ZM
// disassembly at each cited address, with the MP reconstruction (actor_team_move.cpp, source_part*.cpp: Actor_TeamMove*,
// Path_AttemptDodge, Path_PredictionTrace*) as the reading of the same source. actor_t / sentient_t / path_t offsets are
// the shared MP == ZM layout; path points are pts[i] at path + i * 0x1c (vOrigPoint +0, fDir2D +c, fOrigLength +14,
// iNodeNum +18). team_move_context_t / team_move_other_context_t are the managed records below (their native offsets in
// the comments).
internal sealed partial class T6ServerGame
{
    const int AiTeamMoveTravel = 0, AiTeamMoveWait = 1, AiTeamMoveSlowDown = 2;

    // team_move_context_t (0x178 bytes).
    sealed class TeamMoveContext
    {
        public uint Self;                                     // +0
        public Vector2 VelSelf;                               // +4
        public Vector3 OrgSelf;                               // +c
        public Vector2 VelDirSelf;                            // +18
        public float VelSelfSqrd;                             // +20
        public float DeltaCorrection;                         // +24
        public float IntervalSqrd;                            // +28
        public float WalkIntervalSqrd;                        // +2c
        public float MaxIntervalSqrd;                         // +30
        public int FailedLookahead;                           // +34
        public float DodgePosDeltaLengthSqrd;                 // +38
        public readonly int[] DodgeEntities = new int[72];    // +3c
        public int DodgeEntityCount;                          // +15c
        public uint DodgeOther;                               // +160 sentient_t*
        public bool PileUp;                                   // +164
        public float SlowDownPosDeltaLengthSqrd;              // +168
        public uint SlowDownOther;                            // +16c sentient_t*
        public Vector2 VelSlowDownOther;                      // +170
    }

    // team_move_other_context_t (0x30 bytes).
    sealed class TeamMoveOtherContext
    {
        public uint Other;                                    // +0 sentient_t*
        public Vector3 OrgOther;                              // +4
        public Vector2 VelOther;                              // +10
        public Vector2 Delta;                                 // +18
        public Vector2 Perp;                                  // +20
        public float PosDeltaLengthSqrd;                      // +28
        public float Scale;                                   // +2c
    }

    // PredictionTraceResult.
    const int PredictionTraceSuccess = 0, PredictionTraceHitWorld = 1, PredictionTraceHitEntity = 2;

    Vector3 PathPoint(uint path, int index) => AIPhys_ReadVector(path + (uint)(index * 0x1c));
    void SetPathPoint(uint path, int index, Vector3 v) => AIPhys_WriteVector(path + (uint)(index * 0x1c), v);
    uint ActorPathOf(uint actor) => actor + 0x540;
    int EntityNumber(uint ent) => mem.I32(ent + GE.s_number);

    // ===== t6zm 005681d0: Sentient_IsEnemyTeam(self, other) =====
    // (1 << self.eTeam) & {0, 1fc, 1fa, 1f6, 1ee, 1de, 1be, 17e, fe, 0}[other.eTeam]: the stack table is ten words
    // (005681e0 and 005681e3 zero entries 0 and 9).
    bool Sentient_IsEnemyTeam(uint self, uint other)
    {
        int[] masks = [0, 0x1fc, 0x1fa, 0x1f6, 0x1ee, 0x1de, 0x1be, 0x17e, 0xfe, 0];
        int otherTeam = mem.I32(other + 4);
        if ((uint)otherTeam >= (uint)masks.Length)
            throw Trap(0x00568231, $"Sentient_IsEnemyTeam: team {otherTeam} indexes past the native ten-entry team mask table");
        return ((1 << (mem.I32(self + 4) & 31)) & masks[otherTeam]) != 0;
    }

    // Actor_IsAtGoal (t6zm 00473600) is GActorMoveAlongPath.cs's owner.

    // ===== t6zm 0090a4d0: Actor_TeamMoveCheckWaitTimer (actor @ECX) =====
    bool Actor_TeamMoveCheckWaitTimer(uint actor)
    {
        if (level_time < mem.I32(actor + 0x96c)) return true;
        ushort close = mem.U16(actor + 0x9b0);
        if (close == 0) return false;
        uint other = mem.U32(T6GameMemory.Ent(close - 1) + GL.gentity_t.actor);
        if (other == 0) return false;
        ushort otherClose = mem.U16(other + 0x9b0);
        if (otherClose == 0) return false;
        if (T6GameMemory.Ent(otherClose - 1) == mem.U32(actor + 4)) return false;
        mem.I32(actor + 0x96c) = level_time + 50;
        return true;
    }

    // ===== t6zm 0052d880: Actor_TeamMoveCalcMovementDir(context, &eResult) =====
    bool Actor_TeamMoveCalcMovementDir(TeamMoveContext context, ref int result)
    {
        uint self = context.Self;
        context.VelSelf = new(mem.F32(self + 0x1b9c), mem.F32(self + 0x1ba0));                 // Physics.vVelocity
        context.VelDirSelf = context.VelSelf;
        float length = MathF.Sqrt(context.VelDirSelf.Y * context.VelDirSelf.Y + context.VelDirSelf.X * context.VelDirSelf.X);
        float divisor = -length >= 0f ? 1f : length;
        float inverse = 1f / divisor;
        context.VelDirSelf = new(context.VelDirSelf.X * inverse, context.VelDirSelf.Y * inverse);
        float speed = length;
        if (1f > length)
        {
            context.VelDirSelf = new(mem.F32(self + 0x8e8), mem.F32(self + 0x8ec));             // Path.lookaheadDir
            if (context.VelDirSelf.X == 0f && context.VelDirSelf.Y == 0f)
            {
                if (mem.I16(self + 0x540 + 0x386) <= 0)                                         // 0052d944 0062ba10
                {
                    Actor_ClearPath(self);
                    result = AiTeamMoveWait;
                    return true;
                }
                result = AiTeamMoveTravel;
                return true;
            }
            // c7b974[species]: the species' code move speed.
            float[] speeds = [300f, 300f, 190f, 300f];
            int species = mem.I32(self + 0xc);
            if ((uint)species >= (uint)speeds.Length)
                throw Trap(0x0052d973, $"Actor_TeamMoveCalcMovementDir: species {species} indexes past the native speed table");
            speed = speeds[species];
            context.VelSelf = new(context.VelDirSelf.X * speed, context.VelDirSelf.Y * speed);
        }
        context.VelSelfSqrd = speed * speed;
        return false;
    }

    // ===== t6zm 0090afd0: Actor_TeamMoveInitializeContext(context @ESI, actor @EDI, useInterval, allowGoalPileUp) =====
    void Actor_TeamMoveInitializeContext(uint actor, bool useInterval, bool allowGoalPileUp, TeamMoveContext context)
    {
        float walk;
        if (useInterval)
        {
            float interval = mem.F32(actor + 0x964);                                            // navigation.fInterval
            walk = interval * 0.5f;
            if (37.5f > walk)
            {
                walk = 37.5f;
                if (30f > interval) interval = 30f;
            }
            context.IntervalSqrd = interval * interval;
            walk *= walk;
        }
        else
        {
            context.IntervalSqrd = 900f;
            walk = 1406.25f;
        }
        context.WalkIntervalSqrd = walk;
        float max = context.IntervalSqrd;
        if (!(max - context.VelSelfSqrd >= 0f)) max = context.VelSelfSqrd;
        context.MaxIntervalSqrd = max;
        bool pileUp = mem.U32(actor + 0x97c) != 0 || (allowGoalPileUp && Actor_IsAtGoal(actor));
        context.DodgePosDeltaLengthSqrd = context.MaxIntervalSqrd;
        context.PileUp = pileUp;
        context.DodgeEntityCount = 0;
        context.SlowDownPosDeltaLengthSqrd = context.IntervalSqrd;
        context.DodgeOther = 0;
        context.SlowDownOther = 0;
        context.FailedLookahead = 0.001f >= mem.F32(actor + 0x904) ? 1 : 0;                      // 0090b0b2 00414d40
        context.DeltaCorrection = mem.U8(actor + 0x520) != 0 ? context.VelSelfSqrd * BitConverter.Int32BitsToSingle(0x3c23d70b) : 0f;
    }

    // ===== t6zm 0090a620: Actor_TeamMoveCheckDontDodgeSentient(self, other) =====
    bool Actor_TeamMoveCheckDontDodgeSentient(uint self, uint other)
    {
        uint ent = mem.U32(other);
        uint otherActor = mem.U32(ent + GL.gentity_t.actor);
        if (otherActor != 0)
        {
            uint selfSentient = mem.U32(self + 8);
            if (Sentient_IsEnemyTeam(selfSentient, other) || other == selfSentient) return true;
            uint selfEnt = mem.U32(self + 4);
            if (mem.U32(otherActor + 0x980) == selfEnt) return true;                            // pPileUpEnt
            uint tag = mem.U32(ent + GL.gentity_t.tagInfo);
            return tag != 0 && mem.I32(mem.U32(tag)) == mem.I32(selfEnt);                      // linked to us
        }
        if (mem.U32(ent + GE.client) != 0)
            return (mem.U32(self + 0x1bf8) & 0x2000000) == 0;                                  // Physics.iTraceMask
        int type = mem.U16(ent + GE.s_eType);
        return type is 3 or 4;
    }

    // ===== t6zm 0090a570: Actor_TeamMoveGetEntVelocity(ent @ECX, velocity @ESI) =====
    Vector2 Actor_TeamMoveGetEntVelocity(uint ent)
    {
        uint actor = mem.U32(ent + GL.gentity_t.actor);
        if (actor != 0)
        {
            if (mem.U32(actor + 0x97c) == 0 && mem.U16(actor + 0x9b0) == 0)
                return new(mem.F32(actor + 0x1bbc) * 20f, mem.F32(actor + 0x1bc0) * 20f);       // Physics.vWishDelta * bc6a34
            return Vector2.Zero;
        }
        uint client = mem.U32(ent + GE.client);
        if (client != 0)
            return new(mem.F32(client + 0x34), mem.F32(client + 0x38));                         // ps.velocity
        Span<float> delta = stackalloc float[3];
        BG_EvaluateTrajectoryDelta(ent + 0xc, level_time, delta);                               // 0090a5f5 0048b840
        return new(delta[0], delta[1]);
    }

    // ===== t6zm 0090a6b0: Actor_TeamMoveShouldTryDodgeSentient(context, other context @EDI) =====
    bool Actor_TeamMoveShouldTryDodgeSentient(TeamMoveContext context, TeamMoveOtherContext o)
    {
        uint self = context.Self, other = o.Other;
        if (Actor_TeamMoveCheckDontDodgeSentient(self, other)) return false;                    // 0090a6c9 0090a620
        uint ent = mem.U32(other);
        uint otherActor = mem.U32(ent + GL.gentity_t.actor);
        o.OrgOther = AIPhys_ReadVector(ent + 0x18);                                             // s.lerp.pos.trBase
        if (MathF.Abs(context.OrgSelf.Z - o.OrgOther.Z) >= 80f) return false;
        o.VelOther = Actor_TeamMoveGetEntVelocity(ent);                                          // 0090a722 0090a570
        float limit = mem.U8(self + 0x98c) != 0 ? o.VelOther.X * o.VelOther.X + o.VelOther.Y * o.VelOther.Y : 0f;
        o.Delta = new(o.OrgOther.X - context.OrgSelf.X, o.OrgOther.Y - context.OrgSelf.Y);
        o.PosDeltaLengthSqrd = o.Delta.X * o.Delta.X + o.Delta.Y * o.Delta.Y;
        if (!(limit - context.MaxIntervalSqrd >= 0f)) limit = context.MaxIntervalSqrd;
        if (o.PosDeltaLengthSqrd >= limit) return false;
        o.Scale = (o.Delta.Y * context.VelSelf.Y + context.VelSelf.X * o.Delta.X) - context.DeltaCorrection;
        if (0f >= o.Scale && 0f >= mem.F32(self + 0x8ec) * o.Delta.Y + mem.F32(self + 0x8e8) * o.Delta.X &&
            context.FailedLookahead == 0)
            return false;
        bool close = 900f > o.PosDeltaLengthSqrd;
        float selfVel = mem.F32(self + 0x1b9c) * mem.F32(self + 0x1b9c) + mem.F32(self + 0x1ba0) * mem.F32(self + 0x1ba0);
        bool moving = selfVel >= 1f;
        if (otherActor != 0)
        {
            if (mem.U32(otherActor + 0x97c) == 0 && mem.U16(otherActor + 0x9b0) == 0)
                o.VelOther = new(mem.F32(otherActor + 0x1bbc) * 20f, mem.F32(otherActor + 0x1bc0) * 20f);
            else
                o.VelOther = Vector2.Zero;
            if (close && mem.U16(self + 0x9b0) == 0 &&
                mem.U32(T6GameMemory.Ent(mem.I32(otherActor + 0x1c84)) + GL.gentity_t.sentient) != 0)
                EntHandle_SetEnt(self + 0x9b0, mem.U32(otherActor + 4));                        // 0090a8dc 005ab590
        }
        else
        {
            uint vehicle = mem.U32(ent + (uint)GL.gentity_t.vehicle);
            if (vehicle != 0)
            {
                if (o.PosDeltaLengthSqrd >= context.DodgePosDeltaLengthSqrd) return false;
                if (Sentient_IsEnemyTeam(mem.U32(self + 8), other)) return true;
                o.VelOther = new(mem.F32(vehicle + 0x20c), mem.F32(vehicle + 0x210));           // vehicle phys.vel
            }
            else
            {
                if (o.PosDeltaLengthSqrd >= context.DodgePosDeltaLengthSqrd) return false;
                if ((mem.U32(self + 0x1bf8) & 0x2000000) == 0) return false;
                if (Sentient_IsEnemyTeam(mem.U32(self + 8), other)) return true;
                uint client = mem.U32(ent + GE.client);
                o.VelOther = new(mem.F32(client + 0x34), mem.F32(client + 0x38));              // ps.velocity
            }
        }
        float otherVel = o.VelOther.X * o.VelOther.X + o.VelOther.Y * o.VelOther.Y;
        bool faster = !(1f > otherVel) && otherVel * 25f > selfVel;
        bool selfPileUp = mem.U32(self + 0x97c) == self;
        bool forward = true;
        if (!selfPileUp && faster)
        {
            if (o.PosDeltaLengthSqrd >= context.IntervalSqrd) return false;
            float dot = context.VelSelf.X * o.VelOther.X + o.VelOther.Y * context.VelSelf.Y;
            if (0f > dot)
            {
                if (!context.PileUp && (moving || !close))
                {
                    if (EntityNumber(mem.U32(self + 4)) <= EntityNumber(ent)) return false;
                    forward = false;
                }
            }
            else
            {
                if (0f >= context.DeltaCorrection + o.Scale) return false;
                if (otherActor == 0) goto Distances;
                if (EntityNumber(mem.U32(self + 4)) > EntityNumber(ent) &&
                    context.DeltaCorrection > o.VelOther.X * o.Delta.X + o.Delta.Y * o.VelOther.Y)
                    return false;
            }
        }
        if (otherActor != 0)
            context.DodgeEntities[context.DodgeEntityCount++] = EntityNumber(mem.U32(otherActor + 4));
        Distances:
        if (o.PosDeltaLengthSqrd >= context.DodgePosDeltaLengthSqrd) return false;
        if (selfPileUp || !faster) return true;
        if (o.PosDeltaLengthSqrd >= context.SlowDownPosDeltaLengthSqrd) return false;
        if (!forward) return true;
        context.SlowDownPosDeltaLengthSqrd = o.PosDeltaLengthSqrd;
        context.SlowDownOther = other;
        context.VelSlowDownOther = o.VelOther;
        return false;
    }

    // ===== t6zm 0049abc0: Path_GetLookaheadPoint(path @ECX, origin @EDX, out) =====
    bool Path_GetLookaheadPoint(uint path, Vector3 origin, out Vector2 point)
    {
        point = default;
        if (!(mem.I16(path + 0x380) > 1) || (mem.U32(path + 0x3d0) & 1) != 0) return false;
        float dist = mem.F32(path + 0x3c0);
        if (!(60f - dist >= 0f)) dist = 60f;
        point = new(mem.F32(path + 0x3a8) * dist + origin.X, mem.F32(path + 0x3ac) * dist + origin.Y);
        return true;
    }

    // ===== t6zm 0090aaf0: Actor_TeamMoveTryDodge(context @EDI, other context @ESI) =====
    bool Actor_TeamMoveTryDodge(TeamMoveContext context, TeamMoveOtherContext o)
    {
        uint self = context.Self, path = ActorPathOf(self);
        float cross = o.Delta.Y * context.VelDirSelf.X - context.VelDirSelf.Y * o.Delta.X;
        cross *= cross;
        float room = 900f - cross;
        if (0f >= room) return false;
        float along = (context.VelDirSelf.Y * o.Delta.Y + context.VelDirSelf.X * o.Delta.X) - mem.F32(path + 0x3c0);
        if (along > 0f && along * along >= (room + 1406.25f) - 900f) return false;
        if (context.FailedLookahead != 0) return true;
        o.Scale /= context.VelSelfSqrd;
        float negScale = -o.Scale;
        o.Perp = new(context.VelSelf.X * negScale + o.Delta.X, negScale * context.VelSelf.Y + o.Delta.Y);
        bool viaDelta = false;                                                                  // 0090ace2
        if (EntityNumber(mem.U32(o.Other)) == mem.I16(path + 0x38c))                           // Path.wDodgeEntity
        {
            if (!context.PileUp)
            {
                if (mem.U8(self + 0x520) != 0 && level_time < mem.I32(self + 0x970))
                {
                    if (0f >= o.Scale) return false;
                    if (!(o.Perp.X * o.Perp.X + o.Perp.Y * o.Perp.Y < 900f)) return false;
                    viaDelta = true;
                }
            }
            else if ((mem.I16(path + 0x384) != 0 || (mem.U32(path + 0x3d0) & 2) != 0) && (mem.U32(path + 0x3d0) & 1) == 0 &&
                MathF.Sqrt(o.PosDeltaLengthSqrd) + 37.5f > mem.F32(path + 0x3c0))
                return true;
        }
        Vector2 point;
        if (!viaDelta)
        {
            if (o.Perp.X * o.Perp.X + o.Perp.Y * o.Perp.Y >= 1406.25f)
            {
                if (o.PosDeltaLengthSqrd >= 3600f) return false;
                if (!Path_GetLookaheadPoint(path, context.OrgSelf, out point)) return false;  // 0090ac4b 0049abc0
                o.Delta = new(o.OrgOther.X - point.X, o.OrgOther.Y - point.Y);
                goto Recheck;
            }
            if (!(0f < o.Scale))
            {
                if (o.PosDeltaLengthSqrd >= 3600f) return false;
                if (!Path_GetLookaheadPoint(path, context.OrgSelf, out point)) return true;
                o.Delta = new(o.OrgOther.X - point.X, o.OrgOther.Y - point.Y);
                goto Recheck;
            }
        }
        if (!Path_GetLookaheadPoint(path, context.OrgSelf, out point)) return true;           // 0090acec 0049abc0
        o.Delta = new(o.OrgOther.X - point.X, o.OrgOther.Y - point.Y);
        if (0f >= context.VelSelf.X * o.Delta.X + o.Delta.Y * context.VelSelf.Y) return true;
        Recheck:
        float lookX = mem.F32(path + 0x3a8), lookY = mem.F32(path + 0x3ac);                    // Path.lookaheadDir
        o.Scale = lookY * o.Delta.Y + lookX * o.Delta.X;
        if (0f >= o.Scale) return false;
        float s = -o.Scale;
        o.Perp = new(lookX * s + o.Delta.X, lookY * s + o.Delta.Y);
        return !(o.Perp.X * o.Perp.X + o.Perp.Y * o.Perp.Y >= 900f);
    }

    // ===== t6zm 0090add0: Actor_TeamMoveConsiderSlowDown(context @EAX, &eResult) =====
    bool Actor_TeamMoveConsiderSlowDown(TeamMoveContext context, ref int result)
    {
        float slow = context.SlowDownPosDeltaLengthSqrd;
        if (!(context.DodgePosDeltaLengthSqrd > slow)) return true;
        uint other = context.SlowDownOther;
        uint otherActor = mem.U32(mem.U32(other) + GL.gentity_t.actor);
        if (otherActor == 0 || 0f > context.VelSelf.Y * context.VelSlowDownOther.Y + context.VelSelf.X * context.VelSlowDownOther.X)
        {
            mem.I32(context.Self + 0x96c) = level_time + 500;
            return false;
        }
        byte moveMode = mem.U8(otherActor + 0x520);
        bool run = moveMode == 3;
        bool walk = moveMode == 2 && slow >= context.WalkIntervalSqrd;
        if (mem.I32(otherActor + 0x528) == 1 && (run || walk))
        {
            result = AiTeamMoveSlowDown;
            return true;
        }
        context.DodgeOther = other;
        context.DodgePosDeltaLengthSqrd = slow;
        return true;
    }

    // ===== t6zm 0090ae90: Actor_TeamMoveNoDodge(eResult @EAX, context @EDX) =====
    int Actor_TeamMoveNoDodge(TeamMoveContext context, int result)
    {
        uint self = context.Self, path = ActorPathOf(self);
        if (context.FailedLookahead == 0 && context.SlowDownOther != 0 &&
            context.VelSelfSqrd > context.VelSlowDownOther.X * context.VelSlowDownOther.X + context.VelSlowDownOther.Y * context.VelSlowDownOther.Y)
        {
            if (mem.I16(path + 0x384) == 0) mem.I16(path + 0x384) = -1;                         // Path.wDodgeCount
            mem.I16(path + 0x38c) = unchecked((short)EntityNumber(mem.U32(context.SlowDownOther)));
            return AiTeamMoveTravel;
        }
        short dodgeCount = mem.I16(path + 0x384);
        if (dodgeCount != 0)
        {
            short dodgeEntity = mem.I16(path + 0x38c);
            if (dodgeEntity != 0x3ff && !(dodgeCount < 0 && 37.5f > mem.F32(path + 0x3c0)))
            {
                Vector3 other = AIPhys_ReadVector(T6GameMemory.Ent(dodgeEntity) + GE.r_currentOrigin);
                float x = context.OrgSelf.X - other.X, y = context.OrgSelf.Y - other.Y;
                if (3600f > y * y + x * x) return result;
            }
            if (dodgeCount < 0) mem.I16(path + 0x384) = 0;
        }
        if (mem.I16(path + 0x38c) != 0x3ff)
        {
            mem.I16(path + 0x38c) = 0x3ff;
            if (mem.U8(self + 0x520) == 0 && level_time >= mem.I32(self + 0x970)) return AiTeamMoveWait;
        }
        mem.I32(self + 0x970) = 0;
        return result;
    }

    // ===== t6zm 0090b3f0: Actor_WaitBeforeMoveStart(actor @EDX, context @ESI, vVelPerp @EDI) =====
    bool Actor_WaitBeforeMoveStart(uint actor, TeamMoveContext context, Vector2 velPerp)
    {
        if (mem.I32(actor + 0x974) == 0) mem.I32(actor + 0x974) = level_time + 1000;            // navigation.stoppedWaitStartTime
        uint otherActor = mem.U32(mem.U32(context.DodgeOther) + GL.gentity_t.actor);
        if (otherActor != 0)
        {
            ushort waitEnt = mem.U16(otherActor + 0x978);
            if (waitEnt != 0 && T6GameMemory.Ent(waitEnt - 1) == mem.U32(actor + 4)) return false;
        }
        if (!(4900f > context.DodgePosDeltaLengthSqrd)) return false;                            // c48924
        int start = mem.I32(actor + 0x974);
        if (level_time < start) return true;
        if (level_time > start + 10000) return false;
        if (otherActor != 0 && mem.I32(otherActor + 0x974) != 0) return true;
        return velPerp.X * velPerp.X + velPerp.Y * velPerp.Y > 1f;
    }

    // ===== t6zm 0090b370: Actor_TeamMoveCheckPileup(otherActor @EDI, actor @ESI) =====
    bool Actor_TeamMoveCheckPileup(uint actor, uint otherActor)
    {
        if (otherActor == 0) return false;
        Actor_UpdatePileUp(otherActor);                                                         // 0090b376 00663000
        uint pile = mem.U32(otherActor + 0x97c);
        if (pile == 0 || pile == actor) return false;
        if (mem.U32(otherActor + 0x980) == mem.U32(actor + 4)) return false;
        if (mem.I32(actor + 0x10 + mem.U32(actor + 0x40) * 4) == 3) return false;               // AIS_GRENADE_RESPONSE
        if (mem.I16(actor + 0x8c4) < 0) mem.I16(actor + 0x8c4) = 0;
        mem.U32(actor + 0x97c) = mem.U32(otherActor + 0x97c);
        mem.U32(actor + 0x980) = mem.U32(otherActor + 0x980);
        mem.I32(actor + 0x970) = 0;
        mem.I32(actor + 0x96c) = level_time + 500;
        return true;
    }

    // ===== t6zm 0090b0e0: Actor_TeamMoveTrimPath(path @ESI, context @EDI) =====
    int Actor_TeamMoveTrimPath(uint path, TeamMoveContext context)
    {
        int last = mem.I16(path + 0x380) - 1, index = last;
        short dodgeCount = mem.I16(path + 0x384);
        if (dodgeCount > 0) index -= dodgeCount;
        int next = mem.I16(path + 0x388);
        if (index > next) index = next;
        float limit = context.DodgePosDeltaLengthSqrd;
        if (index == last)
        {
            float x = context.OrgSelf.X - mem.F32(path + 0x3e4), y = context.OrgSelf.Y - mem.F32(path + 0x3e8);   // vCurrPoint
            if (y * y + x * x >= limit) return index;
            --index;
        }
        int negotiation = mem.I16(path + 0x386);
        for (; index >= negotiation; --index)
        {
            Vector3 point = PathPoint(path, index);
            float x = context.OrgSelf.X - point.X, y = context.OrgSelf.Y - point.Y;
            if (y * y + x * x >= limit) return index;
        }
        return index;
    }

    // G_TraceCapsule (t6zm 006f0360) for the prediction trace: the static world, then the entities; with the col_context
    // collide_entity_func 00489ad0 an entity collides only without an avoidance agent (avoidHandle 0x61).
    T6Trace Path_PredictionCapsuleTrace(Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, int passEntityNum, uint mask,
        bool skipAvoidanceAgents)
    {
        if (!skipAvoidanceAgents)
            return GTraceWorld.HandlerTrace(start, mins, maxs, end, passEntityNum, mask);
        T6Trace trace = T6CmTrace.StaticHandlerTrace(LevelCollision.Geometry, start, mins, maxs, end, mask);
        SV_TraceCapsuleEntities(start, mins, maxs, end, passEntityNum, mask, ref trace,
            collideEntity: number => mem.U8(T6GameMemory.Ent(number) + GL.gentity_t.avoidHandle) == 0x61);
        return trace;
    }

    // ===== t6zm 0060af00: Path_PredictionTrace(start @ECX, end @EDX, entIgnore, mask, vTraceEndPos, stepheight,
    //       allowStartSolid, radius, height, flying, skipAvoidanceAgents) =====
    bool Path_PredictionTrace(Vector3 start, Vector3 wanted, int entIgnore, uint mask, out Vector3 endPos, float stepheight,
        bool allowStartSolid, float radius, float height, bool flying, bool skipAvoidanceAgents)
    {
        Vector3 mins, maxs;
        if (flying)
        {
            mins = new(-28f, -28f, -46f);                                                       // c37310 / bf72a4
            maxs = new(28f, 28f, 10f);                                                          // c582b4 / c0ecfc
        }
        else if (radius > 0f)
        {
            stepheight = (radius * BitConverter.Int32BitsToSingle(0x3d888889) - 1f) * 18f * 0.5f + 18f;   // c21920
            mins = new(-radius, -radius, 0f);
            maxs = new(radius, radius, height);
        }
        else
        {
            radius = 15f; height = 48f;
            mins = new(-15f, -15f, 0f);
            maxs = new(15f, 15f, 48f);
        }
        Vector3 end = wanted;
        if (!flying)
        {
            mins.Z += stepheight;
            if (15f >= radius || start.Z - wanted.Z >= 0f) end.Z = start.Z;
        }
        Vector3 current = start;
        if (skipAvoidanceAgents) mask &= 0xffff7fff;
        while (true)
        {
            T6Trace trace = Path_PredictionCapsuleTrace(current, mins, maxs, end, entIgnore, mask, skipAvoidanceAgents);
            float f = trace.Fraction;
            endPos = new((end.X - current.X) * f + current.X, (end.Y - current.Y) * f + current.Y, (end.Z - current.Z) * f + current.Z);
            if (trace.StartSolid)
            {
                if (!allowStartSolid) return false;
                if (radius > 10f)
                {
                    radius -= 5f; height -= 5f;
                    mins = new(-radius, -radius, 0f);
                    maxs = new(radius, radius, height);
                    continue;
                }
            }
            if (0.001f > f) return false;
            if (!trace.AllSolid && f == 1f)
            {
                if (flying) return true;
                Vector3 down = new(endPos.X, endPos.Y, current.Z - height);
                Vector3 downStart = new(endPos.X, endPos.Y, current.Z);
                T6Trace ground = Path_PredictionCapsuleTrace(downStart, mins, maxs, down, entIgnore, mask, skipAvoidanceAgents);
                float g = ground.Fraction;
                endPos = new((down.X - downStart.X) * g + downStart.X, (down.Y - downStart.Y) * g + downStart.Y,
                    (down.Z - downStart.Z) * g + downStart.Z);
                if (endPos.Z >= downStart.Z && g != 1f && 0.7f > ground.Normal.Z) return false;   // c44cd0
                endPos.Z += stepheight;
                return height > MathF.Abs(endPos.Z - wanted.Z);
            }
            if (flying) return false;
            int hit = trace.HitType is T6TraceHitType.DynentModel or T6TraceHitType.DynentBrush or T6TraceHitType.Glass ? 0x3fe
                : trace.HitType == T6TraceHitType.Entity ? trace.HitId : 0x3ff;                  // 0060b1f9 0044c430
            uint hitEnt = T6GameMemory.Ent(hit);
            if (mem.U32(hitEnt + GL.gentity_t.sentient) != 0)
            {
                // A moving code-driven actor, or one piled up behind the ignored entity, is passed through: the trace
                // repeats skipping avoidance agents.
                uint hitGameObject = mem.U32(hitEnt + GL.gentity_t.actor);
                if (hitGameObject == 0) return false;
                if (!(mem.I32(hitGameObject + 0x528) == 1 && mem.U8(hitGameObject + 0x520) != 0))
                {
                    uint pile = mem.U32(hitGameObject + 0x97c);
                    if (pile == 0 || mem.I32(mem.U32(pile + 4)) != entIgnore) return false;
                }
                skipAvoidanceAgents = true;
                mask &= 0xffff7fff;
            }
            else
            {
                float px = current.X - endPos.X, py = current.Y - endPos.Y;
                if (radius * radius > py * py + px * px) return false;
            }
            Vector3 floorStart = new(endPos.X, endPos.Y, current.Z);
            Vector3 floorEnd = new(endPos.X, endPos.Y, current.Z - height);
            T6Trace floor = Path_PredictionCapsuleTrace(floorStart, mins, maxs, floorEnd, entIgnore, mask, skipAvoidanceAgents);
            float h = floor.Fraction;
            endPos = new((floorEnd.X - floorStart.X) * h + floorStart.X, (floorEnd.Y - floorStart.Y) * h + floorStart.Y,
                (floorEnd.Z - floorStart.Z) * h + floorStart.Z);
            if (endPos.Z >= floorStart.Z && h != 1f && 0.7f > floor.Normal.Z) return false;
            current = new(endPos.X, endPos.Y, endPos.Z + stepheight);
            end.Z = current.Z;
        }
    }

    // ===== t6zm 0062d260: Path_LookaheadPredictionTrace (path @ECX, start @EDX, end) =====
    // A dodged actor is traced as an entity first (00611ed0, success only); a dodged non-actor adds the
    // avoidance-agent contents (0x2820011). A bad-placed next node is tested against its cylinders (004b39d0).
    bool Path_LookaheadPredictionTraceZm(uint path, Vector3 start, Vector3 end)
    {
        uint mask = 0x820011;
        int dodge = mem.U16(path + 0x38c);
        if (mem.U16(path + 0x384) != 0 && dodge != 0x3ff)
        {
            if (mem.U32(T6GameMemory.Ent((short)dodge) + GL.gentity_t.actor) != 0)
                return Path_PredictionTraceCheckForEntities(start, end, [(short)dodge], 1, mem.I32(path + 0x408), mask,
                    out _) == PredictionTraceSuccess;                                           // 0062d2c1 00611ed0
            mask = 0x2820011;
        }
        uint flags = mem.U32(path + 0x3d0);
        if ((flags & 0x30000) != 0) mask |= 0x211;
        short next = mem.I16(path + 0x388);
        if ((flags & 0x2000) == 0 && next != 0)
        {
            int index = mem.I32(path + (uint)(next * 0x1c) + 0x18);
            // hasBadPlaceLink (0062d31f), then the cylinders of the path's team bit (team clamped to 3, 0062d325..0062d33a).
            if (index >= 0 && Database.Memory.U8(PathNodeAt(PathNodes, index) + 0x70) != 0 &&  // 0062d317 004b60c0
                Path_CheckLineSegmentIntersectsAnyBadPlaceCylinder(start, end, 1 << Math.Min(mem.I32(path + 0x3dc), 3))) // 004b39d0
                return false;
        }
        return Path_PredictionTrace(start, end, mem.I32(path + 0x408), mask, out _, 18f, true,       // 0062d3ab 0060af00
            mem.F32(path + 0x40c), mem.F32(path + 0x410), (flags & 0x10000) != 0, (flags & 0x80000) != 0);
    }

    // ===== t6zm 00611ed0: Path_PredictionTraceCheckForEntities(start @ECX, end @EDX, entities, count, entIgnore, mask, out) =====
    // The dodge entities first, as a (-15 -15 step)..(15 15 48) box sight trace (step 10 for a prone actor, else 18) at
    // the start's height; a hit leaves the start as the end position. Then the world prediction trace.
    int Path_PredictionTraceCheckForEntities(Vector3 start, Vector3 end, int[] entities, int count, int entIgnore, uint mask,
        out Vector3 endPos)
    {
        var clip = new SightClip { Mask = 0xffffffff };
        clip.Maxs[0] = 15f; clip.Maxs[1] = 15f; clip.Maxs[2] = 48f;                             // c7d0d8 / c51330
        clip.Mins[0] = -15f; clip.Mins[1] = -15f;                                               // c7d0cc
        clip.Start[0] = start.X; clip.Start[1] = start.Y; clip.Start[2] = start.Z;
        clip.End[0] = end.X; clip.End[1] = end.Y; clip.End[2] = start.Z;
        for (int i = 0; i < count; ++i)
        {
            uint ent = T6GameMemory.Ent(entities[i]);
            uint actor = mem.U32(ent + GL.gentity_t.actor);
            clip.Mins[2] = actor != 0 && mem.U8(actor + 0x1bf4) != 0 ? 10f : 18f;              // Physics.prone: c0ecfc / bcd8d8
            if (SV_SightTraceCapsuleToEntity(clip, entities[i]) != 0)                           // 00611fbd 0068d650
            {
                endPos = start;
                return PredictionTraceHitEntity;
            }
        }
        return Path_PredictionTrace(start, end, entIgnore, mask, out endPos, 18f, true, 0f, 0f, false, false)   // 00612006 0060af00
            ? PredictionTraceSuccess : PredictionTraceHitWorld;
    }

    // ===== t6zm 008ffe20: Path_CheckNodeCountForDodge(extra @ECX, &pt, &nodeIndex) =====
    // Room for the inserted dodge points: past nodeIndex + extra - 31 (32 points) the goal-side points are trimmed.
    void Path_CheckNodeCountForDodge(uint path, int extra, ref int nodeIndex)
    {
        int trim = nodeIndex + extra - 0x1f;
        if (trim <= 0) return;
        Path_TrimLastNodes(path, trim, false);                                                  // 008ffe37 008ff330
        nodeIndex -= trim;
    }

    // Normalises a path point's fDir2D toward `to`, storing the length (pt.fDir2D / fOrigLength). No zero guard, as retail.
    void Path_SetPointDirection(uint path, int index, Vector2 from)
    {
        uint pt = path + (uint)(index * 0x1c);
        float dx = mem.F32(pt) - from.X;
        mem.F32(pt + 0xc) = dx;
        float dy = mem.F32(pt + 4) - from.Y;
        mem.F32(pt + 0x10) = dy;
        float length = MathF.Sqrt(dy * dy + dx * dx);
        float inverse = 1f / length;
        mem.F32(pt + 0xc) = inverse * dx;
        mem.F32(pt + 0x10) = dy * inverse;
        mem.F32(pt + 0x14) = length;
    }

    // ===== t6zm 005f1420: Path_AttemptDodge(path @ECX, vOrg @EDX, start, end, startIndex, entities, count, entIgnore,
    //       mask, checkLookahead) =====
    bool Path_AttemptDodge(uint path, Vector3 origin, Vector3 dodgeStart, Vector3 dodgeEnd, int startIndex, int[] entities,
        int count, int entIgnore, uint mask, bool checkLookahead)
    {
        Path_PredictionTraceCheckForEntities(origin, dodgeStart, entities, count, entIgnore, mask, out Vector3 newStart);
        Path_PredictionTraceCheckForEntities(newStart, dodgeEnd, entities, count, entIgnore, mask, out Vector3 newEnd);
        int nodeIndex = startIndex;
        if (nodeIndex >= mem.I16(path + 0x386))
        {
            if (Path_PredictionTraceCheckForEntities(newEnd, PathPoint(path, nodeIndex), entities, count, entIgnore, mask, out _)
                == PredictionTraceSuccess)
                goto TrimAtPoint;
            int maxIndex = mem.I16(path + 0x380) - 2;
            short dodgeCount = mem.I16(path + 0x384);
            if (dodgeCount > 0) maxIndex -= dodgeCount;
            if (nodeIndex < maxIndex)
            {
                int next = nodeIndex + 1;
                do
                {
                    ++nodeIndex;
                    ++next;
                    Vector3 point = PathPoint(path, nodeIndex + 1);
                    float dx = origin.X - point.X, dy = origin.Y - point.Y;
                    if (1406.25f > dy * dy + dx * dx) break;
                } while (next < maxIndex);
                if (Path_PredictionTraceCheckForEntities(newEnd, PathPoint(path, nodeIndex), entities, count, entIgnore, mask, out _)
                    == PredictionTraceSuccess)
                    goto TrimAtPoint;
            }
        }
        if (!checkLookahead) return false;
        {
            float dx = newEnd.X - newStart.X, dy = newEnd.Y - newStart.Y;
            float length = MathF.Sqrt(dx * dx + dy * dy);
            float inverse = 1f / (-length >= 0f ? 1f : length);
            if (15f >= length)
                newEnd = newStart;
            else
                newEnd = new(newEnd.X - dx * inverse * 15f, newEnd.Y - dy * inverse * 15f, newEnd.Z);
        }
        nodeIndex = mem.I16(path + 0x388);                                                      // Path.lookaheadNextNode
        float lookDist = mem.F32(path + 0x3c0);
        Vector3 look = new(mem.F32(path + 0x3a8) * lookDist + origin.X, mem.F32(path + 0x3ac) * lookDist + origin.Y,
            PathPoint(path, nodeIndex).Z);
        int result = Path_PredictionTraceCheckForEntities(newEnd, look, entities, count, entIgnore, mask, out _);
        if (result == PredictionTraceHitWorld) return false;
        if (result == PredictionTraceHitEntity)
        {
            // 005f16aa: project the dodge end onto the lookahead line, 15 units past.
            float lx = mem.F32(path + 0x3a8), ly = mem.F32(path + 0x3ac);
            float dist = (newEnd.Y - origin.Y) * ly + (newEnd.X - origin.X) * lx + 15f;
            look = new(lx * dist + origin.X, ly * dist + origin.Y, look.Z);
            Vector3 dir = look - newEnd;
            float length = MathF.Sqrt(dir.Y * dir.Y + dir.X * dir.X + dir.Z * dir.Z);
            if (-length >= 0f) length = 1f;
            if (MathF.Abs(dir.Z * (1f / length)) > BitConverter.Int32BitsToSingle(0x3f666666)) return false;   // bccfdc
            if (Path_PredictionTraceCheckForEntities(newEnd, look, entities, count, entIgnore, mask, out _) != PredictionTraceSuccess)
                return false;
            if (Path_PredictionTraceCheckForEntities(look, PathPoint(path, nodeIndex), entities, count, entIgnore, mask, out _) !=
                PredictionTraceSuccess)
                return false;
            Path_CheckNodeCountForDodge(path, 3, ref nodeIndex);                                // 005f17e7 008ffe20
            Path_SetPointDirection(path, nodeIndex, new(look.X, look.Y));
            ++nodeIndex;
            SetPathPoint(path, nodeIndex, look);
            mem.I32(path + (uint)(nodeIndex * 0x1c) + 0x18) = -1;
            goto Insert;
        }
        if (Path_PredictionTraceCheckForEntities(look, PathPoint(path, nodeIndex), entities, count, entIgnore, mask, out _) !=
            PredictionTraceSuccess)
            return false;
        Path_CheckNodeCountForDodge(path, 3, ref nodeIndex);                                    // 005f18bf 008ffe20
        {
            uint pt = path + (uint)(nodeIndex * 0x1c);
            float toNext = mem.F32(path + 0x3c8);                                               // Path.fLookaheadDistToNextNode
            float negative = -toNext;
            mem.F32(pt + 0x1c) = mem.F32(pt + 0xc) * negative + mem.F32(pt);
            mem.F32(pt + 0x20) = mem.F32(pt + 0x10) * negative + mem.F32(pt + 4);
            float z = mem.F32(pt + 8);
            mem.F32(pt + 0x24) = z - (z - mem.F32(pt + 0x24)) * toNext / mem.F32(pt + 0x14);
            mem.F32(pt + 0x14) = toNext;
            ++nodeIndex;
            mem.I16(path + 0x388) = (short)nodeIndex;
            mem.F32(path + 0x3c8) = 0f;
            mem.I32(pt + 0x1c + 0x18) = -1;
        }
        goto Insert;
        TrimAtPoint:
        {
            int trim = nodeIndex - 0x1d;
            if (trim > 0)
            {
                Path_TrimLastNodes(path, trim, false);                                          // 005f195a 008ff330
                nodeIndex -= trim;
            }
        }
        Insert:
        mem.I16(path + 0x384) = 0;                                                              // Path.wDodgeCount
        {
            Vector3 point = PathPoint(path, nodeIndex);
            if (point.X != newEnd.X || point.Y != newEnd.Y)
            {
                Path_SetPointDirection(path, nodeIndex, new(newEnd.X, newEnd.Y));
                ++nodeIndex;
                ++mem.I16(path + 0x384);
                SetPathPoint(path, nodeIndex, newEnd);
                mem.I32(path + (uint)(nodeIndex * 0x1c) + 0x18) = -1;
            }
        }
        if (newStart.X != newEnd.X || newStart.Y != newEnd.Y)
        {
            uint pt = path + (uint)(nodeIndex * 0x1c);
            float dx = newEnd.X - newStart.X, dy = newEnd.Y - newStart.Y;
            float length = MathF.Sqrt(dy * dy + dx * dx);
            float inverse = 1f / length;
            mem.F32(pt + 0x10) = inverse * dy;
            mem.F32(pt + 0xc) = inverse * dx;
            mem.F32(pt + 0x14) = length;
            ++nodeIndex;
            ++mem.I16(path + 0x384);
            SetPathPoint(path, nodeIndex, newStart);
            mem.I32(path + (uint)(nodeIndex * 0x1c) + 0x18) = -1;
        }
        {
            uint pt = path + (uint)(nodeIndex * 0x1c);
            mem.F32(path + 0x3e0) = mem.F32(pt - 0x1c + 0x14);                                  // fCurrLength = pt[-1].fOrigLength
            AIPhys_WriteVector(path + 0x3e4, newStart);                                         // vCurrPoint
            mem.F32(pt + 0x14) = 0f;
            mem.F32(pt + 0xc) = 0f;
            mem.F32(pt + 0x10) = 0f;
            mem.U32(path + 0x3d0) &= 0xfffffbbc;
            mem.I16(path + 0x380) = (short)(nodeIndex + 1);
            mem.I16(path + 0x382) = (short)(nodeIndex + 1);
            float amount = mem.F32(path + 0x3c4);
            if (!(512f - amount >= 0f)) amount = 512f;                                           // bd751c
            mem.F32(path + 0x3c4) = amount;
        }
        Path_TransferLookahead(path, origin);                                                   // 005f1b2c 00900a50
        return true;
    }

    // ===== t6zm 0090b280: Actor_TeamMoveTooCloseMoveAway(context @EDX, actor, mask) =====
    // Within 37.5 units of the dodge entity, the dodge origin is first moved directly away from it.
    void Actor_TeamMoveTooCloseMoveAway(uint actor, uint mask, TeamMoveContext context)
    {
        if (!(1406.25f > context.DodgePosDeltaLengthSqrd)) return;
        Vector3 other = AIPhys_ReadVector(mem.U32(context.DodgeOther) + GE.r_currentOrigin);
        float dx = other.X - context.OrgSelf.X, dy = other.Y - context.OrgSelf.Y;
        float length = MathF.Sqrt(dy * dy + dx * dx);
        float inverse = 1f / (-length >= 0f ? 1f : length);
        dx *= inverse; dy *= inverse;
        if (!(37.5f > length)) return;
        Vector3 target = new(other.X - dx * 37.5f, other.Y - dy * 37.5f, other.Z);
        Path_PredictionTraceCheckForEntities(context.OrgSelf, target, context.DodgeEntities, context.DodgeEntityCount,
            EntityNumber(mem.U32(actor + 4)), mask, out Vector3 moved);                         // 0090b35a 00611ed0
        context.OrgSelf = moved;
    }

    // ===== t6zm 0090a530: Actor_TeamMoveCheckWait(path @ECX, moveMode) =====
    bool Actor_TeamMoveCheckWait(uint path, byte moveMode)
    {
        uint flags = mem.U32(path + 0x3d0);
        if (moveMode == 0 && (flags & 2) == 0) return true;
        if (moveMode != 0 && (flags & 2) != 0) return false;
        return 60f > mem.F32(path + 0x3c0) && (flags & 1) == 0;                                // c62678
    }

    // ===== t6zm 0090b4a0: Actor_GetTeamMoveStatus(actor, useInterval, allowGoalPileUp, moving) =====
    int Actor_GetTeamMoveStatus(uint actor, bool useInterval, bool allowGoalPileUp, bool moving)
    {
        var context = new TeamMoveContext { OrgSelf = AIPhys_ReadVector(mem.U32(actor + 4) + GE.r_currentOrigin) };
        int result = AiTeamMoveTravel;
        if (Actor_TeamMoveCheckWaitTimer(actor)) return AiTeamMoveWait;                         // 0090b4e8 0090a4d0
        context.Self = actor;
        if (Actor_TeamMoveCalcMovementDir(context, ref result)) return result;                 // 0090b50e 0052d880
        Actor_TeamMoveInitializeContext(actor, useInterval, allowGoalPileUp, context);          // 0090b544 0090afd0
        Vector2 velPerp = default;
        uint sentients = LevelU32(GL.level_locals_t.sentients);
        for (uint other = sentients; other < sentients + (uint)(SentientCount * SentientSize); other += SentientSize)
        {
            if (mem.U8(other + 0x80) == 0) continue;
            var o = new TeamMoveOtherContext { Other = other };
            if (Actor_TeamMoveShouldTryDodgeSentient(context, o) && Actor_TeamMoveTryDodge(context, o))
            {
                context.DodgePosDeltaLengthSqrd = o.PosDeltaLengthSqrd;
                velPerp = o.VelOther;
                context.DodgeOther = o.Other;
            }
        }
        if (context.SlowDownOther != 0 && !Actor_TeamMoveConsiderSlowDown(context, ref result))  // 0090b5ec 0090add0
            return AiTeamMoveWait;
        mem.U32(actor + 0x97c) = 0;                                                             // 0090b5fe 00628560
        mem.U32(actor + 0x980) = 0;
        if (context.DodgeOther == 0 || mem.U8(actor + 0x98c) != 0 || DvarBool("ai_noDodge"))
            return Actor_TeamMoveNoDodge(context, result);                                     // 0090bbc0 0090ae90
        EntHandle_SetEnt(actor + 0x978, 0);                                                     // 0090b640 005ab590
        uint dodgeOther = context.DodgeOther;
        if (dodgeOther != 0 && !moving && Actor_WaitBeforeMoveStart(actor, context, velPerp))  // 0090b664 0090b3f0
        {
            EntHandle_SetEnt(actor + 0x978, mem.U32(dodgeOther));
            return AiTeamMoveWait;
        }
        uint path = ActorPathOf(actor);
        int dodgeNumber = EntityNumber(mem.U32(dodgeOther));
        if (mem.I16(path + 0x38c) != dodgeNumber)
        {
            mem.I32(actor + 0x970) = 0;                                                         // iTeamMoveDodgeTime
            if (mem.I16(path + 0x384) < 0) mem.I16(path + 0x384) = 0;
            mem.I16(path + 0x38c) = unchecked((short)dodgeNumber);
        }
        if (Sentient_IsEnemyTeam(mem.U32(actor + 8), dodgeOther))                               // 0090b6c6 005681d0
        {
            if (context.DodgePosDeltaLengthSqrd >= 1406.25f) return result;                     // c55a3c
            if (Actor_GetTargetSentient(actor) == dodgeOther) Actor_ClearPath(actor);
            mem.I32(actor + 0x96c) = level_time + 500;
            return AiTeamMoveWait;
        }
        uint otherActor = mem.U32(mem.U32(dodgeOther) + GL.gentity_t.actor);
        bool checkWait = Actor_TeamMoveCheckWait(path, mem.U8(actor + 0x520));                  // 0090b73c 0090a530
        bool enterAtPileup = checkWait;                                                         // 0090b74a jne 0090badf
        while (true)
        {
            if (enterAtPileup)
            {
                enterAtPileup = false;
                goto Pileup;
            }
            // 0090b750
            if (level_time < mem.I32(actor + 0x970)) return result;
            int startIndex = Actor_TeamMoveTrimPath(path, context);                             // 0090b76c 0090b0e0
            bool checkLookahead;
            if (mem.F32(path + 0x3c8) == 0f ||
                !(mem.F32(path + 0x3c0) >= MathF.Sqrt(context.DodgePosDeltaLengthSqrd) + 37.5f))
            {
                checkLookahead = false;
                if (startIndex < mem.I16(path + 0x386)) goto FailedDodge;
            }
            else
                checkLookahead = true;
            uint mask = mem.U32(actor + 0x1bf8) | (otherActor != 0 ? 4u : 0x8004u);           // Physics.iTraceMask
            Actor_TeamMoveTooCloseMoveAway(actor, mask, context);                               // 0090b7df 0090b280
            {
                Vector3 dodge = AIPhys_ReadVector(mem.U32(context.DodgeOther) + GE.r_currentOrigin);
                float dirX = context.VelDirSelf.X, dirY = context.VelDirSelf.Y;
                velPerp = new(dirY * 37.5f, dirX * -37.5f);
                Vector3 start = new((dodge.X - dirX * 37.5f) + velPerp.X, (dodge.Y - dirY * 37.5f) + velPerp.Y, dodge.Z);
                Vector3 end = new(dirX * 75f + start.X, dirY * 75f + start.Y, dodge.Z);
                int self = EntityNumber(mem.U32(actor + 4));
                if (Path_AttemptDodge(path, context.OrgSelf, start, end, startIndex, context.DodgeEntities,
                    context.DodgeEntityCount, self, mask, checkLookahead))                      // 0090b8d1 005f1420
                    break;
                float px = velPerp.X * 2f, py = velPerp.Y * 2f;                                 // c4dc88
                end = new(end.X - px, end.Y - py, end.Z);
                start = new(start.X - px, start.Y - py, start.Z);
                if (Path_AttemptDodge(path, context.OrgSelf, start, end, startIndex, context.DodgeEntities,
                    context.DodgeEntityCount, self, mask, checkLookahead))                      // 0090b96a 005f1420
                    break;
            }
            FailedDodge:
            // 0090b977
            int level = (int)mem.U32(actor + 0x40);
            if (otherActor != 0 && mem.I32(actor + 0x28 + (uint)level * 4) == 100 &&
                (mem.I32(otherActor + 0x28 + (uint)level * 4) != 100 || !Actor_HasPath(otherActor)))
                goto Dodge;
            float dodgeDist = context.DodgePosDeltaLengthSqrd;
            if (dodgeDist >= 1406.25f)
            {
                if (mem.U8(actor + 0x520) != 0) return result;
                if (dodgeDist >= 3600f && (mem.F32(path + 0x3c0) >= 60f || (mem.U32(path + 0x3d0) & 1) != 0))
                    goto Dodge;
            }
            short dodgeCount = mem.I16(path + 0x384);
            if (dodgeCount < 0)
            {
                if (60f > mem.F32(path + 0x3c0) && (mem.U32(path + 0x3d0) & 1) == 0) goto Failsafe;
            }
            else if (dodgeCount == 0 && otherActor != 0)
            {
                int animMode = mem.I32(otherActor + 0x528);
                if ((animMode == 1 || animMode == 7) && mem.U8(otherActor + 0x520) == 0 && Actor_IsAtGoal(otherActor))
                    goto Dodge;
                int state = mem.I32(otherActor + 0x10 + mem.U32(otherActor + 0x40) * 4);
                if (state is 9 or 10) goto Dodge;
            }
            // 0090ba61: every other two-second window
            if ((level_time / 500) % (2000 / 500) != 0) goto Wait;
            if (mem.I16(path + 0x384) >= 0)
            {
                if (mem.I16(path + 0x384) != 0 || context.FailedLookahead != 0) Actor_ClearPath(actor);
                else mem.I16(path + 0x384) = -1;
                goto Wait;
            }
            Failsafe:
            // 0090ba95
            if (otherActor != 0)
            {
                if (mem.I32(otherActor + 0x528) == 1) goto Dodge;
                int state = mem.I32(otherActor + 0x10 + mem.U32(otherActor + 0x40) * 4);
                if (state is 9 or 10) goto Dodge;
            }
            mem.I16(path + 0x384) = 0;
            Wait:
            // 0090bb3f
            if (otherActor == 0 || mem.U32(otherActor + 0x980) != mem.U32(actor + 4))
            {
                mem.U32(actor + 0x97c) = actor;
                mem.U32(actor + 0x980) = mem.U32(context.DodgeOther);
            }
            mem.I32(actor + 0x96c) = level_time + 500;
            return AiTeamMoveWait;
            Dodge:
            // 0090bab3
            mem.I32(actor + 0x970) = level_time + 1000;
            if (mem.U8(actor + 0x520) != 0) return result;
            if (checkWait) return AiTeamMoveWait;
            result = AiTeamMoveWait;
            Pileup:
            // 0090badf
            if (Actor_TeamMoveCheckPileup(actor, otherActor)) return AiTeamMoveWait;            // 0090bae5 0090b370
        }
        // 0090bb87: dodge succeeded
        mem.I32(actor + 0x970) = level_time + 1000;
        return mem.U8(actor + 0x520) != 0 ? result : AiTeamMoveWait;
    }
}
