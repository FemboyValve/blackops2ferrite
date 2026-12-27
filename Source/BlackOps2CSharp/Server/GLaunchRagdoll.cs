using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Fixture boundary for the independent entity allocator/linker only.
    internal Func<float[], int, uint>? LaunchRagdollEventTestBoundary;

    // Actual paired client 00473bb0. This is a replicated impulse event, not a
    // server trajectory update. The client owns the skeletal ragdoll and impulse.
    void GScr_LaunchRagdoll(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        byte type = mem.U8(ent + GE.s_pos);
        if (type is < 12 or > 14) return;
        Span<float> force = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, force);
        uint temp = LaunchRagdollEventTestBoundary is { } fixture
            ? fixture(force.ToArray(), 0x5c) : G_TempEntity(force, 0x5c);
        mem.U16(temp + 0xde) = mem.U16(ent);
        // The source allocates first. A bad second parameter raises after the
        // event and target write; moving validation earlier changes semantics.
        int location = 0;
        if (GscVm.Scr_GetNumParam(inst) > 1)
        {
            ushort name = (ushort)GscVm.Scr_GetConstLowercaseString(inst, 1);
            for (int i = 0; i < HitLocCount; ++i)
                if (hitLocConstNames_[i] == name) { location = i; break; }
        }
        mem.I32(temp + 0xd4) = location;
    }
}
