using System.Numerics;
using T6.Content.Loader;
namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Original ZM005f87d0. The optional query boundary is used only by isolated
    // original-CPU owner fixtures; gameplay always uses the actual map search.
    delegate uint SentientNearestQuery(float[] origin, PathSortEntry[] candidates,
        float radius, out int count, int ignoreEntity, float hullRadius, float hullHeight, uint flags);

    uint Sentient_NearestNode(uint sentient, SentientNearestQuery? query = null)
    {
        uint entity = mem.U32(sentient);
        if (mem.U8(sentient + 0x70) != 0)
        {
            if (mem.U32(entity + GE.client) != 0)
            {
                float x = mem.F32(sentient + 0x74) - mem.F32(entity + GE.r_currentOrigin);
                float y = mem.F32(sentient + 0x78) - mem.F32(entity + GE.r_currentOrigin + 4);
                float z = mem.F32(sentient + 0x7c) - mem.F32(entity + GE.r_currentOrigin + 8);
                float squared = (y * y + x * x) + z * z;
                if (squared > 10000f)
                {
                    mem.U8(sentient + 0x70) = 0;
                    mem.U32(sentient + 0x6c) = 0;
                }
            }
            if (mem.U8(sentient + 0x70) != 0) return mem.U32(sentient + 0x6c);
        }
        uint actor = mem.U32(entity + GL.gentity_t.actor);
        float hullRadius = 0, hullHeight = 0;
        uint flags = 0;
        if (actor != 0 && mem.F32(actor + 0x1be8) > 15f)
        {
            hullRadius = mem.F32(actor + 0x1be8);
            hullHeight = mem.F32(actor + 0x1bf0);
            flags = 0x100000;
        }
        int ignoreEntity = 0x3ff;
        if (DvarBool("zombie_double_wide_checks")) ignoreEntity = mem.I32(entity + GE.s_number);
        else { hullRadius = hullHeight = 0; flags = 0; }
        float[] origin = ReadVec(entity + GE.r_currentOrigin);
        var candidates = new PathSortEntry[64];
        query ??= Sentient_QueryNearestNode;
        uint node = query(origin, candidates, 192f, out int count, ignoreEntity, hullRadius, hullHeight, flags);
        if (node == 0 && count == 0 && mem.U32(entity + GE.client) != 0)
            node = query(origin, candidates, 512f, out count, 0x3ff, 0, 0, 0);
        if (node == 0 && count == 0 && EngineNavigation is { IsAvailable: true } engineNav &&
            engineNav.TryProjectToSurface(new Vector3(origin[0], origin[1], origin[2]), out Vector3 snapped))
        {
            float[] snappedOrigin = [snapped.X, snapped.Y, snapped.Z];
            node = query(snappedOrigin, candidates, 192f, out count, ignoreEntity, hullRadius, hullHeight, flags);
            if (node == 0 && count == 0 && mem.U32(entity + GE.client) != 0)
                node = query(snappedOrigin, candidates, 512f, out count, 0x3ff, 0, 0, 0);
        }
        if (node != 0)
        {
            mem.U32(sentient + 0x6c) = node;
            mem.U8(sentient + 0x71) = 0;
        }
        else
        {
            if (count != 0)
            {
                node = candidates[0].Node;
                float best = Sentient_NodeDistanceSquared(node, origin);
                for (int i = 1; i < count; ++i)
                {
                    uint candidate = candidates[i].Node;
                    float distance = Sentient_NodeDistanceSquared(candidate, origin);
                    if (best > distance) { node = candidate; best = distance; }
                }
                mem.U32(sentient + 0x6c) = node;
            }
            // A failed empty query preserves the preexisting node; only the
            // displaced-player invalidation above clears it in the original.
            mem.U8(sentient + 0x71) = 1;
        }
        mem.U8(sentient + 0x70) = 1;
        WriteVec(sentient + 0x74, origin);
        return mem.U32(sentient + 0x6c);
    }

    float Sentient_NodeDistanceSquared(uint node, float[] origin)
    {
        var m = Database.Memory;
        float x = m.F32(node + (uint)L.pathnode_constant_t.vOrigin) - origin[0];
        float y = m.F32(node + (uint)L.pathnode_constant_t.vOrigin + 4) - origin[1];
        float z = m.F32(node + (uint)L.pathnode_constant_t.vOrigin + 8) - origin[2];
        return (y * y + x * x) + z * z;
    }

    uint Sentient_QueryNearestNode(float[] origin, PathSortEntry[] candidates,
        float radius, out int count, int ignoreEntity, float hullRadius, float hullHeight, uint flags) =>
        Path_NearestNodeNotCrossPlanes(origin, candidates, 0xfffffffe, radius,
            null, out count, 64, true, ignoreEntity, hullRadius, hullHeight, flags);

    // ZM00688a00: unconditional keep or a claimed node inside the code goal.
    // Invalid conditional retention clears the actual flag before returning.
    bool Actor_KeepClaimedNode(uint actor)
    {
        if (mem.U8(actor + 0x341) != 0) return true;
        if (mem.U8(actor + 0x342) == 0) return false;
        uint node = mem.U32(mem.U32(actor + 8) + 0x64);
        if (node != 0)
        {
            var zone = Database.Memory;
            float z = zone.F32(node + 0x20) - mem.F32(actor + 0xb3c);
            float height = mem.F32(actor + 0xb50);
            if (!(z * z > height * height))
            {
                float x = mem.F32(actor + 0xb34) - zone.F32(node + 0x18);
                float y = mem.F32(actor + 0xb38) - zone.F32(node + 0x1c);
                float radius = mem.F32(actor + 0xb4c);
                if (!((y * y + x * x) > radius * radius))
                {
                    uint volume = mem.U32(actor + 0xb58);
                    if (volume == 0) return true;
                    float[] origin = [zone.F32(node + 0x18), zone.F32(node + 0x1c), zone.F32(node + 0x20)];
                    if (SV_EntityContact(origin, origin, volume)) return true;
                }
            }
        }
        mem.U8(actor + 0x342) = 0;
        return false;
    }

    // ZM00423780. Vertical COMISS/JA admits unordered; horizontal COMISS/JAE
    // rejects it. KeepClaimedNode runs first, including its flag mutation.
    bool Actor_AtClaimNode(uint actor)
    {
        if (Actor_KeepClaimedNode(actor)) return true;
        uint entity = mem.U32(actor + 4), node = mem.U32(mem.U32(actor + 8) + 0x64);
        float z = mem.F32(entity + GE.r_currentOrigin + 8) - Database.Memory.F32(node + 0x20);
        if (z * z > 6400f) return false;
        float x = mem.F32(actor + 0x998) - mem.F32(entity + GE.r_currentOrigin);
        float y = mem.F32(actor + 0x99c) - mem.F32(entity + GE.r_currentOrigin + 4);
        return 225f >= y * y + x * x;
    }
}
