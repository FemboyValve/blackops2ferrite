namespace T6.Game;

internal sealed partial class T6ServerGame
{
    readonly record struct ActorThreatCandidate(uint Entity, int Score, float Distance, float X, float Y);

    // Entire ZM0090c3c0; score slots are local signed integers, not handles.
    // Resetting count deliberately retains unused registered secondary handles.
    void Actor_UpdateSecondaryTargets(uint actor, ReadOnlySpan<ActorThreatCandidate> candidates)
    {
        mem.I32(actor + 0xa80) = 0;
        mem.U8(actor + 0xaac) = 1;
        uint enemy = Actor_GetTargetEntity(actor);
        if (enemy == 0) return;
        uint entity = mem.U32(actor + 4);
        float x = mem.F32(enemy + 0x134) - mem.F32(entity + 0x134);
        float y = mem.F32(enemy + 0x138) - mem.F32(entity + 0x138);
        float z = mem.F32(enemy + 0x13c) - mem.F32(entity + 0x13c);
        float distance = MathF.Sqrt((y * y + x * x) + z * z);
        float inverse = 1f / (distance > 0f || float.IsNaN(distance) ? distance : 1f);
        x *= inverse; y *= inverse;
        float horizontal = MathF.Sqrt(y * y + x * x);
        inverse = 1f / (horizontal > 0f || float.IsNaN(horizontal) ? horizontal : 1f);
        x *= inverse; y *= inverse;
        Span<int> scores = stackalloc int[2];
        foreach (var candidate in candidates)
        {
            if (candidate.Entity == enemy || candidate.Distance > 2048f || 15f > candidate.Distance ||
                (candidate.X == 0f && candidate.Y == 0f) ||
                Actor_SecondaryTargetsSimilar(x, y, candidate.X, candidate.Y, distance, candidate.Distance)) continue;
            int count = mem.I32(actor + 0xa80);
            int selected = count == 0 ? 0 : Actor_ClosestSecondaryDirection(actor, candidate.X, candidate.Y);
            uint record = actor + 0xa84 + (uint)(selected * 20);
            bool append = count == 0 || (count != 2 && !Actor_SecondaryTargetsSimilar(
                mem.F32(record + 4), mem.F32(record + 8), candidate.X, candidate.Y,
                mem.F32(record + 0xc), candidate.Distance));
            if (append)
            {
                selected = count;
                record = actor + 0xa84 + (uint)(count * 20);
            }
            else if (candidate.Score <= scores[selected]) continue;
            Actor_WriteSecondaryTarget(actor, record, candidate.Entity, candidate.Distance, candidate.X, candidate.Y);
            if (append) mem.I32(actor + 0xa80) = count + 1;
            scores[selected] = candidate.Score;
        }
        mem.U8(actor + 0xaac) = Actor_AllSecondaryTargetsForward(actor) ? (byte)1 : (byte)0;
    }

    // Whole ZM005e52f0 caller. Missing debug rendering remains a strict owner
    // dependency. Scoring/navigation and SetEnemy preserve their own gates.
    void Actor_Threat(uint actor)
    {
        if (DvarInt("ai_threatUpdateInterval") != 0)
        {
            if (level_time < mem.I32(actor + 0xa68)) return;
            Actor_ScheduleThreatUpdate(actor);
        }
        mem.I32(actor + 0xa50) = 0;
        if (DvarBool("ai_debugThreatSelection"))
            throw Trap(0x0046c1f0, "Actor_Threat: debug target string/render owner is not ported");
        uint scriptTarget = Actor_GetScriptTarget(actor), self = mem.U32(actor + 8);
        if (mem.U8(self + 0x15) != 0)
        {
            uint current = Actor_GetTargetEntity(actor);
            if (current != 0 && current != scriptTarget) Sentient_SetEnemy(self, 0, true, true);
            return;
        }
        if (scriptTarget != 0 && mem.F32(self + 0x48) == 1f)
        {
            Sentient_SetEnemy(self, scriptTarget, true, true);
            return;
        }
        int mask = EnemyTeamFlags(mem.I32(self + 4)), bestScore = int.MinValue + 1;
        uint best = 0;
        bool preferred = mem.I32(actor + 0xab0) != 0;
        var candidates = new List<ActorThreatCandidate>(SentientCount);
        for (uint candidate = Sentient_FirstSentient(mask); candidate != 0; candidate = Sentient_NextSentient(candidate, mask))
        {
            uint info = Actor_SentientInfo(actor, candidate), other = mem.U32(candidate);
            byte reaction = mem.U8(info + 0x18);
            mem.U8(info + 0x18) = 0;
            if ((mem.I32(info + 0x10) <= 0 && mem.U32(other + GL.gentity_t.vehicle) == 0) ||
                mem.U8(candidate + 0x14) != 0 || (mem.U8(other + 0x188) & 4) != 0 ||
                Sentient_GetThreatBias(mem.I32(candidate + 0x10), mem.I32(self + 0x10)) == int.MinValue) continue;
            uint client = mem.U32(other + GE.client);
            if ((client != 0 && mem.I32(client + 0x5410) != 0) || candidate == self) continue;
            ushort owner = mem.U16(self + 8);
            if (owner != 0 && T6GameMemory.Ent(owner - 1) == other) continue;
            // Every actor candidate is excluded, including shared-owner actors.
            if (mem.U32(other + GL.gentity_t.actor) != 0) continue;
            if (client != 0 && (mem.U32(client + 0xfc) & 0x4000) != 0)
            {
                int vehicleNumber = mem.I16(client + 0x474);
                uint vehicle = mem.U32(T6GameMemory.Ent(vehicleNumber) + GL.gentity_t.vehicle);
                int definitionIndex = mem.I16(vehicle + 0x2cc);
                if (Database.Memory.I32(VehicleDefs.Def(definitionIndex) + 8) == 0) continue;
            }
            if (!DvarBool("perk_dogsAttackGhost") && client != 0 && BG_HasPerk(LoadPlayerState(other), 0x2b)) continue;
            bool seen = mem.I32(info + 8) != 0 && unchecked(level_time - mem.I32(info + 8)) < 10000;
            bool known = mem.I32(info + 0xc) != 0 && unchecked(level_time - mem.I32(info + 0xc)) < 10000;
            uint entity = mem.U32(actor + 4);
            float dx = mem.F32(info + 0x1c) - mem.F32(entity + 0x134);
            float dy = mem.F32(info + 0x20) - mem.F32(entity + 0x138);
            float dz = mem.F32(info + 0x24) - mem.F32(entity + 0x13c);
            //005e23f0 normalizes the full displacement before XY normalization.
            float distance = MathF.Sqrt((dx * dx + dy * dy) + dz * dz);
            float inverse = 1f / (distance > 0f || float.IsNaN(distance) ? distance : 1f);
            dx *= inverse; dy *= inverse;
            bool close = 512f > distance && (preferred || unchecked(level_time - mem.I32(info + 0x10)) < 10000);
            bool eligible = (seen || known || close) && mem.I32(info + 0x14) <= level_time;
            float horizontal = MathF.Sqrt(dx * dx + dy * dy);
            inverse = 1f / (horizontal > 0f || float.IsNaN(horizontal) ? horizontal : 1f);
            dx *= inverse; dy *= inverse;
            int score = 0;
            if (eligible || !preferred) score = Actor_GetEnemyThreat(actor, candidate, distance);
            candidates.Add(new(other, score, distance, dx, dy));
            if (candidates.Count > SentientCount)
                throw Trap(0x005e52f0, "Actor_Threat: sentient candidate iteration exceeds the original lifetime maximum");
            if ((!eligible && preferred) || score == int.MinValue) continue;
            ushort favoriteHandle = mem.U16(actor + 0xa6c);
            uint favorite = favoriteHandle == 0 ? 0 : LevelU32(GL.level_locals_t.sentients) + (uint)(favoriteHandle - 1) * SentientSize;
            if (bestScore >= score && (preferred || !eligible) && favorite != candidate) continue;
            bestScore = favorite == candidate ? int.MaxValue - 1 : score;
            mem.U8(actor + 0xa4c) |= reaction;
            preferred = eligible;
            best = other;
        }
        mem.I32(actor + 0xa50) = preferred ? 1 : 0;
        float scriptThreshold = bestScore * 0.0001428571413271129f;
        if (scriptTarget != 0 && mem.F32(self + 0x48) > scriptThreshold) best = scriptTarget;
        Sentient_SetEnemy(self, best, true, true);
        Actor_UpdateSecondaryTargets(actor, candidates.ToArray());
    }
}
