using System.Buffers.Binary;
using System.Text;
using T6.Content.Gsc;

namespace T6.Game;

internal static class T6ClientDObjBuiltins
{
    internal static void Register()
    {
        GscNatives.Register(0x005f8e00, (GscBuiltinMethod)((instance, reference) => Visibility(instance, reference, true)));
        GscNatives.Register(0x00553f60, (GscBuiltinMethod)((instance, reference) => Visibility(instance, reference, false)));
        GscNatives.Register(0x004fca50, (GscBuiltinMethod)((instance, reference) => Tag(instance, reference, false)));
        GscNatives.Register(0x007ce950, (GscBuiltinMethod)((instance, reference) => Tag(instance, reference, true)));
        GscNatives.Register(0x0043add0, (GscBuiltinMethod)HasDObj);
    }

    // ===== t6mp 0043add0 (body 00488090): CScr_HasDObj =====
    // CScr_GetLocalClientNum (004750e0) reads parameter 0, then the answer is whether
    // clientObjMap[localClient * 0x701 + entnum] holds a DObj. The class number of the reference is never read.
    static void HasDObj(GscInstance instance, scr_entref_t reference)
    {
        var world = World(instance, 0x0043add0);
        int localClient = GscVm.Scr_GetInt(instance, 0);
        if (localClient != 0)
        {
            GscVm.Scr_Error(instance, $"Trying to get a local client index for a client '{localClient}' that is not a local client.", false);
            return;
        }
        GscVm.Scr_AddInt(instance, world.HasClientDObj(reference.entnum) ? 1 : 0);
    }

    static void Visibility(GscInstance instance, scr_entref_t reference, bool hide)
    {
        var world = World(instance, hide ? 0x005f8e00u : 0x00553f60u);
        if (reference.client != 0) throw new GscTrapException(0x005f8e00, "Client visibility has no local-client owner.");
        // Retail does not validate classnum here. Both methods address packet
        // cg_entities, even for the local player, rather than predicted state.
        var entity = world.RequireEntity(reference.entnum);
        SetHidden(entity.Image, hide);
        entity.Touch();
    }

    internal static void SetHidden(Span<byte> image, bool hidden)
    {
        Span<byte> flags = image[(GL.entityState_s.lerp + GL.LerpEntityState.eFlags)..];
        uint value = BinaryPrimitives.ReadUInt32LittleEndian(flags);
        BinaryPrimitives.WriteUInt32LittleEndian(flags, hidden ? value | 0x20u : value & ~0x20u);
    }

    internal static bool Hidden(ReadOnlySpan<byte> image) =>
        (BinaryPrimitives.ReadUInt32LittleEndian(image[(GL.entityState_s.lerp + GL.LerpEntityState.eFlags)..]) & 0x20) != 0;

    static void Tag(GscInstance instance, scr_entref_t reference, bool angles)
    {
        var world = World(instance, angles ? 0x007ce950u : 0x004fca50u);
        if (reference.classnum != 0) { GscVm.Scr_Error(instance, "not an entity", false); return; }
        if (reference.client != 0) throw new GscTrapException(0x006357a0, "Client tag query has no local-client owner.");
        bool predicted = reference.entnum == world.ClientNum;
        int generation = predicted ? 0 : world.RequireEntity(reference.entnum).Generation;
        uint name = GscVm.Scr_GetConstLowercaseString(instance, 0);
        string tag = Encoding.Latin1.GetString(instance.sl.SL_ConvertToString(name));
        if (!world.DObjs.TryTag(new(reference.entnum, generation, predicted, tag, world.ClientTime), out var pose)) return;
        var value = angles ? T6ClientDObjDispatch.Angles(pose) : pose.Origin;
        GscVm.Scr_AddVector(instance, new float[] { value.X, value.Y, value.Z });
    }

    static T6ClientScriptWorld World(GscInstance instance, uint address)
    {
        var world = (instance.host as T6ClientScriptHost)?.Runtime.World as T6ClientScriptWorld ??
            throw new GscTrapException(address, "Client DObj method has no admitted cgame owner.");
        world.RequireGameplayPhase();
        return world;
    }
}
