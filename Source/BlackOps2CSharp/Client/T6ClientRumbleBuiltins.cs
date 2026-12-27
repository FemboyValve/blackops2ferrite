using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

// The client-script rumble builtins over the cgame rumble owner (T6ClientRumble).
internal static class T6ClientRumbleBuiltins
{
    internal static void Register()
    {
        // ===== t6mp 007c40b0 (body 004848f0): CScrCmd_PlayRumbleOnEntity = CScrCmd_PlayRumbleOnEntity_Internal(0x70) =====
        GscNatives.Register(0x007c40b0, (GscBuiltinMethod)((instance, reference) => PlayOnEntity(instance, reference, false, 0x007c40b0)));
        // ===== t6mp 007c40d0 (body 00484910): CScrCmd_PlayRumbleLoopOnEntity = ..._Internal(0x72) =====
        GscNatives.Register(0x007c40d0, (GscBuiltinMethod)((instance, reference) => PlayOnEntity(instance, reference, true, 0x007c40d0)));
        // ===== t6mp 007c40f0 (body 00484930): CScrCmd_StopRumble =====
        // The centity's loop bit (0x1000) is cleared, then CG_StopRumble with the registered name of the index.
        GscNatives.Register(0x007c40f0, (GscBuiltinMethod)((instance, reference) =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007c40f0);
            if (!Entity(instance, world, reference, 0x007c40f0)) return;
            if (!T6ClientEntityQueryBuiltins.LocalClient(instance)) return;
            int index = RumbleParameter(instance, world, out _);
            world.SetRumbleLoopBit(reference.entnum, false);
            world.Rumble.StopRumble(reference.entnum, world.Rumble.ConfigString(index));
        }));
        // ===== t6mp 007c1250 (body 00480c70): CScr_PlayRumbleOnPosition =====
        // (localClientNum, name, position). The name is matched without case over indices 0..0x2f; index 0 and no
        // match are "unknown rumble name". The rumble plays under the script's own spelling.
        GscNatives.Register(0x007c1250, (GscBuiltinFunction)(instance =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007c1250);
            if (!T6ClientEntityQueryBuiltins.LocalClient(instance)) return;
            byte[] name = Text(instance, 1);
            if (FindWithoutCase(world, name) is not > 0)
            {
                GscVm.Scr_ParamError(instance, 0, $"unknown rumble name '{Encoding.Latin1.GetString(name)}'");
                return;
            }
            Span<float> position = stackalloc float[3];
            GscVm.Scr_GetVector(instance, 2, position);
            world.Rumble.PlayRumbleInternal(name, false, T6ClientRumble.SourcePosition, 0, new(position[0], position[1], position[2]));
        }));
        // ===== t6mp 007c1130 (body 00480a50): CScr_PrecacheRumble =====
        // The index of the name among the configstrings the server precached (0..0x2f, without case); none is the error.
        GscNatives.Register(0x007c1130, (GscBuiltinFunction)(instance =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007c1130);
            byte[] name = Text(instance, 0);
            int index = FindWithoutCase(world, name);
            if (index < 0)
            {
                GscVm.Scr_ParamError(instance, 0,
                    $"Rumble {Encoding.Latin1.GetString(name)} needs to be precached in server script, before it's refered to in client script.");
                return;
            }
            GscVm.Scr_AddInt(instance, index);
        }));
    }

    // ===== 00484730: CScrCmd_PlayRumbleOnEntity_Internal =====
    // (localClientNum, name or index). A looping play sets the loop bit (0x1000) on the centity the reference resolves
    // to: cg.predictedPlayerEntity for cg.clientNum, cg_entities[entnum] otherwise.
    static void PlayOnEntity(GscInstance instance, scr_entref_t reference, bool loop, uint address)
    {
        var world = T6ClientEntityQueryBuiltins.World(instance, address);
        if (!Entity(instance, world, reference, address)) return;
        if (!T6ClientEntityQueryBuiltins.LocalClient(instance)) return;
        RumbleParameter(instance, world, out byte[] name);
        if (loop) world.SetRumbleLoopBit(reference.entnum, true);
        world.Rumble.PlayRumbleInternal(name, loop, T6ClientRumble.SourceEntity, reference.entnum, default);
    }

    // The entity prologue: a class number other than 0 is "not an entity".
    static bool Entity(GscInstance instance, T6ClientScriptWorld world, scr_entref_t reference, uint address)
    {
        if (reference.classnum != 0) { GscVm.Scr_Error(instance, "not an entity", false); return false; }
        if (reference.client != 0) throw new GscTrapException(address, "Client rumble method has no local-client owner.");
        return true;
    }

    // Parameter 1 of the entity methods: a string is matched without case over indices 0..0x2f, anything else is read
    // as the index itself (its configstring is the name). Index 0 and no match are "unknown rumble name '%s'" (error
    // index 1). Returns the index; `name` is the script's string, or the configstring of the index.
    static int RumbleParameter(GscInstance instance, T6ClientScriptWorld world, out byte[] name)
    {
        int index;
        if (instance.gScrVmPub.outparamcount < 2)
            GscVm.Scr_Error(instance, "parameter 2 does not exist", false);
        if (GscVm.Scr_GetType(instance, 1) == 2) // VAR_STRING
        {
            name = Text(instance, 1);
            index = FindWithoutCase(world, name);
        }
        else
        {
            index = GscVm.Scr_GetInt(instance, 1);
            // Retail indexes cls.gameState.stringOffsets unchecked.
            if ((uint)index >= T6ClientRumble.MaxInfos)
                throw new GscTrapException(0x00484730, $"rumble index {index} is outside the 48 precached rumble configstrings");
            name = world.Rumble.ConfigString(index);
        }
        if (index <= 0)
            GscVm.Scr_ParamError(instance, 0, $"unknown rumble name '{Encoding.Latin1.GetString(name)}'");
        return index;
    }

    // I_strnicmp over the configstrings 0x3f2 + 0..0x2f; -1 for none.
    static int FindWithoutCase(T6ClientScriptWorld world, byte[] name)
    {
        byte[] wanted = [.. name, 0];
        for (int index = 0; index < T6ClientRumble.MaxInfos; ++index)
            if (GscQShared.I_strnicmp([.. world.Rumble.ConfigString(index), 0], wanted, 0x7fffffff) == 0) return index;
        return -1;
    }

    // Scr_GetConstString's text without its terminator.
    static byte[] Text(GscInstance instance, uint index)
    {
        var text = instance.sl.SL_ConvertToString(GscVm.Scr_GetConstString(instance, index));
        int end = text.IndexOf((byte)0);
        return text[..(end < 0 ? text.Length : end)].ToArray();
    }
}

internal sealed partial class T6ClientScriptWorld
{
    T6ClientRumble? rumble;
    // centity flags378 bit 0x1000: cg_entities[n] by number, and cg.predictedPlayerEntity apart from them.
    readonly HashSet<int> rumbleLoopCentities = [];
    bool rumbleLoopPredicted;

    /// <summary>rumbleGlobArray[0].</summary>
    internal T6ClientRumble Rumble => rumble ??= new(engine, RumbleCentity, rumbleLoopCentities.Contains, name =>
    {
        uint header = game.Database.FindXAssetHeader(XAssetType.RawFile, name);
        if (header == 0) return null;
        var memory = game.Database.Memory;
        return memory.Span(memory.U32(header + L.RawFile.buffer), memory.I32(header + L.RawFile.len)).ToArray();
    }, text => game.clientInst.host?.Com_PrintMessage(0x24, text, 0));

    // cg_entities[n] as the rumble owner reads it.
    T6ClientRumble.Centity RumbleCentity(int number)
    {
        var entity = FindPacketEntity(number);
        if (entity == null) return new(false, 0, 0, default, CentityEverAdmitted(number));
        return new(true, BinaryPrimitives.ReadInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.eType)),
            BinaryPrimitives.ReadUInt32LittleEndian(entity.Image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags)),
            CentPose(number).Origin, true);
    }

    // The entity methods resolve cg.clientNum to cg.predictedPlayerEntity, whose bit RemoveInactiveRumbles never reads
    // (it reads cg_entities[n]).
    internal void SetRumbleLoopBit(int number, bool set)
    {
        if (number == ClientNum) { rumbleLoopPredicted = set; return; }
        if (set) rumbleLoopCentities.Add(number); else rumbleLoopCentities.Remove(number);
    }
    internal bool RumbleLoopBit(int number) => number == ClientNum ? rumbleLoopPredicted : rumbleLoopCentities.Contains(number);

    // ===== CG_RegisterGraphics (004556e0): CG_RegisterRumbles =====
    public void RegisterRumbles() { RequireGameplayPhase(); Rumble.Register(); }
    // ===== CG_DrawActiveFrame (cg_view_mp.cpp 278): CG_UpdateRumble, after CG_AddPacketEntities =====
    public void UpdateRumble() { RequireGameplayPhase(); Rumble.Update(); }
}
