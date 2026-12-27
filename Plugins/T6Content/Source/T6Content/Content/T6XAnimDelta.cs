namespace T6.Content;

// ============================================================================
// The root motion of an XAnim tree: the delta parts of an XAnimParts (XAnimDeltaPart: a translation track and a
// 2-component or 4-component rotation track) and the tree walks that blend them (XAnimCalcDeltaTree), as XAnimCalcDelta
// (the relative motion of the last update), XAnimCalcAbsDelta (the absolute delta of an animation playing in a tree) and
// XAnimGetAbsDelta (the absolute delta of a clip at a time) report them.
//
// Authorities: dedicated server XAnimCalcDelta 0071b630, XAnimCalcAbsDelta 0071b720, XAnimGetAbsDelta 0071b850,
// XAnimCalcDeltaTree 0071a8a0, XAnimCalcAbsDeltaParts 007191e0, XAnimCalcRelDeltaParts 00718f50, XAnim_CalcDeltaForTime
// 0071f310, XAnim_CalcDelta3DForTime 0071f3f0 and the per-track routines below them; the client's are t6mp 00407d00,
// 006103d0, 00620410, 008deef0, 008de5d0, 008dca30, 00424ca0, 0051a180 (Tests/XAnimOracle/delta_oracle.py runs them).
// The client's XAnimCalcDelta takes the animation whose subtree is measured; the dedicated server's measures the root.
// ============================================================================

/// <summary>XAnimPartTrans: size 0 is one constant position (frame0), otherwise size + 1 keys of mins + size * sample.</summary>
internal sealed class T6XAnimDeltaTrans
{
    /// <summary>XAnimPartTrans.size: the last key's index.</summary>
    public int Size;
    /// <summary>XAnimPartTrans.smallTrans: the samples are 3 bytes each, otherwise 3 ushorts.</summary>
    public bool SmallTrans;
    /// <summary>u.frame0 of a constant track (3 floats).</summary>
    public float[] Frame0 = new float[3];
    /// <summary>u.frames.mins and u.frames.size (3 floats each).</summary>
    public float[] Mins = new float[3], Scale = new float[3];
    /// <summary>u.frames.frames: 3 values per key, bytes widened.</summary>
    public ushort[] Frames = [];
    /// <summary>u.frames.indices: the frame of each key (bytes widened), size + 1 of them.</summary>
    public ushort[] Indices = [];
}

/// <summary>XAnimDeltaPartQuat2 (2 shorts per key: z, w) or XAnimDeltaPartQuat (4 shorts per key).</summary>
internal sealed class T6XAnimDeltaQuat
{
    public int Size;
    /// <summary>u.frame0 of a constant track, otherwise u.frames.frames: (Size + 1) keys.</summary>
    public short[] Frames = [];
    public ushort[] Indices = [];
}

/// <summary>XAnimDeltaPart: each track may be absent.</summary>
internal sealed class T6XAnimDeltaPart
{
    public T6XAnimDeltaTrans? Trans;
    public T6XAnimDeltaQuat? Quat2;
    public T6XAnimDeltaQuat? Quat;
}

/// <summary>XAnimRotPos: the accumulator of a delta walk (rot[4], posWeight, pos[3]).</summary>
internal struct T6XAnimRotPos
{
    public float Rot0, Rot1, Rot2, Rot3;
    public float PosWeight;
    public float PosX, PosY, PosZ;
}

internal static partial class T6XAnimCalc
{
    // (1 / 32767)^2 as the client spells it (0x30800200) and 32767 (0x46fffe00).
    static readonly float ShortToUnitSquared = BitConverter.UInt32BitsToSingle(0x30800200);
    const float ShortOne = 32767.0f;

    static T6XAnimDeltaPart DeltaPartOf(T6XAnimParts parts) =>
        parts.DeltaPart ?? throw new T6XAnimError($"XAnim delta: '{parts.Name}' is a delta animation without delta parts");

    static AnimTime TimeOf(float time, int frameCount)
    {
        float frame = (float)frameCount * time;
        return new AnimTime { Time = time, FrameFrac = frame, FrameIndex = (int)frame };
    }

    static void GetDeltaTimeIndex(float time, int frameCount, ushort[] indices, int size, out int key, out float fraction)
    {
        // XAnim_GetTimeIndex<uchar> below 0x100 frames, <ushort> otherwise: the same search over the same values.
        AnimTime animTime = TimeOf(time, frameCount);
        GetTimeIndex<ushort>(animTime, indices, size, out key, out fraction);
    }

    // ===== XAnim_CalcPosDeltaDuring<uchar> (00721250; t6mp 008e0080) / <ushort> (007214d0; t6mp 008e0300) =====
    static void CalcPosDeltaDuring(T6XAnimDeltaPart delta, float time, int frameCount, out float x, out float y, out float z)
    {
        T6XAnimDeltaTrans? trans = delta.Trans;
        if (trans is null)
        {
            x = y = z = 0.0f;
            return;
        }
        if (trans.Size == 0)
        {
            x = trans.Frame0[0];
            y = trans.Frame0[1];
            z = trans.Frame0[2];
            return;
        }
        GetDeltaTimeIndex(time, frameCount, trans.Indices, trans.Size, out int key, out float fraction);
        int at = key * 3;
        float fx = trans.Frames[at], fy = trans.Frames[at + 1], fz = trans.Frames[at + 2];
        x = (((float)trans.Frames[at + 3] - fx) * fraction + fx) * trans.Scale[0] + trans.Mins[0];
        y = (((float)trans.Frames[at + 4] - fy) * fraction + fy) * trans.Scale[1] + trans.Mins[1];
        z = (((float)trans.Frames[at + 5] - fz) * fraction + fz) * trans.Scale[2] + trans.Mins[2];
    }

    // ===== XAnim_CalcPosDeltaEntire (0071f250): the last key =====
    static void CalcPosDeltaEntire(T6XAnimDeltaPart delta, out float x, out float y, out float z)
    {
        T6XAnimDeltaTrans? trans = delta.Trans;
        if (trans is null)
        {
            x = y = z = 0.0f;
            return;
        }
        if (trans.Size == 0)
        {
            x = trans.Frame0[0];
            y = trans.Frame0[1];
            z = trans.Frame0[2];
            return;
        }
        int at = trans.Size * 3;
        x = trans.Scale[0] * (float)trans.Frames[at] + trans.Mins[0];
        y = trans.Scale[1] * (float)trans.Frames[at + 1] + trans.Mins[1];
        z = trans.Scale[2] * (float)trans.Frames[at + 2] + trans.Mins[2];
    }

    // ===== XAnim_CalcRotDeltaDuring<uchar> (00721150; t6mp 008dff80) / <ushort> (007213d0; t6mp 008e0200) =====
    // The 2-component rotation (z, w), in short units; absent is (0, 32767).
    static void CalcRotDeltaDuring(T6XAnimDeltaPart delta, float time, int frameCount, out float rz, out float rw)
    {
        T6XAnimDeltaQuat? quat = delta.Quat2;
        if (quat is null)
        {
            rz = 0.0f;
            rw = ShortOne;
            return;
        }
        if (quat.Size == 0)
        {
            rz = (float)quat.Frames[0];
            rw = (float)quat.Frames[1];
            return;
        }
        GetDeltaTimeIndex(time, frameCount, quat.Indices, quat.Size, out int key, out float fraction);
        int at = key * 2;
        rz = (float)(quat.Frames[at + 2] - quat.Frames[at]) * fraction + (float)quat.Frames[at];
        rw = (float)(quat.Frames[at + 3] - quat.Frames[at + 1]) * fraction + (float)quat.Frames[at + 1];
    }

    // ===== XAnim_CalcDeltaForTime (0071f310; t6mp 00424ca0) =====
    static void CalcDeltaForTime(T6XAnimParts parts, float time, out float rz, out float rw, out float x, out float y, out float z)
    {
        T6XAnimDeltaPart delta = DeltaPartOf(parts);
        int frameCount = parts.NumFrames;
        if (time != 1.0f && frameCount != 0)
        {
            CalcRotDeltaDuring(delta, time, frameCount, out rz, out rw);
            CalcPosDeltaDuring(delta, time, frameCount, out x, out y, out z);
            return;
        }
        if (delta.Quat2 is { } quat)
        {
            int at = quat.Size * 2;
            rz = (float)quat.Frames[at];
            rw = (float)quat.Frames[at + 1];
        }
        else
        {
            rz = 0.0f;
            rw = ShortOne;
        }
        CalcPosDeltaEntire(delta, out x, out y, out z);
    }

    // ===== XAnim_CalcDelta3DForTime (0071f3f0; t6mp 0051a180), with XAnim_CalcRotDelta3DDuring (00721650 / 00721730; t6mp
    // 008e0480 / 008e05f0), XAnim_CalcRotDelta3DEntire (0071f1d0) and Short4LerpAsVec4 (0071d1d0) =====
    static void CalcDelta3DForTime(T6XAnimParts parts, float time, Span<float> rot, out float x, out float y, out float z)
    {
        T6XAnimDeltaPart delta = DeltaPartOf(parts);
        int frameCount = parts.NumFrames;
        T6XAnimDeltaQuat? quat = delta.Quat;
        bool during = time != 1.0f && frameCount != 0;
        if (quat is null)
        {
            rot[0] = 0.0f;
            rot[1] = 0.0f;
            rot[2] = 0.0f;
            rot[3] = ShortOne;
        }
        else if (during && quat.Size != 0)
        {
            GetDeltaTimeIndex(time, frameCount, quat.Indices, quat.Size, out int key, out float fraction);
            int at = key * 4;
            for (int i = 0; i < 4; ++i)
                rot[i] = (float)(quat.Frames[at + 4 + i] - quat.Frames[at + i]) * fraction + (float)quat.Frames[at + i];
        }
        else
        {
            int at = during ? 0 : quat.Size * 4;
            for (int i = 0; i < 4; ++i)
                rot[i] = (float)quat.Frames[at + i];
        }
        if (during)
            CalcPosDeltaDuring(delta, time, frameCount, out x, out y, out z);
        else
            CalcPosDeltaEntire(delta, out x, out y, out z);
    }

    // ===== XAnimCalcAbsDeltaParts (007191e0; t6mp 008de5d0) =====
    static void CalcAbsDeltaParts(T6XAnimParts parts, float weightScale, float time, ref T6XAnimRotPos rotPos)
    {
        float x, y, z, rz, rw;
        float scale;
        if (!parts.Delta)
        {
            if (!parts.Delta3D)
                return;
            Span<float> rot = stackalloc float[4];
            CalcDelta3DForTime(parts, time, rot, out x, out y, out z);
            scale = weightScale * ShortToUnit;
            rotPos.Rot0 = scale * rot[0] + rotPos.Rot0;
            rotPos.Rot1 = scale * rot[1] + rotPos.Rot1;
            rz = rot[2];
            rw = rot[3];
        }
        else
        {
            CalcDeltaForTime(parts, time, out rz, out rw, out x, out y, out z);
            scale = weightScale * ShortToUnit;
        }
        rotPos.Rot2 = scale * rz + rotPos.Rot2;
        rotPos.Rot3 = scale * rw + rotPos.Rot3;
        rotPos.PosWeight = rotPos.PosWeight + weightScale;
        rotPos.PosX = rotPos.PosX + weightScale * x;
        rotPos.PosY = rotPos.PosY + weightScale * y;
        rotPos.PosZ = rotPos.PosZ + weightScale * z;
    }

    // ===== XAnimCalcRelDeltaParts (00718f50; t6mp 008dca30) =====
    // The motion from time1 to time2: the rotation between the two 2-component quaternions, and the translation
    // difference (a loop that wrapped adds the track's whole span) turned back by the quaternion at `quatIndex`.
    static void CalcRelDeltaParts(T6XAnimParts parts, float weightScale, float time1, float time2, ref T6XAnimRotPos rotPos, int quatIndex)
    {
        if (!parts.Delta)
            return;
        CalcDeltaForTime(parts, time1, out float r0x, out float r0y, out float sx, out float sy, out float sz);
        CalcDeltaForTime(parts, time2, out float r1x, out float r1y, out float ex, out float ey, out float ez);
        if (parts.Loop && time1 > time2 && DeltaPartOf(parts).Trans is { Size: not 0 } trans)
        {
            int last = trans.Size * 3;
            ex = trans.Scale[0] * ((float)trans.Frames[last] - (float)trans.Frames[0]) + ex;
            ey = trans.Scale[1] * ((float)trans.Frames[last + 1] - (float)trans.Frames[1]) + ey;
            ez = trans.Scale[2] * ((float)trans.Frames[last + 2] - (float)trans.Frames[2]) + ez;
        }
        float quatWeight = weightScale * ShortToUnitSquared;
        rotPos.Rot2 = (r0y * r1x - r0x * r1y) * quatWeight + rotPos.Rot2;
        rotPos.Rot3 = (r1y * r0y + r0x * r1x) * quatWeight + rotPos.Rot3;
        float x = (ex - sx) * weightScale;
        float y = (ey - sy) * weightScale;
        float z = (ez - sz) * weightScale;
        float qx = quatIndex == 0 ? r0x : r1x;
        float qy = quatIndex == 0 ? r0y : r1y;
        float xx = qx * qx;
        float norm = qy * qy + xx;
        if (norm != 0.0f)
        {
            float scale = 2.0f / norm;
            float scaledXX = scale * xx;
            float cross = qy * qx * scale;
            float rotatedX = (1.0f - scaledXX) * x + y * cross;
            y = y - (x * cross + y * scaledXX);
            x = rotatedX;
        }
        rotPos.PosWeight = rotPos.PosWeight + weightScale;
        rotPos.PosX = rotPos.PosX + x;
        rotPos.PosY = rotPos.PosY + y;
        rotPos.PosZ = rotPos.PosZ + z;
    }

    // XAnimDeltaInfo: bClear, bNormQuat, bAbs, bUseGoalWeight.
    readonly record struct DeltaInfo(bool Clear, bool NormQuat, bool Abs, bool UseGoalWeight);

    // ===== XAnimCalcDeltaTree (0071a8a0; t6mp 008deef0) =====
    static void CalcDeltaTree(T6XAnimTree tree, uint infoIndex, float weightScale, DeltaInfo deltaInfo, ref T6XAnimRotPos rotPos)
    {
        T6XAnimInfoPool pool = tree.Pool;
        T6XAnimInfo info = pool[infoIndex];
        if (info.AnimToModel != 0)
        {
            if (deltaInfo.Clear)
                rotPos = default;
            if (deltaInfo.Abs)
                CalcAbsDeltaParts(info.Parts!, weightScale, info.CurrentAnimTime, ref rotPos);
            else
                CalcRelDeltaParts(info.Parts!, weightScale, info.OldTime, info.CurrentAnimTime, ref rotPos, 1);
            return;
        }
        float WeightOf(uint index) => deltaInfo.UseGoalWeight ? pool[index].GoalWeight : pool[index].Weight;
        for (uint child = info.Children; child != 0; child = pool[child].Next)
        {
            float weight = WeightOf(child);
            if (weight == 0.0f)
                continue;
            uint second = pool[child].Next;
            float secondWeight = 0.0f;
            while (second != 0 && (secondWeight = WeightOf(second)) == 0.0f)
                second = pool[second].Next;
            if (second == 0)
            {
                // The only weighted child: the node is transparent.
                CalcDeltaTree(tree, child, weightScale, deltaInfo, ref rotPos);
                return;
            }
            // The weighted children accumulate into the caller's rotPos when it is being cleared, otherwise into a local
            // that is then added to it.
            T6XAnimRotPos local = default;
            if (deltaInfo.Clear)
                CalcDeltaChildren(tree, child, weight, second, secondWeight, deltaInfo, ref rotPos);
            else
                CalcDeltaChildren(tree, child, weight, second, secondWeight, deltaInfo, ref local);
            if (!deltaInfo.NormQuat)
            {
                if (rotPos.PosWeight != 0.0f)
                {
                    float scale = 1.0f / rotPos.PosWeight;
                    rotPos.PosX = scale * rotPos.PosX;
                    rotPos.PosY = rotPos.PosY * scale;
                    rotPos.PosZ = rotPos.PosZ * scale;
                }
                return;
            }
            if (!deltaInfo.Clear)
            {
                float norm = local.Rot0 * local.Rot0 + local.Rot1 * local.Rot1 + local.Rot2 * local.Rot2 + local.Rot3 * local.Rot3;
                if (norm != 0.0f)
                {
                    float scale = FastInverseNorm(norm, weightScale);
                    rotPos.Rot0 = local.Rot0 * scale + rotPos.Rot0;
                    rotPos.Rot1 = scale * local.Rot1 + rotPos.Rot1;
                    rotPos.Rot2 = scale * local.Rot2 + rotPos.Rot2;
                    rotPos.Rot3 = local.Rot3 * scale + rotPos.Rot3;
                }
                if (local.PosWeight != 0.0f)
                {
                    float scale = weightScale / local.PosWeight;
                    rotPos.PosX = scale * local.PosX + rotPos.PosX;
                    rotPos.PosY = local.PosY * scale + rotPos.PosY;
                    rotPos.PosZ = local.PosZ * scale + rotPos.PosZ;
                    rotPos.PosWeight = rotPos.PosWeight + weightScale;
                }
                return;
            }
            float own = rotPos.Rot0 * rotPos.Rot0 + rotPos.Rot1 * rotPos.Rot1 + rotPos.Rot2 * rotPos.Rot2 + rotPos.Rot3 * rotPos.Rot3;
            if (own != 0.0f)
            {
                float scale = FastInverseNorm(own, weightScale);
                rotPos.Rot0 = rotPos.Rot0 * scale;
                rotPos.Rot1 = rotPos.Rot1 * scale;
                rotPos.Rot2 = rotPos.Rot2 * scale;
                rotPos.Rot3 = rotPos.Rot3 * scale;
            }
            if (rotPos.PosWeight != 0.0f)
            {
                float scale = weightScale / rotPos.PosWeight;
                rotPos.PosX = scale * rotPos.PosX;
                rotPos.PosY = rotPos.PosY * scale;
                rotPos.PosZ = rotPos.PosZ * scale;
                rotPos.PosWeight = weightScale;
            }
            return;
        }
        if (deltaInfo.Clear)
            rotPos = default;
    }

    static void CalcDeltaChildren(T6XAnimTree tree, uint child, float weight, uint second, float secondWeight, DeltaInfo deltaInfo,
        ref T6XAnimRotPos target)
    {
        T6XAnimInfoPool pool = tree.Pool;
        var first = new DeltaInfo(true, true, deltaInfo.Abs, deltaInfo.UseGoalWeight);
        var rest = first with { Clear = false };
        CalcDeltaTree(tree, child, weight, first, ref target);
        CalcDeltaTree(tree, second, secondWeight, rest, ref target);
        for (uint other = pool[second].Next; other != 0; other = pool[other].Next)
        {
            float otherWeight = deltaInfo.UseGoalWeight ? pool[other].GoalWeight : pool[other].Weight;
            if (otherWeight != 0.0f)
                CalcDeltaTree(tree, other, otherWeight, rest, ref target);
        }
    }

    // ===== XAnimCalcDelta (0071b630; t6mp 00407d00) =====
    // The motion of the last update below the animation's first info: the 2-component rotation (identity (0, 1) when
    // either component is 0) and the translation. `rot` takes 2 floats, `trans` 3.
    public static void XAnimCalcDelta(T6XAnimDObj obj, uint animIndex, Span<float> rot, Span<float> trans, bool useGoalWeight)
    {
        T6XAnimTree tree = obj.Tree ?? throw new T6XAnimError("XAnimCalcDelta: the object has no tree");
        uint infoIndex = tree.XAnimGetInfoIndex(animIndex);
        if (infoIndex == 0)
        {
            rot[0] = 0.0f;
            rot[1] = 1.0f;
            trans[0] = trans[1] = trans[2] = 0.0f;
            return;
        }
        T6XAnimRotPos rotPos = default;
        CalcDeltaTree(tree, infoIndex, 1.0f, new DeltaInfo(true, false, false, useGoalWeight), ref rotPos);
        if (rotPos.Rot2 == 0.0f || rotPos.Rot3 == 0.0f)
        {
            rot[0] = 0.0f;
            rot[1] = 1.0f;
        }
        else
        {
            rot[0] = rotPos.Rot2;
            rot[1] = rotPos.Rot3;
        }
        trans[0] = rotPos.PosX;
        trans[1] = rotPos.PosY;
        trans[2] = rotPos.PosZ;
    }

    static void StoreAbs(in T6XAnimRotPos rotPos, Span<float> rot, Span<float> trans)
    {
        if (rotPos.Rot1 * rotPos.Rot1 + rotPos.Rot0 * rotPos.Rot0 + rotPos.Rot2 * rotPos.Rot2 + rotPos.Rot3 * rotPos.Rot3 == 0.0f)
        {
            rot[0] = 0.0f;
            rot[1] = 0.0f;
            rot[2] = 0.0f;
            rot[3] = 1.0f;
        }
        else
        {
            rot[0] = rotPos.Rot0;
            rot[1] = rotPos.Rot1;
            rot[2] = rotPos.Rot2;
            rot[3] = rotPos.Rot3;
        }
        trans[0] = rotPos.PosX;
        trans[1] = rotPos.PosY;
        trans[2] = rotPos.PosZ;
    }

    // ===== XAnimCalcAbsDelta (0071b720; t6mp 006103d0) =====
    // The absolute delta of the animation as it plays in the tree, by goal weights. `rot` takes 4 floats, `trans` 3.
    public static void XAnimCalcAbsDelta(T6XAnimDObj obj, uint animIndex, Span<float> rot, Span<float> trans)
    {
        T6XAnimTree tree = obj.Tree ?? throw new T6XAnimError("XAnimCalcAbsDelta: the object has no tree");
        uint infoIndex = tree.XAnimGetInfoIndex(animIndex);
        if (infoIndex == 0)
        {
            rot[0] = rot[1] = rot[2] = 0.0f;
            rot[3] = 1.0f;
            trans[0] = trans[1] = trans[2] = 0.0f;
            return;
        }
        T6XAnimRotPos rotPos = default;
        CalcDeltaTree(tree, infoIndex, 1.0f, new DeltaInfo(true, false, true, true), ref rotPos);
        StoreAbs(rotPos, rot, trans);
    }

    // ===== XAnimGetRelDelta (t6zm 006b7e70) =====
    // The motion of a leaf from time1 to time2 (XAnimCalcRelDeltaParts, weight 1, quaternion of time1); a blend node
    // has none. `rot` takes 2 floats ((0, 1) when both components are 0), `trans` 3.
    public static void XAnimGetRelDelta(T6XAnims anims, uint animIndex, Span<float> rot, Span<float> trans, float time1, float time2)
    {
        if (anims.Entries[animIndex].NumAnims != 0)
        {
            rot[0] = 0.0f;
            rot[1] = 1.0f;
            trans[0] = trans[1] = trans[2] = 0.0f;
            return;
        }
        T6XAnimRotPos rotPos = default;
        CalcRelDeltaParts(anims.Entries[animIndex].Parts!, 1.0f, time1, time2, ref rotPos, 0);
        if (rotPos.Rot2 == 0.0f && rotPos.Rot3 == 0.0f)
        {
            rot[0] = 0.0f;
            rot[1] = 1.0f;
        }
        else
        {
            rot[0] = rotPos.Rot2;
            rot[1] = rotPos.Rot3;
        }
        trans[0] = rotPos.PosX;
        trans[1] = rotPos.PosY;
        trans[2] = rotPos.PosZ;
    }

    // ===== XAnimGetAbsDelta (0071b850; t6mp 00620410) =====
    // The absolute delta of a leaf animation at a time; a blend node has none.
    public static void XAnimGetAbsDelta(T6XAnims anims, uint animIndex, Span<float> rot, Span<float> trans, float time)
    {
        if (anims.Entries[animIndex].NumAnims != 0)
        {
            rot[0] = rot[1] = rot[2] = 0.0f;
            rot[3] = 1.0f;
            trans[0] = trans[1] = trans[2] = 0.0f;
            return;
        }
        T6XAnimRotPos rotPos = default;
        CalcAbsDeltaParts(anims.Entries[animIndex].Parts!, 1.0f, time, ref rotPos);
        StoreAbs(rotPos, rot, trans);
    }
}
