using System.Buffers.Binary;
using System.Numerics;

namespace T6.Game;

// When the received cgame model pass (T6ReceivedCgameModelScene.Refresh) has to run again.
//
// Retail composes every centity's DObj and pose once per client frame (CG_AddPacketEntities, cg_view_mp.cpp) and every
// later reader (the prediction's GJK queries, aim targets, FX bolts, the HUD) reads that state. This client's readers ask
// the scene on demand, so the scene answers "has anything the pass reads moved since the last pass" exactly:
//
//  * CGameModelKey: the scalar inputs (the admitted snapshot, the cgame clock, the model epoch, the mutation count, the
//    configstrings, the viewer the model selection and the draw gating depend on).
//  * CGameModelMutation: bumped by every write to the pass's object-graph inputs (the per-entity CGameModelState, the
//    animation records and trees of the client DObjs, the actor DObjs). A writer bumps AFTER it wrote.
//  * CGameEntityRevision: the entity tables themselves, as one write count. An entity announces a change of its Origin
//    and Angles itself; a writer of its raw image (dozens of sites, through spans) calls Entity.Touch after it wrote;
//    the table membership, the model state of a client entity and the predicted player state a turret reads bump it
//    where they change. A pass is current while the count it captured is unchanged.
//  * CGameModelInputs: the same tables by value. Only T6_RECEIVEDSCENE_VERIFY=1 keeps and compares it: with the verify
//    switch on, every ask that the revision answers "current" must also match by value, which names a writer that
//    forgot to announce.
internal sealed partial class T6ClientScriptWorld
{
    ulong cgameModelMutation;
    internal ulong CGameModelMutation => cgameModelMutation;

    /// <summary>A write to an input of the received cgame model pass that the key and the entity tables do not see.</summary>
    internal void NoteCGameModelMutation()
    {
        cgameModelMutation = unchecked(cgameModelMutation + 1);
        MutationObserver?.Invoke();
    }

    /// <summary>DIAGNOSTIC (not retail): the headless ask probe's view of every mutation count bump.</summary>
    internal Action? MutationObserver;

    /// <summary>
    /// Counts the writes to the entity tables the received cgame model pass reads: the origin, angles and image of an
    /// entity (<see cref="Entity"/> announces its own Origin and Angles; an image writer calls <see cref="Entity.Touch"/>
    /// after it wrote), the membership of the packet and fake entity tables, the model state of a client entity
    /// (<c>ClientCent.HasDObj</c>, <c>ClientCent.ComposedModels</c>) and the predicted player state a turret reads. The
    /// pass is current while the count it captured before it ran is unchanged, so the answer is one comparison instead of
    /// a walk over every entity. A writer bumps AFTER it wrote; a bump with no change only costs one extra pass.
    /// </summary>
    internal sealed class CGameEntityRevision
    {
        ulong value;
        internal ulong Value => value;
        internal void Bump() => value = unchecked(value + 1);
    }

    readonly CGameEntityRevision entityRevision = new();
    /// <summary>The entity-table write count (see <see cref="CGameEntityRevision"/>).</summary>
    internal ulong CGameEntityRevisionNow => entityRevision.Value;
    /// <summary>A change of the entity tables no entity announces itself: a slot taken or freed, a table replaced.</summary>
    internal void NoteCGameEntityTables() { entityRevision.Bump(); MutationObserver?.Invoke(); }

    // CG_WhatModelShouldLocalPlayerSee's viewer: the local client and its team, or the followed client's team while its
    // view is shown (otherFlags & 2, not in a killcam).
    (int Viewer, int Team) CGameModelViewer()
    {
        var cg = engine.cgArray ?? throw new InvalidOperationException("Model selection has no cgame owner.");
        int viewer = cg.clientNum;
        int team = cg.clientinfo[viewer].team;
        if ((cg.predictedPlayerState.otherFlags & 2) != 0 && cg.inKillCam == 0)
            team = cg.clientinfo[cg.predictedPlayerState.clientNum].team;
        return (viewer, team);
    }

    internal readonly struct CGameModelKey : IEquatable<CGameModelKey>
    {
        readonly object? snapshot;
        readonly int time, viewer, viewerTeam, localTeam, thirdPerson, killCam;
        readonly ulong epoch, mutation, configstrings;
        readonly uint otherFlags;
        readonly bool demo;

        internal CGameModelKey(object? snapshot, int time, ulong epoch, ulong mutation, ulong configstrings, bool demo,
            int viewer, int viewerTeam, int localTeam, uint otherFlags, int thirdPerson, int killCam)
        {
            this.snapshot = snapshot; this.time = time; this.epoch = epoch; this.mutation = mutation;
            this.configstrings = configstrings; this.demo = demo; this.viewer = viewer; this.viewerTeam = viewerTeam;
            this.localTeam = localTeam;
            this.otherFlags = otherFlags; this.thirdPerson = thirdPerson; this.killCam = killCam;
        }

        // The snapshot is an identity, never a value.
        public bool Equals(CGameModelKey other) => ReferenceEquals(snapshot, other.snapshot) && time == other.time &&
            epoch == other.epoch && mutation == other.mutation && configstrings == other.configstrings && demo == other.demo &&
            viewer == other.viewer && viewerTeam == other.viewerTeam && localTeam == other.localTeam && otherFlags == other.otherFlags &&
            thirdPerson == other.thirdPerson && killCam == other.killCam;
        public override bool Equals(object? obj) => obj is CGameModelKey other && Equals(other);

        /// <summary>DIAGNOSTIC (not retail): the names of the scalar inputs that differ (the miss attribution of the headless ask probe).</summary>
        internal string Diff(CGameModelKey other)
        {
            var names = new List<string>();
            if (!ReferenceEquals(snapshot, other.snapshot)) names.Add("snapshot");
            if (time != other.time) names.Add("time");
            if (epoch != other.epoch) names.Add("epoch");
            if (mutation != other.mutation) names.Add("mutation");
            if (configstrings != other.configstrings) names.Add("configstrings");
            if (demo != other.demo) names.Add("demo");
            if (viewer != other.viewer || viewerTeam != other.viewerTeam || localTeam != other.localTeam) names.Add("viewer");
            if (otherFlags != other.otherFlags) names.Add("otherFlags");
            if (thirdPerson != other.thirdPerson) names.Add("thirdPerson");
            if (killCam != other.killCam) names.Add("killCam");
            return string.Join('+', names);
        }
        public override int GetHashCode() => throw new NotSupportedException("A model key is compared, never hashed.");
    }

    /// <summary>The scalar inputs of the received cgame model pass as they stand now.</summary>
    internal CGameModelKey CGameModelKeyNow()
    {
        // Without a cgame there is no clock, no snapshot and no entity: nothing for a pass to read but the counters.
        if (engine.cgArray is not { } cg)
            return new(snapshot, 0, CGameModelEpoch, cgameModelMutation, engine.gameState.Revision, DemoPlaying, 0, 0, 0, 0, 0, 0);
        var (viewer, team) = CGameModelViewer();
        return new(snapshot, cg.time, CGameModelEpoch, cgameModelMutation, engine.gameState.Revision, DemoPlaying,
            viewer, team, cg.clientinfo[cg.clientNum].team, cg.predictedPlayerState.otherFlags, cg.renderingThirdPerson, cg.inKillCam);
    }

    /// <summary>
    /// The entity-side inputs of the received cgame model pass, kept by value (the verify mode's reference for
    /// <see cref="CGameEntityRevision"/>): for each entity the pass publishes (a
    /// packet entity, then a client script mover with a DObj, in the order CaptureReceivedModels walks them) its image,
    /// origin, angles and composed model list; the entity a published one is linked to; and, while a turret is
    /// published, the predicted player state its controllers read. <see cref="Capture"/> records them,
    /// <see cref="Matches"/> says whether they are still what was recorded. Buffers are reused between captures.
    /// </summary>
    internal sealed class CGameModelInputs(T6ClientScriptWorld world)
    {
        sealed class Item
        {
            internal int Number;
            internal Entity? Entity;
            internal byte[] Image = [];
            internal Vector3 Origin, Angles;
            internal T6ClientModelScene.Model[]? Composed;
        }

        readonly List<Item> items = [];
        byte[]? turretState;
        int count;
        bool recorded;

        /// <summary>Records the inputs as they stand now.</summary>
        internal void Capture()
        {
            recorded = false;
            Walk(true);
            recorded = true;
        }

        /// <summary>Whether the inputs are still what <see cref="Capture"/> recorded.</summary>
        internal bool Matches() { mismatch = -1; return recorded && Walk(false); }

        /// <summary>The entity <see cref="Matches"/> found changed (-1: none, or a change in the set of entities).</summary>
        internal int Mismatch => mismatch;
        int mismatch = -1;

        // One walk serves both: the same entities in the same order, recorded or compared.
        bool Walk(bool capture)
        {
            int at = 0;
            bool turret = false;
            foreach (var (number, entity) in world.entities)
                if (!Visit(number, entity, ref at, ref turret, capture)) return false;
            foreach (var (number, entity) in world.ClientModelEntities())
                if (!Visit(number, entity, ref at, ref turret, capture)) return false;
            if (capture)
            {
                count = at;
                CaptureTurretState(turret);
                return true;
            }
            return at == count && TurretStateMatches(turret);
        }

        bool Visit(int number, Entity entity, ref int at, ref bool turret, bool capture)
        {
            int type = BinaryPrimitives.ReadUInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.eType));
            if (!OwnsReceivedModel(type)) return true;
            if (type == T6ClientTurret.EntityType) turret = true;
            if (!Take(number, entity, ref at, capture)) return false;
            // The entity this one is linked to (Evaluate in CaptureOwnedReceivedModels reads its image, its generation and,
            // when it is not a published entity, its pose).
            int parent = BinaryPrimitives.ReadUInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.clientLinkInfo)) - 1;
            if (parent >= 0 && parent != 0x3ff && world.entities.TryGetValue(parent, out var parentEntity))
                return Take(parent, parentEntity, ref at, capture);
            return true;
        }

        bool Take(int number, Entity entity, ref int at, bool capture)
        {
            var composed = number >= T6ClientFakeEntities.FirstEntity ? world.ComposedClientEntityModels(number) : null;
            if (capture)
            {
                if (at == items.Count) items.Add(new());
                var item = items[at++];
                item.Number = number; item.Entity = entity; item.Origin = entity.Origin; item.Angles = entity.Angles;
                item.Composed = composed;
                if (item.Image.Length != entity.Image.Length) item.Image = new byte[entity.Image.Length];
                entity.Image.CopyTo(item.Image, 0);
                return true;
            }
            if (at >= count) return false;
            var held = items[at++];
            bool same = held.Number == number && ReferenceEquals(held.Entity, entity) && ReferenceEquals(held.Composed, composed) &&
                T6Bits.Equal(held.Origin, entity.Origin) && T6Bits.Equal(held.Angles, entity.Angles) &&
                held.Image.AsSpan().SequenceEqual(entity.Image);
            if (!same) mismatch = number;
            return same;
        }

        // CG_Turret's controllers read the predicted player state (T6ClientScriptWorld.TurretControllers).
        void CaptureTurretState(bool turret)
        {
            if (!turret) { turretState = null; return; }
            var state = world.predictedPlayerState ?? noPlayerState;
            if (turretState == null || turretState.Length != state.Length) turretState = new byte[state.Length];
            state.CopyTo(turretState, 0);
        }

        bool TurretStateMatches(bool turret) =>
            turret ? turretState != null && turretState.AsSpan().SequenceEqual(world.predictedPlayerState ?? noPlayerState)
                   : turretState == null;
    }
}
