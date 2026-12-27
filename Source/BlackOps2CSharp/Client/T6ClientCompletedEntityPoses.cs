using System.Buffers.Binary;
using System.Numerics;

namespace T6.Game;

// centity_t.pose.origin / angles of the packet entities: THE resolver. Every reader of an entity's pose (entity
// sounds, link parents, traces, the client entities linked to a packet entity) asks Resolve, which never fails:
//
//   1. the owner of the entity type's presentation evaluates the entity on demand. Retail poses an entity before
//      anything reads it: CG_AddPacketEntity (004368c0) ahead of the frame's client scripts, and CG_CheckEvents
//      (cg_event.cpp) itself runs CG_CalcEntityLerpPositions and CG_LinkTransformForEntity before an entity's events.
//   2. an entity type without an owner, or one its owner cannot pose now, has CG_CalcEntityLerpPositions' common
//      tail: CG_InterpolateEntityPosition (004389c0) over prevState / nextState, then CG_LinkTransformForEntity
//      (00416280) under its link parent.
//   3. an entity the snapshot no longer holds keeps the pose its centity last had (cg_entities is not cleared when an
//      entity leaves), zero before any.
//
// A new entity type's cgame owner registers with RegisterOwner; nothing else has to change for its readers.
internal sealed class T6ClientCompletedEntityPoses
{
    internal readonly record struct Identity(int Generation, int Type);
    internal readonly record struct Pose(Vector3 Origin, Vector3 Angles);
    /// <summary>Evaluates one admitted entity of the owner's type now; null when the owner cannot pose it.</summary>
    internal delegate Pose? Owner(int entity, int generation);

    sealed class Cent
    {
        internal Identity Identity;
        internal byte[] Previous = [], Next = [];
        internal int PreviousTime, NextTime;
        internal Pose Completed;
        internal int CompletedTime;
        internal bool HasCompleted;
    }

    readonly Dictionary<int, Cent> admitted = [];
    readonly Dictionary<int, Pose> retained = [];
    readonly Dictionary<int, Owner> owners = [];
    readonly HashSet<int> evaluating = [], linking = [];
    readonly Func<int> clientTime;
    readonly Func<T6CgameLerp> frameLerp;
    readonly Func<string, float> dvar;
    readonly Func<int, int, int, T6FxEvaluation.Orientation?> parentTag;
    ServerSnapshot? snapshot;

    /// <param name="clientTime">cg.time.</param>
    /// <param name="dvar">A client dvar's float value (trajectory gravity).</param>
    /// <param name="parentTag">CG_GetTagMatrix of (parent entity, generation, link tag index): null without the DObj
    /// or the tag, where retail leaves an identity matrix at the world origin.</param>
    /// <param name="frameLerp">cg.snap / cg.nextSnap serverTime and cg.frameInterpolation.</param>
    internal T6ClientCompletedEntityPoses(Func<int> clientTime, Func<T6CgameLerp> frameLerp, Func<string, float> dvar,
        Func<int, int, int, T6FxEvaluation.Orientation?> parentTag)
    { this.clientTime = clientTime; this.frameLerp = frameLerp; this.dvar = dvar; this.parentTag = parentTag; }

    /// <summary>CG_TransitionSnapshot: every admitted centity's prevState takes its nextState.</summary>
    internal void Transition()
    {
        foreach (var cent in admitted.Values)
        {
            if (ReferenceEquals(cent.Previous, cent.Next) && cent.PreviousTime == cent.NextTime) continue;
            cent.Previous = cent.Next; cent.PreviousTime = cent.NextTime;
            cent.HasCompleted = false;
        }
    }

    /// <summary>The registration point of an entity type's cgame pose owner (players / corpses / items / missiles,
    /// general entities / script movers, turrets, vehicles, helicopters...). One owner per type: a presentation that is
    /// rebuilt replaces its predecessor.</summary>
    internal void RegisterOwner(int type, Owner owner) => owners[type] = owner ?? throw new ArgumentNullException(nameof(owner));
    internal void UnregisterOwner(int type, Owner owner)
    { if (owners.TryGetValue(type, out var current) && ReferenceEquals(current, owner)) owners.Remove(type); }

    internal void AdmitSnapshot(ServerSnapshot next, int projected = -1, byte[]? projectedImage = null, int projectedGeneration = 0)
    {
        if (ReferenceEquals(snapshot, next)) return;
        if (!next.Extensions.TryGetValue(T6ServerGame.MovementEntityStateExtension, out var bytes))
            throw new InvalidDataException("Completed cgame poses require the received entity census.");
        // Decode and validate before retiring any completed presentation state.
        var census = T6MovementEntitySnapshot.Decode(bytes).ToDictionary(x => x.Slot, x => (x.Generation, x.Image));
        // CG_SetInitialSnapshot / CG_TransitionSnapshot build the followed player's centity from nextSnap.ps.
        if (projected >= 0 && projectedImage != null) census[projected] = (projectedGeneration, projectedImage);
        bool restart = snapshot != null && ((snapshot.SnapFlags ^ next.SnapFlags) & 4) != 0;
        foreach (int entity in admitted.Keys.Where(entity => !census.ContainsKey(entity)).ToArray()) admitted.Remove(entity);
        foreach (var (entity, (generation, image)) in census)
        {
            var identity = new Identity(generation, BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.eType)));
            if (restart || !admitted.TryGetValue(entity, out var cent) || cent.Identity != identity)
                // CG_ResetEntity: a new incarnation starts with prevState = nextState.
                admitted[entity] = new() { Identity = identity, Previous = image, PreviousTime = next.ServerTime, Next = image, NextTime = next.ServerTime };
            else
            {
                cent.Previous = cent.Next; cent.PreviousTime = cent.NextTime;
                cent.Next = image; cent.NextTime = next.ServerTime;
                cent.HasCompleted = false;
            }
        }
        snapshot = next;
    }

    // An owner's completed result for this admitted incarnation (its rendered frame, or an evaluation Resolve asked
    // for). A retained producer cannot republish a recycled entity slot.
    internal bool Publish(int entity, int generation, int type, Vector3 origin, Vector3 angles, int time)
    {
        if (!admitted.TryGetValue(entity, out var cent) || cent.Identity != new Identity(generation, type)) return false;
        cent.Completed = new(origin, angles); cent.CompletedTime = time; cent.HasCompleted = true;
        retained[entity] = cent.Completed;
        return true;
    }

    internal bool Admitted(int entity) => admitted.ContainsKey(entity);

    // CScr_SetOrigin (00475530) / CScr_SetAngles on a packet entity: the script's nextState (the image it wrote the
    // stationary trajectory into) and cent->pose take the value; the next CG_CalcEntityLerpPositions lerps from
    // prevState to that nextState again.
    internal void ScriptWrote(int entity, byte[] nextState, Vector3? origin, Vector3? angles)
    {
        if (!admitted.TryGetValue(entity, out var cent)) return;
        Pose pose = Resolve(entity);
        cent.Next = nextState;
        cent.Completed = new(origin ?? pose.Origin, angles ?? pose.Angles);
        cent.CompletedTime = clientTime(); cent.HasCompleted = true;
        retained[entity] = cent.Completed;
    }

    internal Pose Resolve(int entity)
    {
        if (!admitted.TryGetValue(entity, out var cent)) return retained.GetValueOrDefault(entity);
        int time = clientTime();
        if (cent.HasCompleted && cent.CompletedTime == time) return cent.Completed;
        // An owner that asks for the entity it is evaluating (a link cycle) gets the interpolation.
        if (owners.TryGetValue(cent.Identity.Type, out var owner) && evaluating.Add(entity))
        {
            try
            {
                if (owner(entity, cent.Identity.Generation) is { } evaluated)
                {
                    retained[entity] = evaluated;
                    return evaluated;
                }
            }
            finally { evaluating.Remove(entity); }
        }
        // Not kept as the completed pose: an owner that can pose the entity later in this cgame time is still asked.
        Pose pose = Interpolated(entity, cent, time);
        retained[entity] = pose;
        return pose;
    }

    /// <summary>CG_InterpolateEntityPosition (004389c0) of the entity's own trajectories, no link.</summary>
    internal Pose? Unlinked(int entity) => admitted.TryGetValue(entity, out var cent) ? Lerp(entity, cent, clientTime()) : null;

    Pose Lerp(int entity, Cent cent, int time)
    {
        var motion = new T6MissilePresentation.Entity(new(entity, cent.Identity.Generation, cent.Previous, false, 0, null), cent.PreviousTime)
        { Current = new(entity, cent.Identity.Generation, cent.Next, false, 0, null), CurrentTime = cent.NextTime };
        // cg.frameInterpolation of the cgame's snap / nextSnap pair (CG_InterpolateEntityPosition).
        var (origin, angles) = T6ClientEntityPose.InterpolateStates(motion, frameLerp(), dvar);
        return new(origin, angles);
    }

    Pose Interpolated(int entity, Cent cent, int time)
    {
        Pose pose = Lerp(entity, cent, time);
        // CG_EntGetLinkToParent (00416a40): null for a parent the snapshot does not hold.
        int parent = BinaryPrimitives.ReadUInt16LittleEndian(cent.Next.AsSpan(GL.entityState_s.clientLinkInfo)) - 1;
        if (parent < 0 || parent == 0x3ff || !admitted.TryGetValue(parent, out var parentCent) || !linking.Add(entity)) return pose;
        try
        {
            int tag = cent.Next[GL.entityState_s.clientLinkInfo + 2];
            T6FxEvaluation.Orientation frame;
            if (tag != 0)
                // CG_GetTagMatrix: an identity WORLD matrix when the parent DObj or the tag is absent.
                frame = parentTag(parent, parentCent.Identity.Generation, tag) ?? T6FxEvaluation.Orientation.Identity;
            else
            {
                var parentPose = Resolve(parent);
                frame = T6ClientEntityPose.Frame(parentPose.Origin, parentPose.Angles);
            }
            // CG_LinkTransformForEntity: the nextState trajectory deltas are the local offset.
            var state = new T6MissilePresentation.State(entity, cent.Identity.Generation, cent.Next, false, 0, null);
            var linked = T6ClientEntityPose.Link(state.Pos.Delta, state.Angles.Delta, frame);
            return new(linked.Origin, linked.Angles);
        }
        finally { linking.Remove(entity); }
    }

    internal void Clear()
    {
        admitted.Clear(); retained.Clear(); snapshot = null;
    }
}
