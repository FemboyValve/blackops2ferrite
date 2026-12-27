using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using T6.Content;

namespace T6.Game;

internal sealed partial class T6ClientScriptWorld
{
    // CG_ResetEntity owns these fields separately from entityState. In particular
    // attachments are not the server's four script-mover attachment slots.
    // Every write to a field reaches the received model pass (T6ReceivedCgameModelScene), so each one announces itself
    // (NoteCGameModelMutation).
    internal sealed class CGameModelState(T6ClientScriptWorld world, int generation, int type)
    {
        internal readonly int Generation = generation, Type = type;
        uint flags1;
        internal uint Flags1
        {
            get => flags1;
            set { if (value == flags1) return; flags1 = value; world.NoteCGameModelMutation(); }
        }
        readonly ushort[] models = new ushort[2], tags = new ushort[2];
        /// <summary>The model and the tag name of attachment slot 0 or 1 (0: none).</summary>
        internal ushort ModelAt(int slot) => models[slot];
        internal ushort TagAt(int slot) => tags[slot];
        internal void SetAttachment(int slot, ushort model, ushort tag)
        {
            if (models[slot] == model && tags[slot] == tag) return;
            models[slot] = model; tags[slot] = tag;
            world.NoteCGameModelMutation();
        }
        Func<int, T6ClientModelScene.Model[], T6BoneSample[][]>? evaluateAnimation;
        internal Func<int, T6ClientModelScene.Model[], T6BoneSample[][]>? EvaluateAnimation
        {
            get => evaluateAnimation;
            set { evaluateAnimation = value; world.NoteCGameModelMutation(); }
        }
        // The animation scratch the received model pass reuses for this entity (CentAnimLocals): the DObjAnimMat floats
        // and the per-model bone samples. Never handed to a reader outside the pass.
        internal float[]? AnimMat;
        internal T6BoneSample[][]? AnimLocals;
    }
    readonly Dictionary<int, CGameModelState> cgameModels = [];
    readonly Dictionary<int, T6MissilePresentation.Entity> cgameModelMotion = [];
    ServerSnapshot? cgameModelSnapshot;
    readonly List<int> staleMotionScratch = [];
    internal ulong CGameModelEpoch { get; private set; }

    /// <summary>The cgame's interpolation pair: cg.snap / cg.nextSnap serverTime and cg.frameInterpolation.</summary>
    internal T6CgameLerp FrameLerp => T6CgameLerp.Of(engine.cgArray);

    /// <summary>CG_TransitionSnapshot (0049a210): every received entity's prevState takes its nextState.lerp (the cgame
    /// model trajectories and the completed-pose resolver's centities).</summary>
    internal void TransitionSnapshot()
    {
        RequireGameplayPhase();
        AdmitCGameModelMotion();
        foreach (var motion in cgameModelMotion.Values) motion.Transition();
        completedEntityPoses?.Transition();
        Motion.Transition();
    }

    internal void AdmitCGameModelMotion()
    {
        if (snapshot == null || ReferenceEquals(snapshot, cgameModelSnapshot)) return;
        bool restart = cgameModelSnapshot == null || ((snapshot.SnapFlags ^ cgameModelSnapshot.SnapFlags) & 4) != 0;
        if (restart) { cgameModelMotion.Clear(); cgameModels.Clear(); CGameModelEpoch = checked(CGameModelEpoch + 1); }
        foreach (var (number, entity) in entities)
        {
            int type = BinaryPrimitives.ReadUInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.eType));
            if (!OwnsReceivedModel(type)) continue;
            var state = new T6MissilePresentation.State(number, entity.Generation, entity.Image.ToArray(), false, 0, null);
            if (!cgameModelMotion.TryGetValue(number, out var motion) || motion.Current.Generation != entity.Generation || motion.Current.Type != type)
                cgameModelMotion[number] = new(state, snapshot.ServerTime);
            else
            {
                motion.Previous = motion.Current; motion.PreviousTime = motion.CurrentTime;
                motion.Current = state; motion.CurrentTime = snapshot.ServerTime;
            }
        }
        // Entities the snapshot no longer holds (or holds as another type): collected first, the dictionary cannot change
        // under its enumeration. A scratch list, not a LINQ chain: this runs for every admitted snapshot.
        staleMotionScratch.Clear();
        foreach (int number in cgameModelMotion.Keys)
            if (!entities.TryGetValue(number, out var current) ||
                !OwnsReceivedModel(BinaryPrimitives.ReadUInt16LittleEndian(current.Image.AsSpan(GL.entityState_s.eType))))
                staleMotionScratch.Add(number);
        foreach (int number in staleMotionScratch) { cgameModelMotion.Remove(number); cgameModels.Remove(number); }
        cgameModelSnapshot = snapshot;
    }

    // The general / script-mover half of the CG_TransitionKillcam exit loop (t6mp 007d22a0): ResetEntity_Internal(cent, 1, 1)
    // (recovered 00498fa0). CG_ShutdownEntity clears the cgame-owned attachment names and scripted animation of these types,
    // CG_SafeDObjFree frees the DObj of every entity above 0x6d, and prevState takes nextState.lerp, so the first live frame
    // evaluates the live trajectory alone.
    internal void ResetKillcamExitModels(ServerSnapshot source)
    {
        RequireGameplayPhase();
        if (!ReferenceEquals(snapshot, source))
            throw new InvalidOperationException("Killcam exit entity reset requires the completed CSC snapshot transaction.");
        AdmitCGameModelMotion();
        foreach (var motion in cgameModelMotion.Values)
        { motion.Previous = motion.Current; motion.PreviousTime = motion.CurrentTime; }
        cgameModels.Clear();
        CGameModelEpoch = checked(CGameModelEpoch + 1);
    }

    (Vector3 Origin, Vector3 Angles) EvaluatedCGameModelPose(int number)
    {
        if (!cgameModelMotion.TryGetValue(number, out var motion))
            throw new InvalidOperationException("Received DObj has no admitted cgame trajectory pair.");
        var dvars = engine.Dvars ?? throw new InvalidOperationException("Received DObj trajectories require the actual client dvar owner.");
        return T6ClientEntityPose.InterpolateStates(motion, FrameLerp,   // every packet entity type (CG_InterpolateEntityPosition)
            name => dvars.GetFloat(dvars.FindVar(Encoding.Latin1.GetBytes(name))));
    }

    readonly List<T6ClientModelScene.Model> attachedScratch = new(2);
    readonly Dictionary<int, T6ClientModelScene.Description> compositionScratch = [], completedScratch = [];
    readonly HashSet<int> evaluatingScratch = [];
    uint[] modelHeaderScratch = new uint[8];

    // The XModel headers of a DObj's models, in a buffer the next call overwrites.
    ReadOnlySpan<uint> ModelHeaders(T6ClientModelScene.Model[] models)
    {
        if (modelHeaderScratch.Length < models.Length) modelHeaderScratch = new uint[models.Length];
        for (int i = 0; i < models.Length; ++i) modelHeaderScratch[i] = models[i].Header;
        return modelHeaderScratch.AsSpan(0, models.Length);
    }

    internal CGameModelState RequireCGameModelState(int number)
    {
        var entity = RequireEntity(number);
        int type = BinaryPrimitives.ReadUInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.eType));
        if (!cgameModels.TryGetValue(number, out var state) || state.Generation != entity.Generation || state.Type != type)
            cgameModels[number] = state = new(this, entity.Generation, type);
        return state;
    }

    internal void CaptureOwnedReceivedModels(Action<T6ClientModelScene.Description> publish,
        Func<T6ClientDObjDispatch.Request, T6ClientDObjDispatch.Sample> captureParentTag)
    {
        ArgumentNullException.ThrowIfNull(publish);
        ArgumentNullException.ThrowIfNull(captureParentTag);
        AdmitCGameModelMotion();
        // The pass runs whenever its inputs moved, up to many times a frame: its scratch is kept (and cleared per pass).
        var attached = attachedScratch;
        var compositions = compositionScratch;
        var completed = completedScratch;
        var evaluating = evaluatingScratch;
        compositions.Clear(); completed.Clear(); evaluating.Clear();
        try
        {
            var descriptions = CaptureReceivedModels(number =>
            {
                var state = RequireCGameModelState(number);
                attached.Clear();
                for (int slot = 0; slot < 2; ++slot)
                {
                    if (state.ModelAt(slot) == 0) continue;
                    ushort tag = state.TagAt(slot);
                    attached.Add(new(ReceivedModel(state.ModelAt(slot)), tag == 0 ? null :
                        Encoding.Latin1.GetString(game.clientInst.sl.SL_ConvertToString(tag))));
                }
                return attached;
            }, number => (RequireCGameModelState(number).Flags1 & 4) != 0,
                EvaluatedCGameModelPose);
            foreach (var description in descriptions)
            {
                var state = RequireCGameModelState(description.Entity);
                // The entity's animation tree (T6ClientScriptWorld.XAnim.cs) poses the DObj unless an owner set its own.
                var animated = state.EvaluateAnimation?.Invoke(ClientTime, description.Models) ?? CentAnimLocals(description.Entity,
                    description.Generation, description.Type, ModelHeaders(description.Models), state);
                compositions.Add(description.Entity, animated != null ? description with { AnimatedLocals = animated } : description);
            }
            foreach (int number in compositions.Keys) Evaluate(number);
        }
        finally { compositions.Clear(); completed.Clear(); evaluating.Clear(); }

        T6ClientModelScene.Description Evaluate(int number)
        {
            if (completed.TryGetValue(number, out var ready)) return ready;
            if (!evaluating.Add(number)) throw new InvalidDataException("Cyclic received cgame model link.");
            try
            {
                var description = compositions[number];
                var image = RequireEntity(number).Image;
                int parent = BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(GL.entityState_s.clientLinkInfo)) - 1;
                // CG_EntGetLinkToParent returns null for a parent omitted from
                // the latest snapshot: preserve the evaluated unlinked pose.
                if (parent >= 0 && parent != 0x3ff && entities.TryGetValue(parent, out var parentEntity))
                {
                    (Vector3 Origin, Vector3 Angles) parentPose;
                    if (compositions.ContainsKey(parent))
                    {
                        var parentDescription = Evaluate(parent); // Publishes actual parent DObj before its tag is read.
                        parentPose = (parentDescription.Origin, parentDescription.Angles);
                    }
                    // cent->pose of any other parent: the cgame pose resolver (its owner's evaluation on demand, else
                    // CG_InterpolateEntityPosition and its own link).
                    else parentPose = CentPose(parent);
                    int tagIndex = image[GL.entityState_s.clientLinkInfo + 2];
                    var parentFrame = T6ClientEntityPose.Frame(parentPose.Origin, parentPose.Angles);
                    if (tagIndex != 0)
                    {
                        string tag = Encoding.Latin1.GetString(engine.gameState.Get(0xa41 + tagIndex));
                        var sample = captureParentTag(new(parent, parentEntity.Generation, false, tag, ClientTime));
                        // CG_GetTagMatrix writes an identity WORLD matrix when
                        // the admitted parent DObj/tag is absent. This genuine
                        // source branch must not substitute the parent's root.
                        parentFrame = sample.Result == T6WeaponBoltPose.Result.Bone ? sample.Pose : T6FxEvaluation.Orientation.Identity;
                    }
                    var state = cgameModelMotion[number].Current;
                    var linked = T6ClientEntityPose.Link(state.Pos.Delta, state.Angles.Delta, parentFrame);
                    description = description with { Origin = linked.Origin, Angles = linked.Angles };
                }
                publish(description);
                completed.Add(number, description);
                return description;
            }
            finally { evaluating.Remove(number); }
        }
    }

    internal bool CGameUsesOriginLighting(int entity) => (RequireCGameModelState(entity).Flags1 & 0x80) != 0;
    internal void ClearCGameModelOwners()
    { cgameModels.Clear(); cgameModelMotion.Clear(); cgameModelSnapshot = null; ClearTurretCents();
      CGameModelEpoch = checked(CGameModelEpoch + 1); DObjs.Invalidate(); }
}
