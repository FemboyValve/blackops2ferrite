using System.Buffers.Binary;
using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

// CScr_GetFakeEntity005e78b0 owns a separate768-slot cgame range, not
// server entity allocation. The script-visible handle is relative to1024.
internal sealed class T6ClientFakeEntities
{
    internal const int Capacity = 768, FirstEntity = 1024;
    // The write count the received cgame model pass compares (T6ClientScriptWorld.CGameModelValidity.cs): the entities
    // announce their own writes through it, and a slot taken or freed bumps it.
    readonly T6ClientScriptWorld.CGameEntityRevision revision;

    internal T6ClientFakeEntities() : this(new()) { }
    internal T6ClientFakeEntities(T6ClientScriptWorld.CGameEntityRevision revision) => this.revision = revision;

    readonly uint[] inUse = new uint[Capacity / 32];
    readonly T6ClientScriptWorld.Entity?[] entities = new T6ClientScriptWorld.Entity?[Capacity];
    readonly int[] generations = new int[Capacity];
    internal int Count { get; private set; }

    internal int Allocate()
    {
        for (int slot = 0; slot < Capacity; ++slot)
        {
            uint mask = 0x80000000u >> (slot & 31);
            if ((inUse[slot >> 5] & mask) != 0) continue;
            byte[] image = new byte[GL.entityState_s.Size];
            BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(GL.entityState_s.number), FirstEntity + slot);
            entities[slot] = new(image, generations[slot], revision);
            inUse[slot >> 5] |= mask;
            ++Count;
            revision.Bump();
            return slot;
        }
        return -1;
    }

    // The first in-use slot at or above `from` (-1 when there is none), read live from the in-use bit array: the ascending
    // walk of cg_fakeEntitiesInuseBitArray that CG_AddPacketEntities, CG_TransitionSnapshot and CG_ShutdownFakeEntities make.
    // A slot a callback frees ahead of the cursor is skipped and one it takes ahead of it is visited, exactly as the
    // per-slot test of the whole range would, without testing the empty ones.
    internal int NextInUse(int from)
    {
        if (from < 0) from = 0;
        if (from >= Capacity) return -1;
        int word = from >> 5;
        uint bits = inUse[word] & (0xFFFFFFFFu >> (from & 31));
        while (true)
        {
            if (bits != 0) return (word << 5) + System.Numerics.BitOperations.LeadingZeroCount(bits);
            if (++word >= inUse.Length) return -1;
            bits = inUse[word];
        }
    }

    internal T6ClientScriptWorld.Entity? FindEntity(int number)
    {
        int slot = number - FirstEntity;
        return (uint)slot < Capacity ? entities[slot] : null;
    }

    internal bool SetOrigin(int slot, Vector3 origin)
    {
        if ((uint)slot >= Capacity || entities[slot] is not { } entity) return false;
        // Retail changes pose.origin only, not trajectory trBase.
        entity.Origin = origin;
        return true;
    }

    internal void Delete(int slot)
    {
        if ((uint)slot >= Capacity) throw new ArgumentOutOfRangeException(nameof(slot));
        if (entities[slot] == null) return;
        entities[slot] = null;
        inUse[slot >> 5] &= ~(0x80000000u >> (slot & 31));
        generations[slot] = unchecked(generations[slot] + 1);
        --Count;
        revision.Bump();
    }

    internal void Clear()
    {
        for (int slot = 0; slot < Capacity; ++slot) Delete(slot);
    }
}

internal static class T6ClientFakeEntityBuiltins
{
    internal static void Register()
    {
        GscNatives.Register(0x007ca030, (GscBuiltinFunction)(instance =>
        {
            var pool = Owner(instance, 0x007ca030);
            if (!LocalClient(instance)) return;
            GscVm.Scr_AddInt(instance, pool.Allocate());
        }));
        GscNatives.Register(0x007ca080, (GscBuiltinFunction)(instance =>
        {
            var pool = Owner(instance, 0x007ca080);
            if (!LocalClient(instance)) return;
            int slot = GscVm.Scr_GetInt(instance, 1);
            float[] origin = new float[3];
            GscVm.Scr_GetVector(instance, 2, origin);
            if (!pool.SetOrigin(slot, new(origin[0], origin[1], origin[2])))
                GscVm.Scr_ParamError(instance, 1, "Fake ent is not in use!");
        }));
        GscNatives.Register(0x007bd130, (GscBuiltinFunction)(instance =>
        {
            var pool = Owner(instance, 0x007bd130);
            if (!LocalClient(instance)) return;
            int slot = GscVm.Scr_GetInt(instance, 1);
            if ((uint)slot >= T6ClientFakeEntities.Capacity)
            {
                GscVm.Scr_ParamError(instance, 1, "Fake ent is not in use!");
                return;
            }
            // CG_Free (004a0030): the script half and the slot.
            if ((instance.host as T6ClientScriptHost)?.Runtime.World is T6ClientScriptWorld world)
                world.FreeClientEntity(slot + T6ClientFakeEntities.FirstEntity);
            else pool.Delete(slot);
        }));
    }

    static T6ClientFakeEntities Owner(GscInstance instance, uint address)
    {
        var runtime = (instance.host as T6ClientScriptHost)?.Runtime ??
            throw new GscTrapException(address, "fake entity builtin has no cgame owner");
        runtime.World.RequireGameplayPhase();
        return runtime.World.FakeEntities;
    }

    static bool LocalClient(GscInstance instance)
    {
        int localClient = GscVm.Scr_GetInt(instance, 0);
        if (localClient == 0) return true;
        GscVm.Scr_Error(instance,
            $"Trying to get a local client index for a client '{localClient}' that is not a local client.", false);
        return false;
    }
}
