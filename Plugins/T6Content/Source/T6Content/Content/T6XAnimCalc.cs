namespace T6.Content;

// ============================================================================
// XAnimCalc: the pose of an XAnim tree as DObjAnimMat locals (retail xanim_calc.obj and the calc helpers of xanim.obj).
// A leaf accumulates its XAnimParts channels, weighted, into a rotTrans array (XAnimCalcLeafInternal ->
// XAnimCalcParts<uchar|ushort> / XAnimCalcNonLoopEnd); a blend node blends its weighted children (the first into the
// destination, the others added, then normalised / scaled), and applies its additive children on top
// (XAnimApplyAdditives). DObjCalcAnim runs the tree's root and gives every bone no animation touched its model pose.
//
// A DObjAnimMat is 8 floats: quat x, y, z, w, trans x, y, z, transWeight. The quaternion is NOT normalised here: the
// skeleton builder (DObjCalcSkel) scales by 2 / |q|^2. The arrays below are flat float arrays, 8 per bone.
//
// Authorities: dedicated server XAnimCalc 0071eb90, XAnimCalcLeafInternal 0071dd40, XAnimCalcParts<uchar> 0071f6b0 /
// <ushort> 007202e0, XAnimCalcNonLoopEnd 0071d300, XAnim_GetTimeIndex 0071f490 / 0071f5a0, XAnimClearRotTransArray
// 0071d280, XAnimMadRotTransArray 0071e720, XAnimScaleRotTransArray 0071de00, XAnimNormalizeRotScaleTransArray 0071e140,
// XAnimApplyAdditives 0071e910, DObjCalcAnim 0071eef0; the client's are t6mp 008e3ae0, 008e3a20, 008e1f80, 008e2bb0,
// 008e07e0, 008dfd60 / 008dfe70, 008e0760, 008e1b40, 008e1220, 008e1560, 008e1d30 (Tests/XAnimOracle/calc_oracle.py runs
// them).
// ============================================================================

/// <summary>
/// The packed channels of an XAnimParts as XAnimCalc reads them: the bone counts and the data streams (dataByte,
/// dataShort, dataInt read as floats, randomDataShort, randomDataByte) plus the external frame indices. The frame count is
/// T6XAnimParts.NumFrames.
/// </summary>
internal interface IT6XAnimPartsData
{
    /// <summary>XAnimParts.boneCount[10]: the bones of each channel category; [9] is the total.</summary>
    ReadOnlySpan<byte> BoneCount { get; }
    ReadOnlySpan<byte> DataByte { get; }
    ReadOnlySpan<ushort> DataShort { get; }
    /// <summary>XAnimParts.dataInt, which holds floats (translation mins / sizes and constants).</summary>
    ReadOnlySpan<float> DataFloat { get; }
    ReadOnlySpan<short> RandomDataShort { get; }
    ReadOnlySpan<byte> RandomDataByte { get; }
    /// <summary>XAnimParts.indices as ushorts: the full key tables of the wide (numframes >= 0x100) channels with 64 keys or more.</summary>
    ReadOnlySpan<ushort> Indices { get; }
}

/// <summary>XAnimCalcAnimInfo (0x7830): 960 scratch DObjAnimMats, the two part-bit sets and the left-hand IK flag.</summary>
internal sealed class T6XAnimCalcAnimInfo
{
    public const int ScratchMats = 0x3c0;
    public readonly float[] RotTransArray = new float[ScratchMats * 8];
    public readonly uint[] AnimPartBits = new uint[5];
    public readonly uint[] IgnorePartBits = new uint[5];
    public bool LeftHandGripIKActive;

    public bool Ignored(int bone) => (IgnorePartBits[bone >> 5] & (0x80000000u >> (bone & 0x1f))) != 0;
}

/// <summary>What DObjCalcAnim reads of an XModel: its bone counts and the local rotations of its non-root bones.</summary>
internal sealed class T6XAnimModel
{
    public int NumBones;
    public int NumRootBones;
    /// <summary>XModel.quats: 4 shorts per non-root bone.</summary>
    public short[] LocalQuats = [];
}

internal static partial class T6XAnimCalc
{
    const int Mat = 8, QuatX = 0, QuatY = 1, QuatZ = 2, QuatW = 3, TransX = 4, TransY = 5, TransZ = 6, TransWeight = 7;
    // 1 / 32767 as the client spells it (0x38000100).
    static readonly float ShortToUnit = BitConverter.UInt32BitsToSingle(0x38000100);

    // ===== XAnimClearRotTransArray (0071d280; t6mp 008e0760) =====
    static void ClearRotTransArray(int numBones, float[] array, int at, T6XAnimCalcAnimInfo info)
    {
        for (int bone = 0; bone < numBones; ++bone)
            if (!info.Ignored(bone))
                Array.Clear(array, at + bone * Mat, Mat);
    }

    // The fast inverse square root both array normalisers use: the float's bits through an integer shift.
    static float FastInverseNorm(float norm, float weightScale)
    {
        float guess = BitConverter.Int32BitsToSingle(0x5f3759df - (BitConverter.SingleToInt32Bits(norm) >> 1));
        return (1.5f - norm * 0.5f * guess * guess) * guess * weightScale;
    }

    // ===== XAnimMadRotTransArray (0071e720; t6mp 008e1b40) =====
    // total += normalise(rotTrans) * weightScale, the quaternion flipped onto total's hemisphere first.
    static void MadRotTransArray(int numBones, T6XAnimCalcAnimInfo info, float weightScale, float[] rotTrans, int from, float[] total, int to)
    {
        for (int bone = 0; bone < numBones; ++bone)
        {
            if (info.Ignored(bone))
                continue;
            int s = from + bone * Mat, d = to + bone * Mat;
            float x = rotTrans[s + QuatX], y = rotTrans[s + QuatY], z = rotTrans[s + QuatZ], w = rotTrans[s + QuatW];
            float fx = x, fy = y, fz = z, fw = w;
            if (total[d + QuatX] * x + total[d + QuatY] * y + z * total[d + QuatZ] + w * total[d + QuatW] < 0.0f)
            {
                fx = -x;
                fy = -y;
                fz = -z;
                fw = -w;
            }
            float norm = y * y + x * x + z * z + w * w;
            if (norm != 0.0f)
            {
                float scale = FastInverseNorm(norm, weightScale);
                total[d + QuatX] = fx * scale + total[d + QuatX];
                total[d + QuatY] = fy * scale + total[d + QuatY];
                total[d + QuatZ] = fz * scale + total[d + QuatZ];
                total[d + QuatW] = fw * scale + total[d + QuatW];
            }
            if (rotTrans[s + TransWeight] != 0.0f)
            {
                float scale = weightScale / rotTrans[s + TransWeight];
                total[d + TransX] = rotTrans[s + TransX] * scale + total[d + TransX];
                total[d + TransY] = rotTrans[s + TransY] * scale + total[d + TransY];
                total[d + TransZ] = rotTrans[s + TransZ] * scale + total[d + TransZ];
                total[d + TransWeight] = weightScale + total[d + TransWeight];
            }
        }
    }

    // ===== XAnimScaleRotTransArray (0071de00; t6mp 008e1220) =====
    // Every float but transWeight divided by transWeight (where it is non-zero).
    static void ScaleRotTransArray(int numBones, T6XAnimCalcAnimInfo info, float[] array, int at)
    {
        for (int bone = 0; bone < numBones; ++bone)
        {
            int m = at + bone * Mat;
            if (info.Ignored(bone) || array[m + TransWeight] == 0.0f)
                continue;
            float scale = 1.0f / array[m + TransWeight];
            for (int i = 0; i < TransWeight; ++i)
                array[m + i] = array[m + i] * scale;
        }
    }

    // ===== XAnimNormalizeRotScaleTransArray (0071e140; t6mp 008e1560) =====
    static void NormalizeRotScaleTransArray(int numBones, T6XAnimCalcAnimInfo info, float weightScale, float[] array, int at)
    {
        for (int bone = 0; bone < numBones; ++bone)
        {
            if (info.Ignored(bone))
                continue;
            int m = at + bone * Mat;
            float x = array[m + QuatX], y = array[m + QuatY], z = array[m + QuatZ], w = array[m + QuatW];
            float norm = x * x + y * y + z * z + w * w;
            if (norm != 0.0f)
            {
                float scale = FastInverseNorm(norm, weightScale);
                array[m + QuatX] = scale * x;
                array[m + QuatY] = scale * y;
                array[m + QuatZ] = scale * z;
                array[m + QuatW] = scale * w;
            }
            if (array[m + TransWeight] != 0.0f)
            {
                float scale = weightScale / array[m + TransWeight];
                array[m + TransX] = array[m + TransX] * scale;
                array[m + TransY] = array[m + TransY] * scale;
                array[m + TransZ] = array[m + TransZ] * scale;
                array[m + TransWeight] = weightScale;
            }
        }
    }

    // ===== XAnimApplyAdditives (0071e910; t6mp 008e1d30) =====
    // The additive quaternion is normalised, pulled toward identity by (1 - |q| * weight) and multiplied onto the
    // base; the additive translation is added, weighted.
    static void ApplyAdditives(float[] rotTransArray, int to, float[] additiveArray, int from, float weight, int boneCount, T6XAnimCalcAnimInfo info)
    {
        for (int bone = 0; bone < boneCount; ++bone)
        {
            if (info.Ignored(bone))
                continue;
            int a = from + bone * Mat, d = to + bone * Mat;
            float ax = additiveArray[a + QuatX];
            float norm = ax * ax + additiveArray[a + QuatY] * additiveArray[a + QuatY] + additiveArray[a + QuatZ] * additiveArray[a + QuatZ] +
                additiveArray[a + QuatW] * additiveArray[a + QuatW];
            if (norm != 0.0f)
            {
                float length = MathF.Sqrt(norm);
                float inverse = 1.0f / length;
                float amount = length * weight;
                additiveArray[a + QuatX] = ax * inverse;
                additiveArray[a + QuatY] = additiveArray[a + QuatY] * inverse;
                additiveArray[a + QuatZ] = additiveArray[a + QuatZ] * inverse;
                additiveArray[a + QuatW] = additiveArray[a + QuatW] * inverse;
                additiveArray[a + QuatX] = additiveArray[a + QuatX] * amount;
                additiveArray[a + QuatY] = additiveArray[a + QuatY] * amount;
                additiveArray[a + QuatZ] = additiveArray[a + QuatZ] * amount;
                float qw = additiveArray[a + QuatW] * amount + (1.0f - amount);
                additiveArray[a + QuatW] = qw;
                float qx = additiveArray[a + QuatX], qy = additiveArray[a + QuatY], qz = additiveArray[a + QuatZ];
                float bx = rotTransArray[d + QuatX], by = rotTransArray[d + QuatY], bz = rotTransArray[d + QuatZ], bw = rotTransArray[d + QuatW];
                rotTransArray[d + QuatX] = (qx * bw + bx * qw + qz * by) - bz * qy;
                rotTransArray[d + QuatY] = (bw * qy - bx * qz) + by * qw + bz * qx;
                rotTransArray[d + QuatZ] = ((bx * qy + bw * qz) - qx * by) + bz * qw;
                rotTransArray[d + QuatW] = ((bw * qw - bx * qx) - qy * by) - bz * qz;
            }
            rotTransArray[d + TransX] = additiveArray[a + TransX] * weight + rotTransArray[d + TransX];
            rotTransArray[d + TransY] = additiveArray[a + TransY] * weight + rotTransArray[d + TransY];
            rotTransArray[d + TransZ] = additiveArray[a + TransZ] * weight + rotTransArray[d + TransZ];
        }
    }

    // XAnimTime: the time, the frame as a float and its truncation.
    struct AnimTime
    {
        public float Time;
        public float FrameFrac;
        public int FrameIndex;
    }

    // ===== XAnim_GetTimeIndex<uchar> (0071f490; t6mp 008dfd60) / <ushort> (0071f5a0; t6mp 008dfe70) =====
    // The key whose frame range holds the frame: a search that starts at tableSize * time (x87, truncated) and walks
    // toward the frame, halving its step.
    static void GetTimeIndex<T>(in AnimTime animTime, ReadOnlySpan<T> indices, int tableSize, out int keyFrameIndex, out float keyFrameLerpFrac)
        where T : unmanaged, System.Numerics.IBinaryInteger<T>
    {
        uint key = unchecked((uint)(long)Math.Truncate((double)tableSize * (double)animTime.Time));
        uint frame = (uint)animTime.FrameIndex;
        uint result;
        if (frame < uint.CreateTruncating(indices[(int)key]))
        {
            uint low = 0;
            while (true)
            {
                uint high = key - 1;
                key = (high + low) >> 1;
                result = high;
                if (uint.CreateTruncating(indices[(int)high]) <= frame)
                    break;
                if (frame < uint.CreateTruncating(indices[(int)key]))
                    continue;
                uint mid = key;
                low = mid + 1;
                result = mid;
                key = high;
                if (uint.CreateTruncating(indices[(int)mid + 1]) <= frame)
                    continue;
                break;
            }
        }
        else
        {
            result = key;
            if (uint.CreateTruncating(indices[(int)key + 1]) <= frame)
            {
                uint low = key + 1;
                uint size = (uint)tableSize;
                while (true)
                {
                    uint high = size;
                    uint next = low + 1;
                    uint mid = (high + next) >> 1;
                    result = low;
                    if (frame < uint.CreateTruncating(indices[(int)next]))
                        break;
                    size = mid;
                    low = next;
                    if (frame < uint.CreateTruncating(indices[(int)mid]))
                        continue;
                    result = mid;
                    size = high;
                    low = mid + 1;
                    if (uint.CreateTruncating(indices[(int)mid + 1]) <= frame)
                        continue;
                    break;
                }
            }
        }
        uint first = uint.CreateTruncating(indices[(int)result]), second = uint.CreateTruncating(indices[(int)result + 1]);
        keyFrameLerpFrac = (animTime.FrameFrac - (float)first) / (float)(int)(second - first);
        keyFrameIndex = (int)result;
    }

    // dot = (p.y + p.w) + (p.x + p.z) of the componentwise products; a negative dot flips the frame (0 - frame);
    // then quat += frame * weight.
    static void AccumulateQuat(float[] array, int m, float fx, float fy, float fz, float fw, float weight)
    {
        float cx = array[m + QuatX], cy = array[m + QuatY], cz = array[m + QuatZ], cw = array[m + QuatW];
        float px = cx * fx, py = cy * fy, pz = cz * fz, pw = cw * fw;
        if ((py + pw) + (px + pz) < 0.0f)
        {
            fx = 0.0f - fx;
            fy = 0.0f - fy;
            fz = 0.0f - fz;
            fw = 0.0f - fw;
        }
        array[m + QuatX] = fx * weight + cx;
        array[m + QuatY] = fy * weight + cy;
        array[m + QuatZ] = fz * weight + cz;
        array[m + QuatW] = fw * weight + cw;
    }

    // trans += frame * weight over four lanes: the fourth is transWeight, whose frame lane is 1 (the interpolating
    // paths select it; the end-frame path masks it to 0 and adds the weight separately, the same sum).
    static void AccumulateTrans(float[] array, int m, float x, float y, float z, float w, float weight)
    {
        array[m + TransX] = x * weight + array[m + TransX];
        array[m + TransY] = y * weight + array[m + TransY];
        array[m + TransZ] = z * weight + array[m + TransZ];
        array[m + TransWeight] = w * weight + array[m + TransWeight];
    }

    // ===== XAnimCalcParts<uchar> (0071f6b0; t6mp 008e1f80), XAnimCalcParts<ushort> (007202e0; t6mp 008e2bb0) and
    // XAnimCalcNonLoopEnd (0071d300; t6mp 008e07e0, `endFrame`: the last key of every channel, no interpolation) =====
    // The nine channel categories in stream order: bones without rotation, keyed 2-component (z, w) and 4-component
    // quaternions, constant ones, keyed byte and ushort translations (mins + size * sample), constant translations,
    // bones without translation. Categories 5..8 name their bone through a byte of dataByte.
    static void CalcParts(T6XAnimParts parts, ReadOnlySpan<byte> animToModel, float time, float weightScale, float[] array, int at,
        T6XAnimCalcAnimInfo info, bool endFrame, uint jumpcut)
    {
        IT6XAnimPartsData data = parts.Data ?? throw new T6XAnimError($"XAnimCalc: '{parts.Name}' has no channel data");
        bool wide = parts.NumFrames > 0xff;
        ReadOnlySpan<byte> boneCount = data.BoneCount;
        int dataByte = 0, dataShort = 0, dataFloat = 0, randomShort = 0, randomByte = 0, external = 0;
        var animTime = default(AnimTime);
        int animPart = 0;
        for (int i = 0; i < boneCount[0]; ++i, ++animPart)
        {
            int bone = animToModel[animPart];
            if (!info.Ignored(bone))
                array[at + bone * Mat + QuatW] = array[at + bone * Mat + QuatW] + weightScale;
        }
        if (!endFrame)
        {
            animTime.Time = time;
            animTime.FrameFrac = (float)parts.NumFrames * time;
            animTime.FrameIndex = (int)animTime.FrameFrac;
            foreach (T6XAnimNotifyInfo notify in parts.Notify)
            {
                if (notify.Name == jumpcut && (int)(notify.Time * (float)parts.NumFrames) - 1 == animTime.FrameIndex)
                {
                    animTime.FrameFrac = (float)animTime.FrameIndex;
                    break;
                }
            }
        }

        // Advances the key-table streams of one keyed channel and, when the bone is wanted, finds its key.
        void ReadKey(int size, bool calculate, out int key, out float fraction)
        {
            IT6XAnimPartsData d = data;
            key = 0;
            fraction = 0.0f;
            if (wide)
            {
                int table = dataShort;
                if (size < 64)
                {
                    dataShort += size + 1;
                    if (calculate && !endFrame)
                        GetTimeIndex(animTime, d.DataShort[table..], size, out key, out fraction);
                }
                else
                {
                    int coarseSize = ((size - 1) >> 8) + 1;
                    dataShort += coarseSize + 1;
                    if (!endFrame)
                    {
                        if (calculate)
                        {
                            // The client hands &animTime.time as the coarse lookup's fraction output: the time later
                            // lookups seed from is that fraction from here on.
                            GetTimeIndex(animTime, d.DataShort[table..], coarseSize, out int coarseKey, out float scratch);
                            animTime.Time = scratch;
                            int firstKey = coarseKey * 256;
                            int remaining = size - firstKey;
                            if (remaining > 256)
                                remaining = 256;
                            GetTimeIndex(animTime, d.Indices[(external + firstKey)..], remaining, out key, out fraction);
                            key += firstKey;
                        }
                        external += size + 1;
                    }
                }
            }
            else
            {
                int table = dataByte;
                dataByte += size + 1;
                if (calculate && !endFrame)
                    GetTimeIndex(animTime, d.DataByte[table..], size, out key, out fraction);
            }
            if (endFrame)
                key = size;
        }

        for (int category = 1; category <= 2; ++category)
        {
            bool full = category == 2;
            int stride = full ? 4 : 2;
            for (int i = 0; i < boneCount[category]; ++i, ++animPart)
            {
                int bone = animToModel[animPart];
                int size = data.DataShort[dataShort++];
                bool calculate = !info.Ignored(bone);
                ReadKey(size, calculate, out int key, out float fraction);
                if (calculate)
                {
                    ReadOnlySpan<short> sample = data.RandomDataShort.Slice(randomShort + key * stride, endFrame ? stride : stride * 2);
                    float x = 0.0f, y = 0.0f, z, w;
                    if (full)
                    {
                        x = (float)sample[0] * ShortToUnit;
                        y = (float)sample[1] * ShortToUnit;
                        z = (float)sample[2] * ShortToUnit;
                        w = (float)sample[3] * ShortToUnit;
                    }
                    else
                    {
                        z = (float)sample[0] * ShortToUnit;
                        w = (float)sample[1] * ShortToUnit;
                    }
                    if (!endFrame)
                    {
                        if (full)
                        {
                            x = ((float)sample[4] * ShortToUnit - x) * fraction + x;
                            y = ((float)sample[5] * ShortToUnit - y) * fraction + y;
                            z = ((float)sample[6] * ShortToUnit - z) * fraction + z;
                            w = ((float)sample[7] * ShortToUnit - w) * fraction + w;
                        }
                        else
                        {
                            // The absent x and y lanes are (0 - 0) * fraction + 0.
                            x = (0.0f - x) * fraction + x;
                            y = (0.0f - y) * fraction + y;
                            z = ((float)sample[2] * ShortToUnit - z) * fraction + z;
                            w = ((float)sample[3] * ShortToUnit - w) * fraction + w;
                        }
                    }
                    AccumulateQuat(array, at + bone * Mat, x, y, z, w, weightScale);
                }
                randomShort += (size + 1) * stride;
            }
        }
        for (int category = 3; category <= 4; ++category)
        {
            bool full = category == 4;
            int stride = full ? 4 : 2;
            for (int i = 0; i < boneCount[category]; ++i, ++animPart)
            {
                int bone = animToModel[animPart];
                if (!info.Ignored(bone))
                {
                    ReadOnlySpan<ushort> sample = data.DataShort.Slice(dataShort, stride);
                    if (full)
                        AccumulateQuat(array, at + bone * Mat, (float)(short)sample[0] * ShortToUnit, (float)(short)sample[1] * ShortToUnit,
                            (float)(short)sample[2] * ShortToUnit, (float)(short)sample[3] * ShortToUnit, weightScale);
                    else
                        AccumulateQuat(array, at + bone * Mat, 0.0f * ShortToUnit, 0.0f * ShortToUnit, (float)(short)sample[0] * ShortToUnit,
                            (float)(short)sample[1] * ShortToUnit, weightScale);
                }
                dataShort += stride;
            }
        }
        for (int category = 5; category <= 6; ++category)
        {
            for (int i = 0; i < boneCount[category]; ++i)
            {
                int bone = animToModel[data.DataByte[dataByte++]];
                int size = data.DataShort[dataShort++];
                bool calculate = !info.Ignored(bone);
                ReadKey(size, calculate, out int key, out float fraction);
                if (calculate)
                {
                    // The fourth lane: the decoded sample's is 0, interpolated like the others, times a zero scale, plus 1.
                    float x, y, z, lane = endFrame ? 1.0f : ((0.0f - 0.0f) * fraction + 0.0f) * 0.0f + 1.0f;
                    if (category == 5)
                    {
                        ReadOnlySpan<byte> sample = data.RandomDataByte.Slice(randomByte + key * 3, endFrame ? 3 : 6);
                        x = sample[0];
                        y = sample[1];
                        z = sample[2];
                        if (!endFrame)
                        {
                            x = ((float)sample[3] - x) * fraction + x;
                            y = ((float)sample[4] - y) * fraction + y;
                            z = ((float)sample[5] - z) * fraction + z;
                        }
                    }
                    else
                    {
                        ReadOnlySpan<short> sample = data.RandomDataShort.Slice(randomShort + key * 3, endFrame ? 3 : 6);
                        x = (ushort)sample[0];
                        y = (ushort)sample[1];
                        z = (ushort)sample[2];
                        if (!endFrame)
                        {
                            x = ((float)(ushort)sample[3] - x) * fraction + x;
                            y = ((float)(ushort)sample[4] - y) * fraction + y;
                            z = ((float)(ushort)sample[5] - z) * fraction + z;
                        }
                    }
                    ReadOnlySpan<float> bounds = data.DataFloat.Slice(dataFloat, 6);
                    AccumulateTrans(array, at + bone * Mat, x * bounds[3] + bounds[0], y * bounds[4] + bounds[1], z * bounds[5] + bounds[2], lane, weightScale);
                }
                dataFloat += 6;
                if (category == 5)
                    randomByte += (size + 1) * 3;
                else
                    randomShort += (size + 1) * 3;
            }
        }
        for (int i = 0; i < boneCount[7]; ++i)
        {
            int bone = animToModel[data.DataByte[dataByte++]];
            if (!info.Ignored(bone))
            {
                ReadOnlySpan<float> constant = data.DataFloat.Slice(dataFloat, 3);
                AccumulateTrans(array, at + bone * Mat, constant[0], constant[1], constant[2], 1.0f, weightScale);
            }
            dataFloat += 3;
        }
        for (int i = 0; i < boneCount[8]; ++i)
        {
            int bone = animToModel[data.DataByte[dataByte++]];
            if (!info.Ignored(bone))
                array[at + bone * Mat + TransWeight] = array[at + bone * Mat + TransWeight] + weightScale;
        }
    }

    // ===== XAnimCalcLeafInternal (0071dd40; t6mp 008e3a20) =====
    static void CalcLeafInternal(T6XAnimInfoPool pool, T6XAnimParts parts, uint animToModelString, float time, float weightScale,
        float[] array, int at, T6XAnimCalcAnimInfo info)
    {
        ReadOnlySpan<byte> map = pool.Strings.Bytes(animToModelString);
        for (int i = 0; i < 5; ++i)
            info.AnimPartBits[i] |= ~info.IgnorePartBits[i] & BitConverter.ToUInt32(map[(i * 4)..]);
        ReadOnlySpan<byte> animToModel = map[0x15..];
        if (time != 1.0f && parts.NumFrames != 0)
            CalcParts(parts, animToModel, time, weightScale, array, at, info, false, pool.Strings.JumpcutName);
        else
            CalcParts(parts, animToModel, 0.0f, weightScale, array, at, info, true, pool.Strings.JumpcutName);
    }

    // ===== XAnimCalc (0071eb90; t6mp 008e3ae0) =====
    // `array` / `at` is the destination (rotTransArray), `bufferIndex` the next free scratch mat of the calc info.
    public static void XAnimCalc(T6XAnimTree tree, int numBones, T6XAnimInfo info, float weightScale, bool clear, bool normQuat,
        T6XAnimCalcAnimInfo calc, int bufferIndex, float[] array, int at)
    {
        T6XAnimInfoPool pool = tree.Pool;
        if (info.AnimToModel != 0)
        {
            if (clear)
                ClearRotTransArray(numBones, array, at, calc);
            T6XAnimParts parts = info.Parts!;
            if (parts.LeftHandGripIK)
                calc.LeftHandGripIKActive = true;
            CalcLeafInternal(pool, parts, info.AnimToModel, info.CurrentAnimTime, weightScale, array, at, calc);
            return;
        }
        // The first weighted child; an additive blend node there leaves the node empty.
        uint first = info.Children;
        while (true)
        {
            if (first == 0)
            {
                if (clear)
                    ClearRotTransArray(numBones, array, at, calc);
                return;
            }
            if (pool[first].Weight != 0.0f)
            {
                if (pool[first].AnimToModel != 0 || (pool[first].Flags & T6XAnimFlags.Additive) == 0)
                    break;
                if (clear)
                    ClearRotTransArray(numBones, array, at, calc);
                return;
            }
            first = pool[first].Next;
        }
        float firstWeight = pool[first].Weight;
        uint sibling = pool[first].Next;
        bool blended = false;
        bool scratchTaken = false;
        float[] rotTrans = array;
        int rotTransAt = at;
        for (; sibling != 0; sibling = pool[sibling].Next)
        {
            float weight = pool[sibling].Weight;
            if (weight == 0.0f)
                continue;
            if (pool[sibling].AnimToModel == 0 && (pool[sibling].Flags & T6XAnimFlags.Additive) != 0)
                break;
            if (!blended)
            {
                blended = true;
                rotTrans = array;
                rotTransAt = at;
                if (!clear)
                {
                    rotTrans = calc.RotTransArray;
                    rotTransAt = bufferIndex * Mat;
                    bufferIndex += numBones;
                    if (bufferIndex > T6XAnimCalcAnimInfo.ScratchMats)
                    {
                        pool.Warning?.Invoke("max calculation buffer exceeded\n");
                        return;
                    }
                    scratchTaken = true;
                }
                XAnimCalc(tree, numBones, pool[first], firstWeight, true, true, calc, bufferIndex, rotTrans, rotTransAt);
            }
            XAnimCalc(tree, numBones, pool[sibling], weight, false, true, calc, bufferIndex, rotTrans, rotTransAt);
        }
        if (blended)
        {
            if (normQuat)
            {
                if (clear)
                    NormalizeRotScaleTransArray(numBones, calc, weightScale, array, at);
                else
                    MadRotTransArray(numBones, calc, weightScale, rotTrans, rotTransAt, array, at);
            }
            else
            {
                ScaleRotTransArray(numBones, calc, array, at);
            }
        }
        else
        {
            XAnimCalc(tree, numBones, pool[first], weightScale, clear, normQuat, calc, bufferIndex, array, at);
        }
        if (sibling == 0)
            return;
        // The additive children (and whatever follows the first of them) into one scratch array, then onto the result.
        int additiveIndex = bufferIndex;
        if (!scratchTaken)
        {
            additiveIndex = numBones + bufferIndex;
            rotTrans = calc.RotTransArray;
            rotTransAt = bufferIndex * Mat;
            if (additiveIndex > T6XAnimCalcAnimInfo.ScratchMats)
            {
                pool.Warning?.Invoke("max calculation buffer exceeded\n");
                return;
            }
        }
        bool any = false;
        for (; sibling != 0; sibling = pool[sibling].Next)
        {
            float weight = pool[sibling].Weight;
            if (weight != 0.0f)
            {
                XAnimCalc(tree, numBones, pool[sibling], weight, !any, true, calc, additiveIndex, rotTrans, rotTransAt);
                any = true;
            }
        }
        if (any)
            ApplyAdditives(array, at, rotTrans, rotTransAt, weightScale, numBones, calc);
    }

    // ===== DObjCalcAnim (0071eef0; t6mp 00449710) =====
    // The locals of the bones `partBits` asks for that the skeleton does not hold yet, into `mat` (8 floats per bone):
    // the tree's pose where an animation touches the bone, otherwise the identity for a model's root bones and the
    // model's own rotation (XModel.quats, short / 32767) for the others, with no translation and transWeight 0. Bone
    // 159, the animToModel entry of a bone the object lacks, is never written.
    public static void DObjCalcAnim(T6XAnimDObj obj, ReadOnlySpan<uint> partBits, T6XAnimCalcAnimInfo calc, float[] mat)
    {
        calc.LeftHandGripIKActive = false;
        bool complete = true;
        for (int i = 0; i < 5; ++i)
        {
            calc.IgnorePartBits[i] = 0;
            calc.AnimPartBits[i] = ~partBits[i] | obj.SkelAnimPartBits[i];
            complete &= calc.AnimPartBits[i] == 0xffffffffu;
        }
        if (complete)
            return;
        for (int i = 0; i < 5; ++i)
        {
            obj.SkelAnimPartBits[i] |= partBits[i];
            calc.IgnorePartBits[i] = calc.AnimPartBits[i];
        }
        if (obj.Tree is { Children: not 0 } tree)
        {
            calc.IgnorePartBits[4] |= 1;
            XAnimCalc(tree, obj.NumBones, tree.Pool[tree.Children], 1.0f, true, false, calc, 0, mat, 0);
        }
        if (calc.LeftHandGripIKActive)
            obj.Flags |= 0x10;
        else
            obj.Flags &= 0xef;
        if (obj.Models.Length != obj.ModelBoneNames.Length)
            throw new T6XAnimError("DObjCalcAnim: the object's models were not supplied");
        int bone = 0;
        foreach (T6XAnimModel model in obj.Models)
        {
            for (int i = 0; i < model.NumRootBones; ++i, ++bone)
            {
                if ((calc.AnimPartBits[bone >> 5] & (0x80000000u >> (bone & 0x1f))) != 0)
                    continue;
                int m = bone * Mat;
                mat[m + QuatX] = 0.0f;
                mat[m + QuatY] = 0.0f;
                mat[m + QuatZ] = 0.0f;
                mat[m + QuatW] = 1.0f;
                mat[m + TransX] = 0.0f;
                mat[m + TransY] = 0.0f;
                mat[m + TransZ] = 0.0f;
                mat[m + TransWeight] = 0.0f;
            }
            for (int i = 0; i < model.NumBones - model.NumRootBones; ++i, ++bone)
            {
                if ((calc.AnimPartBits[bone >> 5] & (0x80000000u >> (bone & 0x1f))) != 0)
                    continue;
                int m = bone * Mat;
                mat[m + QuatX] = (float)model.LocalQuats[i * 4] * ShortToUnit;
                mat[m + QuatY] = (float)model.LocalQuats[i * 4 + 1] * ShortToUnit;
                mat[m + QuatZ] = (float)model.LocalQuats[i * 4 + 2] * ShortToUnit;
                mat[m + QuatW] = (float)model.LocalQuats[i * 4 + 3] * ShortToUnit;
                mat[m + TransX] = 0.0f;
                mat[m + TransY] = 0.0f;
                mat[m + TransZ] = 0.0f;
                mat[m + TransWeight] = 0.0f;
            }
        }
    }
}
