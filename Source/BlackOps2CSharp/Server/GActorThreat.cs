namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Complete arithmetic/handle/species policy from ZM0090bd60. Counts are
    // signed wrapping native integers, including negative and overflow inputs.
    static int Actor_AttackerCountPenalty(int attackers, bool currentEnemy)
    {
        int count = currentEnemy ? unchecked(attackers - 1) : attackers;
        int score = unchecked(count * -150);
        return score < -1000 ? -1000 : score;
    }

    int Actor_ThreatFromAttackerCount(uint actor, uint enemy, bool currentEnemy)
    {
        int count = mem.I32(enemy + 0x30);
        if (currentEnemy) count = unchecked(count - 1);
        int score = Actor_AttackerCountPenalty(mem.I32(enemy + 0x30), currentEnemy);
        ushort synced = mem.U16(enemy + 0x38);
        if (synced != 0 && T6GameMemory.Ent(synced - 1) != mem.U32(actor + 4))
            score = unchecked(score - 10000);
        int species = mem.I32(actor + 0xc);
        if ((species == 0 || species == 3) && !currentEnemy && count >= DvarInt("ai_maxAttackerCount"))
            score = unchecked(score - 10000);
        return score;
    }

    // Complete ZM0090c240. COMISS/JBE includes unordered comparisons; the
    // first threshold equality is admitted, distance ratio equalities excluded.
    static bool Actor_SecondaryTargetsSimilar(float x0, float y0, float x1, float y1,
        float distance0, float distance1)
    {
        float dot = y0 * y1 + x0 * x1;
        if (0.866f > dot) return false;
        float ratio = distance0 / distance1;
        return ratio > 0.7f && 1.4285714626312256f > ratio;
    }

    // Complete ZM0090c2a0. Strict greater preserves the first maximum and
    // ignores unordered products; empty input returns index zero as native does.
    int Actor_ClosestSecondaryDirection(uint actor, float x, float y)
    {
        float best = -1f;
        int selected = 0, count = mem.I32(actor + 0xa80);
        for (int i = 0; i < count; ++i)
        {
            uint record = actor + 0xa84 + (uint)(20 * i);
            float dx = mem.F32(record + 4) * x, dy = mem.F32(record + 8) * y;
            float dot = i < (count / 4) * 4 ? dx + dy : dy + dx;
            if (dot > best) { best = dot; selected = i; }
        }
        return selected;
    }

    // Complete ZM0069acd0: all secondary directions must face the selected
    // enemy hemisphere. Empty/no-enemy and perpendicular/unordered cases pass.
    bool Actor_AllSecondaryTargetsForward(uint actor)
    {
        uint enemy = Actor_GetTargetEntity(actor);
        if (enemy == 0) return true;
        uint entity = mem.U32(actor + 4);
        float x = mem.F32(enemy + 0x134) - mem.F32(entity + 0x134);
        float y = mem.F32(enemy + 0x138) - mem.F32(entity + 0x138);
        float length = MathF.Sqrt(x * x + y * y);
        float reciprocal = 1f / (length > 0f || float.IsNaN(length) ? length : 1f);
        x *= reciprocal; y *= reciprocal;
        for (int i = 0; i < mem.I32(actor + 0xa80); ++i)
        {
            uint record = actor + 0xa84 + (uint)(20 * i);
            float dot = mem.F32(record + 8) * y + mem.F32(record + 4) * x;
            if (0f > dot) return false;
        }
        return true;
    }

    // Complete ZM0090c200. Uses the actual registered entity handle owner,
    // original float copies and current sentient-info nearest-node provenance.
    void Actor_WriteSecondaryTarget(uint actor, uint record, uint entity,
        float distance, float x, float y)
    {
        EntHandle_SetEnt(record, entity);
        mem.F32(record + 0xc) = distance;
        mem.F32(record + 4) = x;
        mem.F32(record + 8) = y;
        uint sentient = mem.U32(entity + GL.gentity_t.sentient);
        mem.U32(record + 0x10) = sentient == 0 ? 0 : mem.U32(Actor_SentientInfo(actor, sentient) + 0x28);
    }
}
