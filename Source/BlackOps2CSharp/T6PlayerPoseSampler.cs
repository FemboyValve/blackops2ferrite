using System.Numerics;
using T6.Content;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

// Shared presentation/collision sampler over the existing retail XAnimParts decoder.
// The full BG_PlayerAngles / BG_RunLerpFrameRate tree, aim controllers and IK are separate parity work.
internal sealed class T6PlayerPoseSampler(XAssetDatabase database, BgWeapons registry)
{
    readonly Dictionary<uint, T6SkeletalModel> models = [];
    readonly Dictionary<(uint Model, uint Parts), T6AnimClip> clips = [];
    public T6SkeletalModel Model(uint header)
    {
        if (!models.TryGetValue(header, out var model))
            models[header] = model = T6SkeletalExtractor.Extract(Zone(), header);
        return model;
    }
    LoadedZone Zone() => database.Zones.FirstOrDefault(z => z.IsLoaded && z.Complete)
        ?? throw new InvalidOperationException("Player pose sampling requires a complete loaded zone.");

    internal sealed class Playback
    {
        public int Legs = -1, Torso = -1, LegsStart, TorsoStart, LastTime = int.MinValue;
        public T6BoneSample[] Pose = [];
        // Retained leaf-local input: DObj melding must not recover these from a
        // normalized model-space pose after duplicate parents have changed.
        public T6BoneSample[] LocalPose = [];
    }

    public string? AnimationName(int animation)
    {
        int index = animation & ~0x400;
        if (index == 0 || !T6AnimScriptFactory.Ready(registry)) return null;
        var data = T6AnimScriptFactory.Data(database, registry);
        return (uint)index < (uint)data.Animations.Count ? data.Animations[index].Name : null;
    }

    /// <summary>The decoded clip an animation number plays on a model (its frame rate, length, looping and notetracks); null for no animation. Cached with the poses.</summary>
    public T6AnimClip? Clip(uint modelHeader, int animation)
    {
        string? name = AnimationName(animation);
        if (name is null) return null;
        var asset = database.Find(XAssetType.XAnimParts, name)
            ?? throw new InvalidDataException($"Player animation '{name}' selected by playeranim.script is not loaded.");
        var key = (modelHeader, asset.Header);
        if (!clips.TryGetValue(key, out var clip)) clips[key] = clip = T6AnimExtractor.Extract(Zone(), asset.Header, Model(modelHeader));
        return clip;
    }

    /// <summary>The animation table entry's flags (animation_s +0x5c, T6AnimEntry.Flags; bit 0x400 = BG_IsKnifeMeleeAnim 0082e660) of an animation number; 0 for none, an unknown number or while the anim script is not ready.</summary>
    public uint AnimationFlags(int animation)
    {
        int index = animation & ~0x400;
        if (index == 0 || !T6AnimScriptFactory.Ready(registry)) return 0;
        var data = T6AnimScriptFactory.Data(database, registry);
        return (uint)index < (uint)data.Animations.Count ? data.Animations[index].Flags : 0;
    }

    public T6BoneSample[] Sample(uint modelHeader, int legs, int torso, int time, Playback playback)
    {
        if (playback.LastTime == time && playback.Legs == legs && playback.Torso == torso) return playback.Pose;
        T6SkeletalModel model = Model(modelHeader);
        if (playback.Legs != legs) { playback.Legs = legs; playback.LegsStart = time; }
        if (playback.Torso != torso) { playback.Torso = torso; playback.TorsoStart = time; }
        var local = BaseLocals(modelHeader);
        Apply(modelHeader, model, AnimationName(legs), Math.Max(0, time - playback.LegsStart) * .001f, local);
        Apply(modelHeader, model, AnimationName(torso), Math.Max(0, time - playback.TorsoStart) * .001f, local);
        var pose = new T6BoneSample[local.Length];
        var raw = new T6DObjAnimMat[local.Length];
        for (int b = 0; b < pose.Length; ++b)
        {
            int parent = model.Bones[b].Parent;
            raw[b] = parent < 0 ? T6DObjPose.Root(local[b]) : T6DObjPose.Child(raw[parent], local[b]);
            // Standalone-model neutral consumers (item placement) retain this
            // result. DObj composition uses LocalPose exclusively, never Pose.
            pose[b] = raw[b].ToNeutral();
        }
        playback.LastTime = time; playback.LocalPose = local; playback.Pose = pose;
        return pose;
    }

    // DObjCalcBaseAnim uses identity/zero roots, raw authored short rotations,
    // and CalcSkelNonRootBones subsequently adds the authored local translation.
    public T6BoneSample[] BaseLocals(uint modelHeader)
    {
        var model = Model(modelHeader);
        var local = new T6BoneSample[model.Bones.Count];
        for (int b = 0; b < local.Length; ++b)
        {
            var bone = model.Bones[b];
            Quaternion rotation = Quaternion.Identity;
            if (b >= model.RootBoneCount)
            {
                uint at = database.Memory.U32(modelHeader + L.XModel.field7_0x10) + (uint)(b - model.RootBoneCount) * 8;
                float scale = BitConverter.UInt32BitsToSingle(0x38000100);
                rotation = new(database.Memory.I16(at) * scale, database.Memory.I16(at + 2) * scale,
                    database.Memory.I16(at + 4) * scale, database.Memory.I16(at + 6) * scale);
            }
            local[b] = new(bone.ArrayTranslation, rotation);
        }
        return local;
    }

    void Apply(uint modelHeader, T6SkeletalModel model, string? name, float seconds, T6BoneSample[] pose)
    {
        if (name is null) return;
        var asset = database.Find(XAssetType.XAnimParts, name)
            ?? throw new InvalidDataException($"Player animation '{name}' selected by playeranim.script is not loaded.");
        var key = (modelHeader, asset.Header);
        if (!clips.TryGetValue(key, out var clip)) clips[key] = clip = T6AnimExtractor.Extract(Zone(), asset.Header, model);
        float frame = seconds * clip.FramesPerSecond;
        int last = clip.FrameCount - 1;
        if (clip.Looping && last > 0) frame %= last;
        else frame = Math.Min(frame, last);
        int a = (int)frame, b = Math.Min(a + 1, last);
        float fraction = frame - a;
        foreach (var track in clip.Tracks)
        {
            var left = track.Samples[a]; var right = track.Samples[b];
            // XAnim leaf rotation interpolation is linear followed by normalization, with shortest-arc continuity.
            Quaternion q = Quaternion.Dot(left.Rotation, right.Rotation) < 0 ? Quaternion.Negate(right.Rotation) : right.Rotation;
            q = Quaternion.Normalize(new(left.Rotation.X + (q.X - left.Rotation.X) * fraction,
                left.Rotation.Y + (q.Y - left.Rotation.Y) * fraction, left.Rotation.Z + (q.Z - left.Rotation.Z) * fraction,
                left.Rotation.W + (q.W - left.Rotation.W) * fraction));
            pose[track.Bone] = new(Vector3.Lerp(left.Translation, right.Translation, fraction), q);
        }
    }
}
