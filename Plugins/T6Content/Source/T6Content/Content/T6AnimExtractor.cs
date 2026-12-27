using System.Numerics;
using T6.Content.Loader;

namespace T6.Content;

// XAnimParts -> per-frame bone-local transforms (Docs/T6ModelAnimScope.md section 3). The decode is the retail leaf
// evaluator XAnimCalcParts<uchar|ushort> / XAnimCalcNonLoopEnd (0x71f6b0 / 0x7202e0 / 0x71d300, reconstructed in
// source_part137.cpp RecoveredXAnim137CalcParts) evaluated at every integer frame of a single full-weight animation,
// composed with the model's parent-relative base arrays as CalcSkelNonRootBones (source_part15.cpp) does.

/// <summary>A bone-local transform at one frame.</summary>
public readonly record struct T6BoneSample(Vector3 Translation, Quaternion Rotation);

/// <summary>The samples of one model bone over a clip's frames.</summary>
public sealed record T6AnimTrack(int Bone, T6BoneSample[] Samples);

/// <summary>A notetrack: XAnimNotifyInfo, <see cref="Time"/> a fraction of the clip (frame = time * numframes).</summary>
public readonly record struct T6AnimNotify(string Name, float Time);

/// <summary>One XAnimParts decoded for one model's skeleton.</summary>
public sealed class T6AnimClip
{
    public required string Name { get; init; }
    public required float FramesPerSecond { get; init; }
    /// <summary>numframes + 1: XAnimParts.numframes is the index of the last frame.</summary>
    public required int FrameCount { get; init; }
    public required bool Looping { get; init; }
    /// <summary>One track per model bone the animation lists (its bone mask), in model bone order.</summary>
    public List<T6AnimTrack> Tracks { get; } = [];
    public List<T6AnimNotify> Notifies { get; } = [];
    /// <summary>XAnimParts.bDelta / bDelta3D (root motion, not published) and bLeftHandGripIK.</summary>
    public bool Delta { get; init; }
    public bool Delta3D { get; init; }
    public bool LeftHandGripIK { get; init; }
    /// <summary>Animated bone names (XAnimParts.names) the model has / does not have.</summary>
    public int MappedBones { get; set; }
    public int UnmappedBones { get; set; }
}

/// <summary>
/// One XAnimParts decoded independently of any skeleton: every animated bone's name and its per-frame rotation
/// (shortest-arc continuous) and animation translation. <see cref="T6AnimExtractor.Bind"/> composes it with a model's
/// skeleton; the decode is the expensive part, so one decode serves every model the animation drives.
/// </summary>
internal sealed class T6DecodedAnim
{
    public required string Name { get; init; }
    public required float FramesPerSecond { get; init; }
    public required int FrameCount { get; init; }
    public required bool Looping { get; init; }
    public bool Delta { get; init; }
    public bool Delta3D { get; init; }
    public bool LeftHandGripIK { get; init; }
    /// <summary>XAnimParts.names, in the animation's bone order.</summary>
    public required string[] BoneNames { get; init; }
    /// <summary>[animation bone][frame].</summary>
    internal required Quaternion[][] Rotations { get; init; }
    /// <summary>[animation bone][frame], before the model's base translation is added.</summary>
    internal required Vector3[][] Translations { get; init; }
    public List<T6AnimNotify> Notifies { get; } = [];

    /// <summary>The managed bytes the decoded samples hold (a cache's charge).</summary>
    public long SampleBytes => (long)BoneNames.Length * FrameCount * (16 + 12) + 256;
}

public static class T6AnimExtractor
{
    // XAnimParts.boneCount[] categories, in the order XAnimCalcParts consumes them.
    const int CategoryIdentityRotation = 0, CategoryQuat2Frames = 1, CategoryQuatFrames = 2, CategoryQuat2Constant = 3,
        CategoryQuatConstant = 4, CategoryTransByteFrames = 5, CategoryTransShortFrames = 6, CategoryTransConstant = 7,
        CategoryTransZero = 8, CategoryTotal = 9;
    // numframes at or above 256 use the 16-bit key tables (XAnimCalcParts<unsigned_short>).
    const int WideFrameCount = 256;
    // Wide key tables of 64 or more keys carry a coarse table in dataShort and the full table in XAnimParts.indices.
    const int CoarseKeyThreshold = 64;
    // Rotations whose squared length is not above this are the identity (CalcSkelNonRootBones delta_min fallback).
    const float DegenerateQuaternion = 1e-12f;

    sealed class BoneAnim
    {
        // Rotation: 0 none (identity), 1 constant, 2 keyed.
        public int RotationKind;
        public Quaternion RotationConstant;
        public int RotationStride; // 2 (yaw only: z, w) or 4 (x, y, z, w) shorts per sample
        public ushort[] RotationKeys = [];
        public short[] RotationSamples = [];
        // Translation: 0 none, 1 constant, 2 keyed.
        public int TranslationKind;
        public Vector3 TranslationConstant;
        public ushort[] TranslationKeys = [];
        public byte[] TranslationBytes = [];
        public ushort[] TranslationShorts = [];
        public Vector3 TranslationMins, TranslationSize;
    }

    /// <summary>Decodes the XAnimParts at <paramref name="parts"/> against a model's skeleton.</summary>
    public static T6AnimClip Extract(LoadedZone zone, uint parts, T6SkeletalModel model) => Bind(Decode(zone, parts), model);

    /// <summary>Decodes the XAnimParts at <paramref name="parts"/>, independently of any skeleton.</summary>
    internal static T6DecodedAnim Decode(LoadedZone zone, uint parts)
    {
        string name = zone.String(zone.U32(parts + L.XAnimParts.name));
        int numFrames = zone.U16(parts + L.XAnimParts.numframes);
        bool wide = numFrames >= WideFrameCount;
        float framesPerSecond = zone.F32(parts + L.XAnimParts.framerate);
        if (!(framesPerSecond > 0) || !float.IsFinite(framesPerSecond))
            throw new InvalidDataException($"XAnimParts {name}: framerate {framesPerSecond}");

        int[] counts = new int[CategoryTotal + 1];
        for (int i = 0; i <= CategoryTotal; ++i)
            counts[i] = zone.U8(parts + L.XAnimParts.boneCount + (uint)i);
        int animBones = counts[CategoryTotal];
        uint names = zone.U32(parts + L.XAnimParts.names);
        if (animBones != 0 && names == 0)
            throw new InvalidDataException($"XAnimParts {name}: {animBones} bones but no name list");

        var anim = new BoneAnim[animBones];
        var boneNames = new string[animBones];
        for (int i = 0; i < animBones; ++i)
        {
            anim[i] = new BoneAnim();
            boneNames[i] = zone.ScriptString(zone.U16(names + (uint)i * 2));
        }

        uint dataByte = zone.U32(parts + L.XAnimParts.dataByte);
        uint dataShort = zone.U32(parts + L.XAnimParts.dataShort);
        uint dataFloat = zone.U32(parts + L.XAnimParts.dataInt);
        uint randomShort = zone.U32(parts + L.XAnimParts.randomDataShort);
        uint randomByte = zone.U32(parts + L.XAnimParts.randomDataByte);
        uint external = zone.U32(parts + L.XAnimParts.indices);

        // Reads one key table (the frame index of each key), advancing the streams as XAnimCalcParts' readKey does.
        ushort[] ReadKeys(int size)
        {
            var keys = new ushort[size + 1];
            if (!wide)
            {
                for (int k = 0; k <= size; ++k)
                    keys[k] = zone.U8(dataByte + (uint)k);
                dataByte += (uint)size + 1;
            }
            else if (size < CoarseKeyThreshold)
            {
                for (int k = 0; k <= size; ++k)
                    keys[k] = zone.U16(dataShort + (uint)k * 2);
                dataShort += ((uint)size + 1) * 2;
            }
            else
            {
                uint coarse = (uint)((size - 1) >> 8) + 1;
                dataShort += (coarse + 1) * 2;
                for (int k = 0; k <= size; ++k)
                    keys[k] = zone.U16(external + (uint)k * 2);
                external += ((uint)size + 1) * 2;
            }
            return keys;
        }

        int animPart = 0;
        animPart += counts[CategoryIdentityRotation];
        for (int category = CategoryQuat2Frames; category <= CategoryQuatFrames; ++category)
        {
            int stride = category == CategoryQuatFrames ? 4 : 2;
            for (int i = 0; i < counts[category]; ++i, ++animPart)
            {
                var bone = anim[animPart];
                int size = zone.U16(dataShort);
                dataShort += 2;
                var keys = ReadKeys(size);
                var samples = new short[(size + 1) * stride];
                for (int s = 0; s < samples.Length; ++s)
                    samples[s] = zone.I16(randomShort + (uint)s * 2);
                randomShort += (uint)samples.Length * 2;
                bone.RotationKind = 2;
                bone.RotationStride = stride;
                bone.RotationKeys = keys;
                bone.RotationSamples = samples;
            }
        }
        for (int category = CategoryQuat2Constant; category <= CategoryQuatConstant; ++category)
        {
            int stride = category == CategoryQuatConstant ? 4 : 2;
            for (int i = 0; i < counts[category]; ++i, ++animPart)
            {
                var bone = anim[animPart];
                bone.RotationKind = 1;
                bone.RotationConstant = Quat(zone, dataShort, stride);
                dataShort += (uint)stride * 2;
            }
        }
        for (int category = CategoryTransByteFrames; category <= CategoryTransShortFrames; ++category)
        {
            for (int i = 0; i < counts[category]; ++i)
            {
                var bone = anim[zone.U8(dataByte++)];
                int size = zone.U16(dataShort);
                dataShort += 2;
                var keys = ReadKeys(size);
                bone.TranslationKind = 2;
                bone.TranslationKeys = keys;
                int values = (size + 1) * 3;
                if (category == CategoryTransByteFrames)
                {
                    bone.TranslationBytes = new byte[values];
                    for (int s = 0; s < values; ++s)
                        bone.TranslationBytes[s] = zone.U8(randomByte + (uint)s);
                    randomByte += (uint)values;
                }
                else
                {
                    bone.TranslationShorts = new ushort[values];
                    for (int s = 0; s < values; ++s)
                        bone.TranslationShorts[s] = zone.U16(randomShort + (uint)s * 2);
                    randomShort += (uint)values * 2;
                }
                // dataFloat: mins.xyz then size.xyz (the byte / ushort scale to 0..1 is already in size).
                bone.TranslationMins = new Vector3(zone.F32(dataFloat), zone.F32(dataFloat + 4), zone.F32(dataFloat + 8));
                bone.TranslationSize = new Vector3(zone.F32(dataFloat + 12), zone.F32(dataFloat + 16), zone.F32(dataFloat + 20));
                dataFloat += 24;
            }
        }
        for (int i = 0; i < counts[CategoryTransConstant]; ++i)
        {
            var bone = anim[zone.U8(dataByte++)];
            bone.TranslationKind = 1;
            bone.TranslationConstant = new Vector3(zone.F32(dataFloat), zone.F32(dataFloat + 4), zone.F32(dataFloat + 8));
            dataFloat += 12;
        }
        // Category 8 (zero translation) only marks the bone as animated; it has no data.
        dataByte += (uint)counts[CategoryTransZero];

        // Every animated bone's samples. The rotation is the animation's absolute local rotation, made shortest-arc
        // continuous (the engine interpolates between frames along it); the translation is the animation's, which
        // Bind adds to the model's base translation (CalcSkelNonRootBones).
        int frameCount = numFrames + 1;
        var rotations = new Quaternion[animBones][];
        var translations = new Vector3[animBones][];
        for (int i = 0; i < animBones; ++i)
        {
            var rotation = new Quaternion[frameCount];
            var translation = new Vector3[frameCount];
            for (int f = 0; f < frameCount; ++f)
            {
                rotation[f] = Rotation(anim[i], f, numFrames);
                translation[f] = Translation(anim[i], f, numFrames);
            }
            for (int f = 1; f < frameCount; ++f)
            {
                if (Quaternion.Dot(rotation[f], rotation[f - 1]) < 0)
                    rotation[f] = Quaternion.Negate(rotation[f]);
            }
            rotations[i] = rotation;
            translations[i] = translation;
        }

        var decoded = new T6DecodedAnim
        {
            Name = name,
            FramesPerSecond = framesPerSecond,
            FrameCount = frameCount,
            Looping = zone.U8(parts + L.XAnimParts.bLoop) != 0,
            Delta = zone.U8(parts + L.XAnimParts.bDelta) != 0,
            Delta3D = zone.U8(parts + L.XAnimParts.bDelta3D) != 0,
            LeftHandGripIK = zone.U8(parts + L.XAnimParts.bLeftHandGripIK) != 0,
            BoneNames = boneNames,
            Rotations = rotations,
            Translations = translations,
        };
        uint notify = zone.U32(parts + L.XAnimParts.notify);
        int notifyCount = zone.U8(parts + L.XAnimParts.notifyCount);
        for (int i = 0; i < notifyCount; ++i)
        {
            uint info = notify + (uint)i * L.XAnimNotifyInfo.Size;
            decoded.Notifies.Add(new T6AnimNotify(zone.ScriptString(zone.U16(info + L.XAnimNotifyInfo.name)),
                zone.F32(info + L.XAnimNotifyInfo.time)));
        }
        return decoded;
    }

    /// <summary>
    /// Composes a decoded animation with a model's skeleton. XAnimGetAnimMap: each animated bone name resolves to the
    /// model's first bone of that name, and the last animated bone naming a model bone drives it. A bone the animation
    /// does not list is not driven by it: retail blends animations per bone (a partial animation leaves the others to
    /// the rest of the tree), so the clip carries no track for it, and the track set is the clip's bone mask.
    /// </summary>
    internal static T6AnimClip Bind(T6DecodedAnim anim, T6SkeletalModel model)
    {
        var clip = new T6AnimClip
        {
            Name = anim.Name,
            FramesPerSecond = anim.FramesPerSecond,
            FrameCount = anim.FrameCount,
            Looping = anim.Looping,
            Delta = anim.Delta,
            Delta3D = anim.Delta3D,
            LeftHandGripIK = anim.LeftHandGripIK,
        };
        var byName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int b = 0; b < model.Bones.Count; ++b)
            byName.TryAdd(model.Bones[b].Name, b);
        var perModel = new int[model.Bones.Count];
        Array.Fill(perModel, -1);
        for (int i = 0; i < anim.BoneNames.Length; ++i)
        {
            if (byName.TryGetValue(anim.BoneNames[i], out int modelBone))
            {
                perModel[modelBone] = i;
                ++clip.MappedBones;
            }
            else
            {
                ++clip.UnmappedBones;
            }
        }
        for (int b = 0; b < model.Bones.Count; ++b)
        {
            int driver = perModel[b];
            if (driver < 0)
                continue;
            var bone = model.Bones[b];
            bool root = bone.Parent < 0;
            Quaternion[] rotation = anim.Rotations[driver];
            Vector3[] translation = anim.Translations[driver];
            var samples = new T6BoneSample[clip.FrameCount];
            // CalcSkelNonRootBones: the parent-relative translation is the model's array value plus the animation's
            // (a root has none).
            for (int f = 0; f < clip.FrameCount; ++f)
                samples[f] = new T6BoneSample((root ? Vector3.Zero : bone.ArrayTranslation) + translation[f], rotation[f]);
            clip.Tracks.Add(new T6AnimTrack(b, samples));
        }
        clip.Notifies.AddRange(anim.Notifies);
        return clip;
    }

    static Quaternion Quat(LoadedZone zone, uint at, int stride)
    {
        float k = T6SkeletalExtractor.QuatScale;
        return stride == 4
            ? new Quaternion(zone.I16(at) * k, zone.I16(at + 2) * k, zone.I16(at + 4) * k, zone.I16(at + 6) * k)
            : new Quaternion(0, 0, zone.I16(at) * k, zone.I16(at + 2) * k);
    }

    // The key interval of an integer frame: the k with keys[k] <= frame < keys[k+1] and the fraction inside it;
    // the last frame is the last key (XAnimCalcNonLoopEnd).
    static (int Key, float Fraction) Interval(ushort[] keys, int frame, int numFrames)
    {
        int size = keys.Length - 1;
        if (size == 0 || frame >= numFrames)
            return (size, 0f);
        int lo = 0, hi = size - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) >> 1;
            if (keys[mid] <= frame) lo = mid; else hi = mid - 1;
        }
        return (lo, (frame - (float)keys[lo]) / (keys[lo + 1] - keys[lo]));
    }

    static Quaternion Rotation(BoneAnim bone, int frame, int numFrames)
    {
        Quaternion q;
        switch (bone.RotationKind)
        {
            case 1:
                q = bone.RotationConstant;
                break;
            case 2:
            {
                var (key, fraction) = Interval(bone.RotationKeys, frame, numFrames);
                int stride = bone.RotationStride;
                float k = T6SkeletalExtractor.QuatScale;
                Quaternion At(int index)
                {
                    int s = index * stride;
                    return stride == 4
                        ? new Quaternion(bone.RotationSamples[s] * k, bone.RotationSamples[s + 1] * k, bone.RotationSamples[s + 2] * k, bone.RotationSamples[s + 3] * k)
                        : new Quaternion(0, 0, bone.RotationSamples[s] * k, bone.RotationSamples[s + 1] * k);
                }
                Quaternion from = At(key);
                if (key + 1 >= bone.RotationKeys.Length || frame >= numFrames)
                {
                    q = from;
                    break;
                }
                Quaternion to = At(key + 1);
                q = new Quaternion((to.X - from.X) * fraction + from.X, (to.Y - from.Y) * fraction + from.Y,
                    (to.Z - from.Z) * fraction + from.Z, (to.W - from.W) * fraction + from.W);
                break;
            }
            default:
                return Quaternion.Identity;
        }
        float lengthSquared = q.X * q.X + q.Y * q.Y + q.Z * q.Z + q.W * q.W;
        return lengthSquared <= DegenerateQuaternion ? Quaternion.Identity : Quaternion.Normalize(q);
    }

    static Vector3 Translation(BoneAnim bone, int frame, int numFrames)
    {
        switch (bone.TranslationKind)
        {
            case 1:
                return bone.TranslationConstant;
            case 2:
            {
                var (key, fraction) = Interval(bone.TranslationKeys, frame, numFrames);
                Vector3 At(int index) => bone.TranslationBytes.Length != 0
                    ? new Vector3(bone.TranslationBytes[index * 3], bone.TranslationBytes[index * 3 + 1], bone.TranslationBytes[index * 3 + 2])
                    : new Vector3(bone.TranslationShorts[index * 3], bone.TranslationShorts[index * 3 + 1], bone.TranslationShorts[index * 3 + 2]);
                Vector3 value = At(key);
                if (key + 1 < bone.TranslationKeys.Length && frame < numFrames)
                {
                    Vector3 to = At(key + 1);
                    value = new Vector3((to.X - value.X) * fraction + value.X, (to.Y - value.Y) * fraction + value.Y,
                        (to.Z - value.Z) * fraction + value.Z);
                }
                return value * bone.TranslationSize + bone.TranslationMins;
            }
            default:
                return Vector3.Zero;
        }
    }
}
