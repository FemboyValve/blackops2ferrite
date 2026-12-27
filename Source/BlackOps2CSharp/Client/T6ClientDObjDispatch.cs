using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

// Cgame policy stays in the game. Providers read Ferrite's evaluated components;
// no transform is manufactured when an authored tag is absent.
internal sealed class T6ClientDObjDispatch
{
    internal readonly record struct Request(int Entity, int Generation, bool Predicted, string Tag, int ClientTime = 0);
    internal readonly record struct Sample(T6WeaponBoltPose.Result Result, T6FxEvaluation.Orientation Pose);
    Func<Request, Sample>? capture;
    Request cachedRequest;
    T6FxEvaluation.Orientation cachedPose;
    bool cached;

    internal void Bind(Func<Request, Sample> provider)
    {
        capture = provider ?? throw new ArgumentNullException(nameof(provider));
        cached = false;
    }
    internal void Unbind() { capture = null; exists = null; models = null; characters = null; compositions = null; cached = false; }

    // Com_GetClientDObj: clientObjMap[localClient * 0x701 + entnum] (CScr_HasDObj 00488090). The owner of each entity
    // type's client DObj answers; a missing tag or an unready bolt pose is not a missing DObj.
    internal readonly record struct Owner(int Entity, int Generation, bool Predicted);
    Func<Owner, bool>? exists;
    internal void BindExistence(Func<Owner, bool> provider) =>
        exists = provider ?? throw new ArgumentNullException(nameof(provider));
    internal bool Exists(Owner owner) => (exists ?? throw new GscTrapException(0x0043add0,
        "Client DObj query has no mounted cgame DObj owner."))(owner);
    internal void Invalidate() => cached = false;

    // The XModels of that DObj in DObj order (DObj.models[numModels]), null without one: what DObjCreate was given.
    Func<Owner, uint[]?>? models;
    internal void BindModels(Func<Owner, uint[]?> provider) =>
        models = provider ?? throw new ArgumentNullException(nameof(provider));
    internal uint[]? Models(Owner owner) => (models ?? throw new GscTrapException(0x005d2590,
        "Client DObj model query has no mounted cgame DObj owner."))(owner);

    // The DObj of a player or corpse with its world-space skeleton (CG_DObjCalcPose's), for DObjTraceline: the models, DObjCreate's
    // modelParents bytes, the ignore-collision mask and every model's bones end to end. Null without one.
    internal sealed record CharacterDObj(uint[] Models, byte[] ModelParents, uint IgnoreCollision, T6DObjAnimMat[] Skeleton);
    Func<Owner, CharacterDObj?>? characters;
    internal void BindCharacters(Func<Owner, CharacterDObj?> provider) =>
        characters = provider ?? throw new ArgumentNullException(nameof(provider));
    internal CharacterDObj? Character(Owner owner) => (characters ?? throw new GscTrapException(0x00499ce0,
        "DObjTraceline: the character DObj has no mounted client pose owner."))(owner);

    // The composition of a player or corpse DObj without its pose (BG_UpdatePlayerDObj's DObjCreate: the models, the
    // modelParents bytes, the ignore-collision mask), for DObjCalcBounds (CG_CalcWorldBounds 006804ee: the link bounds of a
    // player that is not linked as a character). Null without a DObj. A host that mounts a posed character owner and no
    // composition owner answers from the character's (the live client); with neither, the query traps (004912f0).
    internal readonly record struct Composition(uint[] Models, byte[] ModelParents, uint IgnoreCollision);
    Func<Owner, Composition?>? compositions;
    internal void BindCompositions(Func<Owner, Composition?> provider) =>
        compositions = provider ?? throw new ArgumentNullException(nameof(provider));
    internal Composition? Composed(Owner owner)
    {
        if (compositions is { } provider) return provider(owner);
        if (characters is { } posed) return posed(owner) is { } character
            ? new(character.Models, character.ModelParents, character.IgnoreCollision) : null;
        throw new GscTrapException(0x004912f0, "DObjCalcBounds: the character DObj has no mounted client composition owner.");
    }

    internal bool TryTag(Request request, out T6FxEvaluation.Orientation pose)
    {
        var provider = capture ?? throw new GscTrapException(0x006357a0,
            "Client tag query has no evaluated cgame DObj dispatcher.");
        if (cached && request == cachedRequest) { pose = cachedPose; return true; }
        Sample sample = provider(request);
        // Weapon flash code deliberately permits MissingBone/root fallback.
        // CScr_UpdateTagInternal does not: its caller leaves undefined.
        if (sample.Result != T6WeaponBoltPose.Result.Bone) { pose = default; return false; }
        pose = sample.Pose;
        cachedRequest = request; cachedPose = pose; cached = true;
        return true;
    }

    // CG_GetTagMatrix for a pose reader: the tag's world matrix, null without a DObj owner, the DObj or the tag.
    internal T6FxEvaluation.Orientation? SampleTag(Request request) =>
        capture is { } provider && provider(request) is { Result: T6WeaponBoltPose.Result.Bone } sample ? sample.Pose : null;

    internal static Vector3 Angles(T6FxEvaluation.Orientation pose)
    {
        Span<float> axis = stackalloc float[9] { pose.Forward.X, pose.Forward.Y, pose.Forward.Z,
            pose.Right.X, pose.Right.Y, pose.Right.Z, pose.Up.X, pose.Up.Y, pose.Up.Z };
        Span<float> angles = stackalloc float[3];
        GscBuiltinsCommon.AxisToAngles(axis, angles);
        return new(angles[0], angles[1], angles[2]);
    }
}

internal sealed partial class T6ClientScriptWorld
{
    internal T6ClientDObjDispatch DObjs { get; } = new();

    // Com_GetClientDObj for a script entity number (CScr_HasDObj 00488090). CG_ProcessEntity (0043afb0) gives a DObj
    // to the general, player, corpse, item, missile, script mover, turret and vehicle/helicopter/plane/vehicle-corpse
    // (CG_Vehicle 004385a0 / t6mp 007a1ff0; ET_PLANE via CG_ScriptMover) types the port presents; a destructible script
    // mover belongs to the unmounted destructible presentation. Types 5, 7, 10 and 0x13 never receive one, nor does a
    // zbarrier (0x14): CG_ZBarrier gives its pieces, client script movers of their own (T6ClientZBarriers.cs), the DObjs.
    readonly HashSet<int> unownedDObjTypes = [];
    internal bool HasClientDObj(int number)
    {
        RequireGameplayPhase();
        // A client script entity holds the DObj CG_ScriptMover_GetDObj last left it (setmodel, or its frame).
        if (FakeEntities.FindEntity(number) != null) return FindClientCent(number)?.HasDObj ?? false;
        bool predicted = number == ClientNum;
        var packet = FindPacketEntity(number);
        // CG_ShutdownEntity frees the DObj of an entity that left the snapshot.
        if (packet == null) return predicted && DObjs.Exists(new(number, 0, true));
        int type = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(packet.Image.AsSpan(GL.entityState_s.eType));
        uint flags = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(
            packet.Image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags));
        // An event entity (eType 0x15 and above: CG_CheckEvents runs its event, CG_ProcessEntity never sees it) has none.
        if (type >= 0x15) return false;
        switch (type)
        {
            case 5: case 7: case 10: case 0x13: case ZBarrierEntityType: return false;
            case 0: case 1: case 2: case 3: case 4: case 0xb: break;
            case 0xc: case 0xd: case 0xe: case 0xf: break;             // CG_Vehicle (004385a0 / t6mp 007a1ff0) and ET_PLANE (CG_ScriptMover)
            case 6 when (flags & 0x20000) == 0: break;
            case ActorEntityType: case ActorCorpseEntityType: break;   // CG_UpdateActorDObj's DObj (T6ClientActors.cs)
            // No client DObj exists in this client for a type whose cgame owner is not mounted (a destructible script
            // mover): Com_GetClientDObj is null here, said once per type.
            // An owner that mounts one adds its type above and answers through DObjs.Exists.
            default:
                if (unownedDObjTypes.Add(type == 6 ? -6 : type))
                    game.clientInst.host?.Com_PrintMessage(0x19, "^3Com_GetClientDObj: entity type " + type +
                        (type == 6 ? " (a destructible script mover)" : "") + " has no cgame DObj owner in this client; it holds no client DObj" + (char)10, 2);
                return false;
        }
        return DObjs.Exists(new(number, predicted ? 0 : packet.Generation, predicted));
    }
}
