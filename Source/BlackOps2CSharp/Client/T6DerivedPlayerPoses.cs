using System.Numerics;
using T6.Content;
using T6.Content.Loader;

namespace T6.Game;

// The client's own animation of another player's DObj (Docs/T6ClientAnimation.md).
//
// Retail t6mp sends no bone poses: CG_Player (CG_AddPacketEntity) animates every other player from the replicated
// entityState / clientState (legsAnim / torsoAnim, the model and attachment slots, the weapon) through the client's own
// animation data, then DObjCalcSkel poses the DObj. The port's server used to send the posed bones through the
// "t6.player-models" lane. This class is the client half that makes that payload unnecessary for an eType 1 player:
//
//   * the animation numbers (the record's Legs / Torso: playerState legsAnim / torsoAnim, entityState un2.anim, the fields
//     the retail snapshot already replicates) pick the clips through the CLIENT's database (T6PlayerPoseSampler over the
//     client's XAssetDatabase and weapon registry, T6AnimScriptFactory.Data): no server method and no server anim tree;
//   * the models, their parent bones and ignore-collision bits come from the record (the DObj composition the client
//     rebuilds in retail from clientState: BG_UpdatePlayerDObj 00830ea0; NOT RETAIL while it is carried on the wire);
//   * the composition of the local poses is DObjCalcSkel's (T6DObjPose, the same arithmetic as the server's
//     PlayerDObjRawPoses in GDObjHitTrace.cs for a DObj with no entity controller, which is every player in this port).
//
// The animation clock starts when this client first sees an animation number (T6PlayerPoseSampler.Playback), as the
// server's starts when it first sees it, so the two agree when every snapshot is received; after a lost snapshot or a
// late join a looping clip's phase may differ from the server's (retail's lerpFrame has the same property).
internal sealed class T6DerivedPlayerPoses
{
    sealed class Entry
    {
        public int Generation;
        public uint[] Headers = [];
        public string[] Names = [];
        public byte[] WideParents = [];
        public Quaternion[] AttachRotations = [];
        public Vector3[] AttachTranslations = [];
        public T6SkeletalModel[] Skeletons = [];
        public int[][] Duplicates = [];
        public byte[] ParentTags = [], ParentModels = [];
        public T6PlayerPoseSampler.Playback[] Playback = [];
        public bool Reported;
    }

    /// <summary>The comparison of derived against received poses (the compare mode): bones compared, the worst error seen.</summary>
    internal sealed class Comparison
    {
        public long Snapshots, Models, Bones, OverTolerance;
        public float MaxPositionError, MaxRotationErrorDegrees;
        public string Worst = "";
        public override string ToString() =>
            $"derived-vs-wire poses: {Snapshots} entity snapshots, {Models} models, {Bones} bones, max position error {MaxPositionError:G4} units, " +
            $"max rotation error {MaxRotationErrorDegrees:G4} deg, {OverTolerance} bones over tolerance{(Worst.Length != 0 ? " (worst " + Worst + ")" : "")}";
    }

    /// <summary>Tolerance of the comparison: world units / degrees (one tenth of a unit, a tenth of a degree).</summary>
    internal const float PositionTolerance = 0.1f, RotationToleranceDegrees = 0.1f;

    readonly XAssetDatabase database;
    readonly T6PlayerPoseSampler sampler;
    readonly Action<string> log;
    readonly Dictionary<int, Entry> entries = [];
    readonly HashSet<int> kept = [];
    int lastLogged;

    internal Comparison Compared { get; } = new();

    /// <summary>T6_PLAYER_POSES_OWNCLOCK=1: ignore the server's clip clocks and use this client's own (diagnostic: the compare then
    /// reports where the two clocks differ).</summary>
    internal static readonly bool OwnClock = Environment.GetEnvironmentVariable("T6_PLAYER_POSES_OWNCLOCK") == "1";

    internal T6DerivedPlayerPoses(XAssetDatabase database, T6PlayerPoseSampler sampler, Action<string> log)
    {
        this.database = database ?? throw new ArgumentNullException(nameof(database));
        this.sampler = sampler ?? throw new ArgumentNullException(nameof(sampler));
        this.log = log ?? throw new ArgumentNullException(nameof(log));
    }

    /// <summary>Starts a snapshot: <see cref="Release"/> after the last entity drops the entries it did not see.</summary>
    internal void Begin() => kept.Clear();

    /// <summary>Drops the entries of the entities the snapshot did not list.</summary>
    internal void Release()
    {
        if (entries.Count == kept.Count) return;
        foreach (int slot in entries.Keys.Where(slot => !kept.Contains(slot)).ToArray()) entries.Remove(slot);
    }

    /// <summary>
    /// Poses the models of one entity from its derived records (<see cref="T6PresentationWireReader.Record.Derived"/>) at
    /// <paramref name="time"/>. A record without poses gets them written into its Positions / Rotations (what the wire path
    /// would have received); a record with poses is compared against them and keeps the received ones. False: the entity
    /// cannot be derived (a model the client's database does not hold); nothing was written.
    /// </summary>
    internal bool Resolve(int slot, int generation, T6PresentationWireReader wire, int modelCount, int time)
    {
        kept.Add(slot);
        if (modelCount == 0) return true;
        var first = wire.At(0);
        if (!first.Derived) return first.HasPoses;
        if (!entries.TryGetValue(slot, out var entry) || entry.Generation != generation)
            entries[slot] = entry = new Entry { Generation = generation };
        if (!Statics(entry, wire, modelCount)) return false;
        int legs = first.Legs, torso = first.Torso;
        var locals = new T6BoneSample[modelCount][];
        for (int m = 0; m < modelCount; ++m)
        {
            var playback = entry.Playback[m];
            if (first.HasElapsed && !OwnClock)
            {
                // The server's clip clocks: the pose it sampled is reproduced exactly, whatever clock this client keeps.
                playback.Legs = legs; playback.Torso = torso;
                playback.LegsStart = time - first.LegsElapsed; playback.TorsoStart = time - first.TorsoElapsed;
            }
            sampler.Sample(entry.Headers[m], legs, torso, time, playback);
            locals[m] = entry.Playback[m].LocalPose;
            if (locals[m].Length != wire.At(m).Count) return false;
        }
        var raw = Compose(entry, locals);
        bool compare = false;
        for (int m = 0; m < modelCount; ++m) compare |= wire.At(m).HasPoses;
        if (compare) ++Compared.Snapshots;
        for (int m = 0; m < modelCount; ++m)
        {
            var record = wire.At(m);
            var bones = raw[m];
            if (!record.HasPoses)
            {
                for (int b = 0; b < bones.Length; ++b)
                {
                    var neutral = bones[b].ToNeutral();
                    record.Positions[b] = neutral.Translation; record.Rotations[b] = neutral.Rotation;
                }
                continue;
            }
            ++Compared.Models;
            for (int b = 0; b < bones.Length; ++b)
            {
                var neutral = bones[b].ToNeutral();
                float position = Vector3.Distance(neutral.Translation, record.Positions[b]);
                float dot = Math.Min(1f, MathF.Abs(Quaternion.Dot(Quaternion.Normalize(neutral.Rotation), Quaternion.Normalize(record.Rotations[b]))));
                float degrees = 2f * MathF.Acos(dot) * (180f / MathF.PI);
                ++Compared.Bones;
                if (position > PositionTolerance || degrees > RotationToleranceDegrees) ++Compared.OverTolerance;
                if (float.IsNaN(position)) position = float.MaxValue;
                if (float.IsNaN(degrees)) degrees = float.MaxValue;
                if (position > Compared.MaxPositionError || degrees > Compared.MaxRotationErrorDegrees)
                {
                    Compared.MaxPositionError = Math.Max(Compared.MaxPositionError, position);
                    Compared.MaxRotationErrorDegrees = Math.Max(Compared.MaxRotationErrorDegrees, degrees);
                    if (position > PositionTolerance || degrees > RotationToleranceDegrees)
                        Compared.Worst = $"slot {slot} model '{record.Name}' bone {record.Bones[b]} legs {legs} torso {torso} t {time} pos {position:G4} rot {degrees:G4} " +
                            $"| server legsStart {time - first.LegsElapsed} torsoStart {time - first.TorsoElapsed} elapsed {first.LegsElapsed}/{first.TorsoElapsed} " +
                            $"| client legsStart {entry.Playback[m].LegsStart} torsoStart {entry.Playback[m].TorsoStart} elapsed {Math.Max(0, time - entry.Playback[m].LegsStart)}/{Math.Max(0, time - entry.Playback[m].TorsoStart)}";
                }
            }
        }
        if (compare && Compared.Snapshots - lastLogged >= 200)
        {
            lastLogged = (int)Compared.Snapshots;
            log("T6 " + Compared);
        }
        return true;
    }

    // Everything that does not change from snapshot to snapshot: the headers, the parent model / tag of each model (from
    // the DObj-wide bone the record carries), the skeletons and the duplicate-bone sources. A change of any of them is a
    // new DObj, whose animation clocks start again (the server rebuilds its DObj, and its Playback, on the same changes).
    bool Statics(Entry entry, T6PresentationWireReader wire, int modelCount)
    {
        bool same = entry.Headers.Length == modelCount;
        for (int m = 0; same && m < modelCount; ++m)
        {
            var record = wire.At(m);
            same = entry.Names[m] == record.Name && entry.WideParents[m] == record.Parent &&
                entry.AttachRotations[m] == record.AttachRotation && entry.AttachTranslations[m] == record.AttachTranslation;
        }
        if (same) return true;
        var headers = new uint[modelCount];
        var skeletons = new T6SkeletalModel[modelCount];
        var names = new string[modelCount];
        var wide = new byte[modelCount];
        var rotations = new Quaternion[modelCount];
        var translations = new Vector3[modelCount];
        var parentTags = new byte[modelCount];
        var parentModels = new byte[modelCount];
        var starts = new int[modelCount];
        var boneNames = new ushort[modelCount][];
        for (int m = 0; m < modelCount; ++m)
        {
            var record = wire.At(m);
            var asset = database.Find(XAssetType.XModel, record.Name);
            if (asset is null)
            {
                if (!entry.Reported) log($"T6 derived player pose: model '{record.Name}' is not in the client's database.");
                entry.Reported = true;
                return false;
            }
            headers[m] = asset.Header;
            skeletons[m] = sampler.Model(asset.Header);
            if (skeletons[m].Bones.Count != record.Count) return false;
            names[m] = record.Name; wide[m] = record.Parent;
            rotations[m] = record.AttachRotation; translations[m] = record.AttachTranslation;
            if (m > 0) starts[m] = starts[m - 1] + wire.At(m - 1).Count;
            // The inverse of T6ServerDObj.WideParents: the model whose bone range holds the DObj-wide bone, and the bone in it.
            parentTags[m] = parentModels[m] = 0xff;
            if (record.Parent != 0xff)
            {
                for (int parent = 0; parent < m; ++parent)
                    if (record.Parent >= starts[parent] && record.Parent < starts[parent] + wire.At(parent).Count)
                    { parentModels[m] = (byte)parent; parentTags[m] = (byte)(record.Parent - starts[parent]); break; }
                if (parentTags[m] == 0xff) return false;
            }
            uint table = database.Memory.U32(asset.Header + L.XModel.field5_0x8);
            boneNames[m] = new ushort[record.Count];
            for (int b = 0; b < record.Count; ++b) boneNames[m][b] = database.Memory.U16(table + (uint)b * 2);
        }
        entry.Headers = headers; entry.Skeletons = skeletons; entry.Names = names; entry.WideParents = wide;
        entry.AttachRotations = rotations; entry.AttachTranslations = translations;
        entry.ParentTags = parentTags; entry.ParentModels = parentModels;
        entry.Duplicates = T6DObjPose.DuplicateSources(boneNames, parentTags);
        entry.Playback = headers.Select(_ => new T6PlayerPoseSampler.Playback()).ToArray();
        return true;
    }

    // DObjCalcSkel over the retained local poses: the composition of the server's PlayerDObjRawPoses (GDObjHitTrace.cs)
    // for a DObj with no entity controller and no actor tree.
    static T6DObjAnimMat[][] Compose(Entry entry, T6BoneSample[][] locals)
    {
        var skeletons = entry.Skeletons;
        var result = new T6DObjAnimMat[skeletons.Length][];
        var flat = new List<T6DObjAnimMat>(160);
        for (int m = 0; m < skeletons.Length; ++m)
        {
            var local = locals[m];
            result[m] = new T6DObjAnimMat[local.Length];
            for (int b = 0; b < local.Length; ++b)
            {
                T6DObjAnimMat composed;
                int duplicate = entry.Duplicates[m][b], parentBone = skeletons[m].Bones[b].Parent;
                T6BoneSample localBone = local[b];
                if (duplicate >= 0) composed = flat[duplicate];
                else if (parentBone >= 0) composed = T6DObjPose.Child(result[m][parentBone], localBone);
                else if (m == 0 || entry.ParentTags[m] == 0xff) composed = T6DObjPose.Root(localBone);
                else
                {
                    var adjusted = T6DObjPose.AdjustRoot(localBone, entry.AttachRotations[m], entry.AttachTranslations[m]);
                    composed = T6DObjPose.Child(result[entry.ParentModels[m]][entry.ParentTags[m]], adjusted);
                }
                result[m][b] = composed;
                flat.Add(composed);
            }
        }
        return result;
    }
}
