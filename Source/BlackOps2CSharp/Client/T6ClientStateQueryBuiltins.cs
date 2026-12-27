using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// Client script queries of the predicted player state, the client fields and the gametype settings.
internal static class T6ClientStateQueryBuiltins
{
    internal static void Register()
    {
        // ===== t6mp 007bfcb0 (body 0047cb80): CScr_GetLocalClientPos =====
        GscNatives.Register(0x007bfcb0, (GscBuiltinFunction)(instance =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007bfcb0);
            if (!T6ClientEntityQueryBuiltins.LocalClient(instance)) return;
            AddVector(instance, Vector(world.PredictedPlayerState, GL.playerState_s.origin));
        }));
        // ===== t6mp 007c0430 (body 0047d430): CScr_GetLocalClientAngles =====
        GscNatives.Register(0x007c0430, (GscBuiltinFunction)(instance =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007c0430);
            if (!T6ClientEntityQueryBuiltins.LocalClient(instance)) return;
            AddVector(instance, Vector(world.PredictedPlayerState, GL.playerState_s.viewangles));
        }));
        // ===== t6mp 007c0360 (body 0047d3b0): CScr_GetLocalClientEyePos =====
        // The predicted origin raised by viewHeightCurrent, then AddLeanToPosition(viewangles yaw, leanf).
        GscNatives.Register(0x007c0360, (GscBuiltinFunction)(instance =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007c0360);
            if (!T6ClientEntityQueryBuiltins.LocalClient(instance)) return;
            byte[] ps = world.PredictedPlayerState;
            Vector3 eye = Vector(ps, GL.playerState_s.origin);
            eye.Z = BitConverter.ToSingle(ps, GL.playerState_s.viewHeightCurrent) + eye.Z;
            T6Angles.AddLeanToPosition(ref eye, BitConverter.ToSingle(ps, GL.playerState_s.viewangles + 4),
                BitConverter.ToSingle(ps, GL.playerState_s.leanf));
            AddVector(instance, eye);
        }));
        // ===== t6mp 007c0f10 (body 0047f430): CScr_IsInVehicle =====
        // (localClientNum, entity): the predicted viewlocked_entNum is the entity's number; never in a demo free camera.
        GscNatives.Register(0x007c0f10, (GscBuiltinFunction)(instance =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007c0f10);
            if (!T6ClientEntityQueryBuiltins.LocalClient(instance)) return;
            var reference = GscVm.Scr_GetEntityRef(instance, 1);
            if (world.DemoPlaying) throw new GscTrapException(0x007c0f10, "isinvehicle during demo playback needs the demo camera mode owner");
            int locked = BinaryPrimitives.ReadInt16LittleEndian(world.PredictedPlayerState.AsSpan(GL.playerState_s.viewlocked_entNum));
            GscVm.Scr_AddInt(instance, locked == reference.entnum ? 1 : 0);
        }));
        // ===== t6mp 0044aa90 (body 0047d6f0): CScr_IsAlive(entity) =====
        // A non-entity reference is the parameter error "IsAlive param isn't an entity.". An entity whose nextState.eType is
        // not 0x10 / 1 / 0xe / 0xc / 0xd / 0xf is the error "IsAlive called on the wrong kind of entity" (when that error
        // returns, the entity answers 0). Otherwise 1 unless nextState.lerp.eFlags has 0x40000 (dead).
        GscNatives.Register(0x0044aa90, (GscBuiltinFunction)(instance =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x0044aa90);
            var reference = GscVm.Scr_GetEntityRef(instance, 0);
            if (reference.classnum != 0)
            {
                GscVm.Scr_ParamError(instance, 0, "IsAlive param isn't an entity.");
                return;
            }
            if (T6ClientEntityQueryBuiltins.Centity(instance, world, reference, 0x0044aa90) is not { } image) return;
            int type = BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.eType));
            bool living = type is 0x10 or 1 or 0xe or 0xc or 0xd or 0xf;
            if (!living) GscVm.Scr_Error(instance, "IsAlive called on the wrong kind of entity", false);
            uint eFlags = BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags));
            GscVm.Scr_AddInt(instance, living && (eFlags & 0x40000) == 0 ? 1 : 0);
        }));
        // ===== t6mp 007cdf30 (body 00491580): CScr_CodeGetClientField =====
        // (entity, name): CScr_GetFieldSetForEntityType (00491470) picks the set of the entity type and reads the
        // field out of nextState.lerp. An entity type without a set prints and is "Unknown client field set.".
        GscNatives.Register(0x007cdf30, (GscBuiltinFunction)(instance =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007cdf30);
            var reference = GscVm.Scr_GetEntityRef(instance, 0);
            if (T6ClientEntityQueryBuiltins.Centity(instance, world, reference, 0x007cdf30) is not { } image) return;
            int type = BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.eType));
            int set = type switch
            {
                1 => ClientFieldSet.AllPlayersClient, 4 => ClientFieldSet.Missile, 6 => ClientFieldSet.ScriptMover,
                0xb => ClientFieldSet.Turret, 0xc => ClientFieldSet.Helicopter, 0xd => ClientFieldSet.Plane,
                0xe => ClientFieldSet.Vehicle, 0x10 or 0x12 => ClientFieldSet.Actor, 0x14 => ClientFieldSet.ZBarrier, _ => -1
            };
            if (set == -1)
            {
                instance.host!.Com_PrintMessage(0, $"Unknown ent type {type} in CScr_GetFieldSetForEntityType.\n", 0);
                GscVm.Scr_Error(instance, "Unknown client field set.", false);
                return;
            }
            AddField(instance, world, set, 1, new EntityWords(image));
        }));
        // ===== t6mp 007ce060 (body 004916e0): CScr_CodeGetPlayerStateClientField =====
        // (entity, name): the entity reference is read and dropped; the toplayer set over cg.predictedPlayerState.
        GscNatives.Register(0x007ce060, (GscBuiltinFunction)(instance =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007ce060);
            GscVm.Scr_GetEntityRef(instance, 0);
            AddField(instance, world, ClientFieldSet.ToPlayer, 1, new PlayerWords(world.PredictedPlayerState));
        }));
        // ===== t6mp 007ce0e0 (body 00491790): CScr_CodeGetWorldClientField =====
        // (name): the world set over cg.nextSnap->matchState.
        GscNatives.Register(0x007ce0e0, (GscBuiltinFunction)(instance =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007ce0e0);
            byte[] match = world.SnapshotMatchState ??
                throw new GscTrapException(0x007ce0e0, "codegetworldclientfield before the first snapshot (cg.nextSnap is NULL)");
            AddField(instance, world, ClientFieldSet.World, 0, new ImageWords(match));
        }));
        // ===== t6mp 007cb7e0 (body 0048e3d0): CScr_GetGametypeSetting =====
        // As GScr_GetGametypeSetting over the client instance: an unknown setting pushes nothing.
        GscNatives.Register(0x007cb7e0, (GscBuiltinFunction)(instance =>
        {
            byte[] name = instance.sl.SL_ConvertToString(GscVm.Scr_GetConstString(instance, 0)).ToArray();
            int end = Array.IndexOf(name, (byte)0);
            if (end >= 0) name = name[..end];
            var settings = instance.host!.GametypeSettings;
            int type = settings.Com_GametypeSettings_GetMemberType(name);
            if (type == -1) return;
            // DDL_FLOAT_TYPE 5, DDL_FIXEDPOINT_TYPE 6.
            if (type is 5 or 6) GscVm.Scr_AddFloat(instance, settings.Com_GametypeSettings_GetFloat(name, false));
            else GscVm.Scr_AddInt(instance, unchecked((int)settings.Com_GametypeSettings_GetUInt(name, false)));
        }));
    }

    // BG_GetClientField(set, name): fieldType 0 pushes the masked integer, 1 BG_GetClientFieldFloatVal; any other type
    // pushes nothing. A field the set does not hold is retail's NULL dereference (BgClientFields' loud trap).
    static void AddField(GscInstance instance, T6ClientScriptWorld world, int set, uint nameIndex, IClientFieldWords data)
    {
        string name = Encoding.Latin1.GetString(instance.sl.SL_ConvertToString(GscVm.Scr_GetConstString(instance, nameIndex))).TrimEnd('\0');
        var fields = world.ClientFields.Fields;
        var field = fields.GetClientField(set, name) ??
            throw new GscTrapException(0x004c4b30, $"BG_GetClientField({ClientFieldSet.Name(set)}, {name}): no such client field (retail dereferences NULL)");
        if (field.fieldType == ClientFieldType.Int)
            GscVm.Scr_AddInt(instance, unchecked((int)fields.GetClientFieldIntVal(set, name, data)));
        else if (field.fieldType == ClientFieldType.Float)
            GscVm.Scr_AddFloat(instance, fields.GetClientFieldFloatVal(set, name, data));
    }

    // nextState.lerp as the client-field record of an entity set.
    sealed class EntityWords(byte[] image) : IClientFieldWords
    {
        public ref uint Word(uint offset)
        {
            if (offset != BgClientFields.Layout.EntityClientFields) throw new InvalidDataException("Unexpected entity client-field offset.");
            return ref new ImageWords(image).Word((uint)(GL.entityState_s.lerp + GL.LerpEntityState.clientFields));
        }
    }

    // playerState_s as the record of the toplayer set (the port's playerState layout names the two words).
    sealed class PlayerWords(byte[] image) : IClientFieldWords
    {
        public ref uint Word(uint offset) => ref new ImageWords(image).Word(offset switch
        {
            BgClientFields.Layout.PlayerClientFields => GL.playerState_s.clientFields,
            BgClientFields.Layout.PlayerClientFields2 => GL.playerState_s.clientFields2,
            _ => throw new InvalidDataException("Unexpected toplayer client-field offset.")
        });
    }

    static Vector3 Vector(byte[] image, int offset) => new(BitConverter.ToSingle(image, offset),
        BitConverter.ToSingle(image, offset + 4), BitConverter.ToSingle(image, offset + 8));
    static void AddVector(GscInstance instance, Vector3 value) =>
        GscVm.Scr_AddVector(instance, new float[] { value.X, value.Y, value.Z });
}

internal sealed partial class T6ClientScriptWorld
{
    static readonly byte[] zeroPlayerState = new byte[GL.playerState_s.Size];
    byte[]? predictedPlayerState;
    // cg.predictedPlayerState: zeroed cg memory until CG_PredictPlayerState first writes it.
    internal byte[] PredictedPlayerState => predictedPlayerState ?? zeroPlayerState;
    // cg.nextSnap->matchState.
    internal byte[]? SnapshotMatchState => snapshot?.MatchState;
}
