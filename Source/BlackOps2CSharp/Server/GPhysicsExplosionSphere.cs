using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    internal Func<float[], int, uint>? PhysicsExplosionEventTestBoundary;

    // Paired client 008514b0 / recovered server 005ded20. The server emits
    // EV_PHYS_EXPLOSION_SPHERE; client physics owns the resulting forces.
    void Scr_PhysicsExplosionSphere()
    {
        Span<float> origin = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, origin);
        uint ent = PhysicsExplosionEventTestBoundary is { } fixture
            ? fixture(origin.ToArray(), 0x58) : G_TempEntity(origin, 0x58);
        mem.U32(ent + 0xd4) = unchecked((ushort)GscVm.Scr_GetInt(inst, 1));
        float radius = (float)GscVm.Scr_GetFloat(inst, 2);
        mem.F32(ent + 0x54) = radius;
        mem.U32(ent + 0x5c) = 0;
        mem.U32(ent + 0x64) = 0;
        if (radius < 0) GscVm.Scr_ParamError(inst, 2, "Radius is negative");
        if (radius > (float)mem.U32(ent + 0xd4))
            GscVm.Scr_Error(inst, "Inner radius is outside the outer radius", false);
        mem.F32(ent + 0x58) = (float)GscVm.Scr_GetFloat(inst, 3);
        if (GscVm.Scr_GetNumParam(inst) > 4)
            mem.F32(ent + 0x64) = (float)GscVm.Scr_GetFloat(inst, 4);
        // This repeated parameter index is present in both original images.
        if (GscVm.Scr_GetNumParam(inst) > 5)
            mem.F32(ent + 0x5c) = (float)GscVm.Scr_GetFloat(inst, 4);
    }
}
