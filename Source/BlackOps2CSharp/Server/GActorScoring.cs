using T6.Content.Loader;
namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Original ZM00611ab0 tail-jumps here; G_InitGame calls it at0063e4e2.
    // Keep the authentic 16 ushort names, 16x16 signed table and count in the
    // game's snapshot-owned address space. Script mutation APIs remain blocked
    // until their original registration and bodies are authenticated.
    const uint ThreatBiasAddress = 0x02e05418;
    bool threatBiasMapped;

    void Sentient_InitThreatBias()
    {
        if (!threatBiasMapped)
        {
            mem.MapGlobal(ThreatBiasAddress, 0x424, "ZM g_threatBias");
            threatBiasMapped = true;
        }
        mem.Clear(ThreatBiasAddress, 0x420);
        mem.I32(ThreatBiasAddress + 0x420) = 1;
    }

    // ZM005dfcd0. Candidate group is the row; the actor's group is the column.
    int Sentient_GetThreatBias(int candidateGroup, int ownGroup)
    {
        if (!threatBiasMapped || mem.I32(ThreatBiasAddress + 0x420) < 1)
            throw Trap(0x005dfcd0, "Threat bias requires G_InitSentients initialization");
        if ((uint)candidateGroup >= 16 || (uint)ownGroup >= 16)
            throw new ArgumentOutOfRangeException("threat bias group");
        return mem.I32(ThreatBiasAddress + 0x20 + (uint)((candidateGroup * 16 + ownGroup) * 4));
    }

    // ZM00657750. The SSE interpolation stores a float before x87 multiply5.
    // The x87 return is deliberately double: the scoring caller stores only
    // its FIRST call to float, then subtracts the second un-stored x87 result.
    static double Sentient_ScarinessCurve(float distance, float nearRange,
        float nearAccuracy, float farRange, float farAccuracy)
    {
        if (nearRange >= distance) return (double)nearAccuracy * 5;
        if (distance >= farRange || nearAccuracy == farAccuracy)
            return (double)farAccuracy * 5;
        float delta = distance - nearRange;
        float span = farRange - nearRange;
        float fraction = delta / span;
        float accuracyDelta = farAccuracy - nearAccuracy;
        float accuracy = fraction * accuracyDelta;
        accuracy += nearAccuracy;
        return (double)accuracy * 5;
    }

    double Sentient_GetScarinessForDistance(float distance) => Sentient_ScarinessCurve(distance,
        DvarFloat("ai_playerNearRange"), DvarFloat("ai_playerNearAccuracy"),
        DvarFloat("ai_playerFarRange"), DvarFloat("ai_playerFarAccuracy"));

    // Threat and active construction share the original nearest-node owner.
    uint Sentient_ThreatNearestNode(uint sentient) => Sentient_NearestNode(sentient);

    void Actor_ValidateThreatNode(uint node)
    {
        if (node < PathNodes || (node - PathNodes) % (uint)L.pathnode_t.Size != 0 ||
            (node - PathNodes) / (uint)L.pathnode_t.Size >= PathNodesInUse)
            throw Trap(0x00507030, "Threat node must belong to the actual map path-node array");
    }

    bool Actor_ThreatNodesVisible(uint first, uint second)
    {
        Actor_ValidateThreatNode(first); Actor_ValidateThreatNode(second);
        return BotNodesVisible(first, second); // same original triangular authored cache507030
    }

    // ZM0090bc80. No zero-timestamp guard in the remembered noncurrent arm.
    bool Actor_ThreatAware(uint actor, uint enemy, bool currentEnemy)
    {
        uint info = Actor_SentientInfo(actor, enemy);
        if (!currentEnemy) return unchecked(level_time - mem.I32(info + 0x10)) < 10000;
        uint entity = mem.U32(enemy);
        float x = mem.F32(entity + GE.r_currentOrigin) - mem.F32(info + 0x1c);
        float y = mem.F32(entity + GE.r_currentOrigin + 4) - mem.F32(info + 0x20);
        float z = mem.F32(entity + GE.r_currentOrigin + 8) - mem.F32(info + 0x24);
        float squared = (y * y + x * x) + z * z;
        if (!(4096f > squared)) return false;
        uint own = mem.U32(actor + 8), ownNode = mem.U32(own + 0x64);
        if (ownNode == 0) ownNode = Sentient_ThreatNearestNode(own);
        uint enemyNode = Sentient_ThreatNearestNode(enemy);
        return ownNode != 0 && enemyNode != 0 && Actor_ThreatNodesVisible(ownNode, enemyNode);
    }

    // Exact ZM005f9be0, including unordered vertical admission but unordered
    // horizontal rejection. Coordinates live in separate game/zone owners.
    bool Actor_ThreatNearNode(uint entity, uint node)
    {
        Actor_ValidateThreatNode(node);
        var zone = Database.Memory;
        float z = mem.F32(entity + GE.r_currentOrigin + 8) - zone.F32(node + 0x20);
        if (z * z > 6400f) return false;
        float x = zone.F32(node + 0x18) - mem.F32(entity + GE.r_currentOrigin);
        float y = zone.F32(node + 0x1c) - mem.F32(entity + GE.r_currentOrigin + 4);
        return 1406.25f >= y * y + x * x;
    }

    // Full ZM00552fe0 safe-from owner. NONVISIBLE nodes return true;
    // visible nodes additionally require the cover-node facing test.
    bool Actor_ThreatNodeSafeFrom(uint ownNode, uint enemyNode)
    {
        if (!Actor_ThreatNodesVisible(ownNode, enemyNode)) return true;
        var zone = Database.Memory;
        if (((1u << (zone.I32(ownNode) & 31)) & 0x801fc) == 0) return false;
        float x = zone.F32(enemyNode + 0x18) - zone.F32(ownNode + 0x18);
        float y = zone.F32(enemyNode + 0x1c) - zone.F32(ownNode + 0x1c);
        float length = MathF.Sqrt(y * y + x * x);
        float divisor = -length < 0f || float.IsNaN(length) ? length : 1f;
        float inverse = 1f / divisor;
        float nx = x * inverse, ny = y * inverse;
        float dot = zone.F32(ownNode + 0x2c) * ny + zone.F32(ownNode + 0x28) * nx;
        return dot > 0.5f;
    }

    int Actor_ThreatFromCover(uint actor, uint enemy, float distance)
    {
        if (!(2500f > distance)) return 0;
        uint own = mem.U32(actor + 8), entity = mem.U32(actor + 4);
        uint node = mem.U32(own + 0x64);
        if (node == 0 || !Actor_ThreatNearNode(entity, node)) node = Sentient_ThreatNearestNode(own);
        if (node == 0 || !Actor_ThreatNearNode(entity, node)) return 0;
        uint enemyNode = Sentient_ThreatNearestNode(enemy);
        return enemyNode != 0 && !Actor_ThreatNodeSafeFrom(node, enemyNode) ? 1000 : 0;
    }

    int Actor_ThreatFromAttackDirection(uint actor, uint enemy)
    {
        if (mem.U8(actor + 0x9c4) == 0 || mem.U8(actor + 0x520) > 1) return 0;
        uint otherActor = mem.U32(mem.U32(enemy) + GL.gentity_t.actor);
        if (otherActor == 0 || mem.I32(otherActor + 0xbf4) != 0) return -3000;
        int top = mem.I32(otherActor + 0x40);
        if ((uint)top >= 6) throw Trap(0x006738e0, "Threat target actor has an invalid state stack level");
        int state = mem.I32(otherActor + 0x10 + (uint)(top * 4));
        if (state == 7 || state == 6) return -3000;
        if (!(mem.F32(otherActor + 0xc04) > 0.25f)) return 0;
        uint node = mem.U32(enemy + 0x64);
        if (node != 0 && Actor_AtClaimNode(otherActor))
        {
            uint entity = mem.U32(actor + 4);
            float x = mem.F32(entity + GE.r_currentOrigin) - Database.Memory.F32(node + 0x18);
            float y = mem.F32(entity + GE.r_currentOrigin + 4) - Database.Memory.F32(node + 0x1c);
            float facing = Database.Memory.F32(node + 0x2c) * y + Database.Memory.F32(node + 0x28) * x;
            if (0f > facing) return 0;
        }
        return mem.U8(otherActor + 0x520) > 1 ? 0 : -3000;
    }

    static int Actor_ThreatTruncate(float value) => float.IsNaN(value) ||
        value >= 2147483648f || value < -2147483648f ? int.MinValue : (int)value;

    static int Actor_ThreatDistanceScore(float distance)
    {
        // COMISS/JB admits unordered input to the near arm. FISTP uses
        // round-to-nearest-even in the explicitly authenticated oracle domain.
        if (distance >= 2500f) return 0;
        float delta = 2500f - distance;
        float score = 0.0007999999797903001f * delta;
        score *= delta;
        double rounded = Math.Round((double)score + 9.313225746154785e-10, MidpointRounding.ToEven);
        return double.IsNaN(rounded) || rounded > int.MaxValue || rounded < int.MinValue
            ? int.MinValue : (int)rounded;
    }

    // Entire0090bee0 scoring composition. Unknown navigation producers reject
    // at their actual consumption point. This owner publishes no guessed target
    // and does not bypass the incomplete whole Threat/Think/spawn gates.
    int Actor_GetEnemyThreat(uint actor, uint enemy, float distance)
    {
        uint info = Actor_SentientInfo(actor, enemy), own = mem.U32(actor + 8);
        if (mem.I32(actor + 0xa54) != 0 && (mem.I32(info + 0xc) == 0 ||
            unchecked(level_time - mem.I32(info + 0xc)) >= mem.I32(actor + 0xa58))) return int.MinValue;
        int bias = Sentient_GetThreatBias(mem.I32(enemy + 0x10), mem.I32(own + 0x10));
        if (bias == int.MinValue) return int.MinValue;
        uint entity = mem.U32(enemy), targetEntity = Actor_GetTargetEntity(actor);
        bool current = targetEntity != 0 && mem.U32(targetEntity + GL.gentity_t.sentient) == enemy;
        bool seen = mem.U8(info) != 0;
        bool aware = seen || Actor_ThreatAware(actor, enemy, current);
        bool lowHealth = (double)mem.I32(entity + GE.maxHealth) * 0.8 > mem.I32(entity + GE.health);
        bool client = mem.U32(entity + GE.client) != 0;
        bool remembered = !aware && current && unchecked(level_time - mem.I32(info + 0x10)) < 10000;
        float delta = 0f;
        if (aware || remembered)
        {
            float first = (float)Sentient_GetScarinessForDistance(distance);
            delta = (float)((double)first - Sentient_GetScarinessForDistance(distance));
        }
        int scariness = Math.Clamp(Actor_ThreatTruncate(delta * -100f), -500, 1000);
        int score = unchecked(mem.I32(enemy + 0xc) + bias + (seen ? 1000 : aware ? 500 : remembered ? 250 : 0));
        score = unchecked(score + scariness + Actor_ThreatFromCover(actor, enemy, distance));
        score = unchecked(score + Actor_ThreatFromAttackerCount(actor, enemy, current) + Actor_ThreatDistanceScore(distance));
        if (current) score = unchecked(score + (aware ? (client && lowHealth ? 1000 : 500) : remembered ? 200 : 250));
        if (distance > 256f) score = unchecked(score + Actor_ThreatFromAttackDirection(actor, enemy));
        uint targetGameObject = mem.U32(entity + GL.gentity_t.actor);
        if (targetGameObject != 0 && mem.I32(targetGameObject + 0xb08) != 0) score = unchecked(score + 200);
        return score;
    }
}
