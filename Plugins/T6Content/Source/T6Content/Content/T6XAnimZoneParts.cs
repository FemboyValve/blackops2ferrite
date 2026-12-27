using System.Runtime.InteropServices;
using T6.Content.Loader;

namespace T6.Content;

/// <summary>
/// An XAnimParts of a loaded zone as the XAnim runtime reads it: the tree's values (frequency, bLoop, loopEntryTime,
/// the notetracks, the animated bone names) are copied out once, the packed channels stay in zone memory and are
/// handed to XAnimCalc as spans over it (dataByte[dataByteCount], dataShort[dataShortCount], dataInt[dataIntCount],
/// randomDataShort[randomDataShortCount], randomDataByte[randomDataByteCount], indices[indexCount]). The object is
/// valid while its zone is loaded. Each stream is the pointer and the count the retail loader streams it by
/// (Load_XAnimParts, DbLoad.Part05.cs: dataShort by dataShortCount ushorts, randomDataShort by the 32-bit
/// randomDataShortCount, indices by indexCount entries); the delta tracks are laid out as Load_XAnimPartTrans and
/// Load_XAnimDeltaPartQuat(2) stream them. This is the one XAnim runtime file that depends on the zone loader; the tree
/// and the pose evaluation (T6XAnimTree*.cs, T6XAnimCalc.cs, T6XAnimDelta.cs) do not.
/// </summary>
internal sealed class T6XAnimZoneParts : IT6XAnimPartsData
{
    readonly LoadedZone zone_;
    readonly uint boneCount_, dataByte_, dataShort_, dataInt_, randomDataShort_, randomDataByte_, indices_;
    readonly bool wide_;
    readonly int dataByteCount_, dataShortCount_, dataIntCount_, randomDataShortCount_, randomDataByteCount_, indexCount_;

    T6XAnimZoneParts(LoadedZone zone, uint parts)
    {
        zone_ = zone;
        wide_ = zone.U16(parts + L.XAnimParts.numframes) > 0xff;
        boneCount_ = parts + L.XAnimParts.boneCount;
        dataByteCount_ = zone.U16(parts + L.XAnimParts.dataByteCount);
        dataShortCount_ = zone.U16(parts + L.XAnimParts.dataShortCount);
        dataIntCount_ = zone.U16(parts + L.XAnimParts.dataIntCount);
        randomDataByteCount_ = zone.U16(parts + L.XAnimParts.randomDataByteCount);
        randomDataShortCount_ = checked((int)zone.U32(parts + L.XAnimParts.randomDataShortCount));
        indexCount_ = checked((int)zone.U32(parts + L.XAnimParts.indexCount));
        dataByte_ = zone.U32(parts + L.XAnimParts.dataByte);
        dataShort_ = zone.U32(parts + L.XAnimParts.dataShort);
        dataInt_ = zone.U32(parts + L.XAnimParts.dataInt);
        randomDataShort_ = zone.U32(parts + L.XAnimParts.randomDataShort);
        randomDataByte_ = zone.U32(parts + L.XAnimParts.randomDataByte);
        indices_ = zone.U32(parts + L.XAnimParts.indices);
    }

    /// <summary>
    /// The XAnimParts at <paramref name="parts"/>. <paramref name="scriptString"/> gives the runtime's string for a name
    /// (a notetrack, a bone): the same function must name the bones of the models the tree's objects are built from.
    /// <paramref name="isDefault"/> is DB_IsXAssetDefault for the asset (the default animation standing in for a missing one).
    /// </summary>
    internal static T6XAnimParts Create(LoadedZone zone, uint parts, Func<string, uint> scriptString, bool isDefault)
    {
        var data = new T6XAnimZoneParts(zone, parts);
        int boneCount = zone.U8(parts + L.XAnimParts.boneCount + 9);
        uint names = zone.U32(parts + L.XAnimParts.names);
        var boneNames = new uint[boneCount];
        for (int i = 0; i < boneCount; ++i)
            boneNames[i] = scriptString(zone.ScriptString(zone.U16(names + (uint)i * 2)));
        int notifyCount = zone.U8(parts + L.XAnimParts.notifyCount);
        uint notify = zone.U32(parts + L.XAnimParts.notify);
        var notifies = new T6XAnimNotifyInfo[notifyCount];
        for (int i = 0; i < notifyCount; ++i)
        {
            uint at = notify + (uint)(i * L.XAnimNotifyInfo.Size);
            notifies[i] = new T6XAnimNotifyInfo(scriptString(zone.ScriptString(zone.U16(at + L.XAnimNotifyInfo.name))), zone.F32(at + L.XAnimNotifyInfo.time));
        }
        return new T6XAnimParts
        {
            Name = zone.String(zone.U32(parts + L.XAnimParts.name)),
            Frequency = zone.F32(parts + L.XAnimParts.frequency),
            Framerate = zone.F32(parts + L.XAnimParts.framerate),
            Loop = zone.U8(parts + L.XAnimParts.bLoop) != 0,
            LoopEntryTime = zone.F32(parts + L.XAnimParts.loopEntryTime),
            IsDefault = isDefault,
            LeftHandGripIK = zone.U8(parts + L.XAnimParts.bLeftHandGripIK) != 0,
            NumFrames = zone.U16(parts + L.XAnimParts.numframes),
            Delta = zone.U8(parts + L.XAnimParts.bDelta) != 0,
            Delta3D = zone.U8(parts + L.XAnimParts.bDelta3D) != 0,
            DeltaPart = DeltaPart(zone, parts),
            Notify = notifies,
            BoneNames = boneNames,
            Data = data,
        };
    }

    // XAnimDeltaPart { XAnimPartTrans* trans; XAnimDeltaPartQuat2* quat2; XAnimDeltaPartQuat* quat }. A track's key table is
    // inline behind its header (bytes below 0x100 frames, ushorts otherwise); its samples are behind a pointer.
    static T6XAnimDeltaPart? DeltaPart(LoadedZone zone, uint parts)
    {
        uint delta = zone.U32(parts + L.XAnimParts.deltaPart);
        if (delta == 0)
            return null;
        bool wide = zone.U16(parts + L.XAnimParts.numframes) > 0xff;
        ushort[] Indices(uint at, int size)
        {
            var indices = new ushort[size + 1];
            for (int i = 0; i <= size; ++i)
                indices[i] = wide ? zone.U16(at + (uint)i * 2) : zone.U8(at + (uint)i);
            return indices;
        }
        var part = new T6XAnimDeltaPart();
        uint trans = zone.U32(delta + L.XAnimDeltaPart.trans);
        if (trans != 0)
        {
            // XAnimPartTrans: size, smallTrans, then u: frame0, or XAnimPartTransFrames { mins, size, frames*, indices[] }.
            int size = zone.U16(trans + L.XAnimPartTrans.size);
            var track = new T6XAnimDeltaTrans { Size = size, SmallTrans = zone.U8(trans + L.XAnimPartTrans.smallTrans) != 0 };
            uint u = trans + L.XAnimPartTrans.u;
            if (size == 0)
            {
                for (int i = 0; i < 3; ++i)
                    track.Frame0[i] = zone.F32(u + (uint)i * 4);
            }
            else
            {
                for (int i = 0; i < 3; ++i)
                {
                    track.Mins[i] = zone.F32(u + L.XAnimPartTransFrames.mins + (uint)i * 4);
                    track.Scale[i] = zone.F32(u + L.XAnimPartTransFrames.size + (uint)i * 4);
                }
                uint frames = zone.U32(u + L.XAnimPartTransFrames.frames);
                track.Frames = new ushort[(size + 1) * 3];
                for (int i = 0; i < track.Frames.Length; ++i)
                    track.Frames[i] = track.SmallTrans ? zone.U8(frames + (uint)i) : zone.U16(frames + (uint)i * 2);
                track.Indices = Indices(u + L.XAnimPartTransFrames.indices, size);
            }
            part.Trans = track;
        }
        // XAnimDeltaPartQuat2 / XAnimDeltaPartQuat (one layout): size, then u: frame0, or { frames*, indices[] }.
        T6XAnimDeltaQuat? Quat(uint at, int stride)
        {
            if (at == 0)
                return null;
            int size = zone.U16(at + L.XAnimDeltaPartQuat.size);
            var track = new T6XAnimDeltaQuat { Size = size, Frames = new short[(size + 1) * stride] };
            uint u = at + L.XAnimDeltaPartQuat.u;
            uint frames = size == 0 ? u : zone.U32(u + L.XAnimDeltaPartQuatDataFrames.frames);
            for (int i = 0; i < track.Frames.Length; ++i)
                track.Frames[i] = zone.I16(frames + (uint)i * 2);
            if (size != 0)
                track.Indices = Indices(u + L.XAnimDeltaPartQuatDataFrames.indices, size);
            return track;
        }
        part.Quat2 = Quat(zone.U32(delta + L.XAnimDeltaPart.quat2), 2);
        part.Quat = Quat(zone.U32(delta + L.XAnimDeltaPart.quat), 4);
        return part;
    }

    ReadOnlySpan<byte> Stream(uint address, int bytes) => bytes == 0 ? default : zone_.Bytes(address, bytes);

    public ReadOnlySpan<byte> BoneCount => zone_.Bytes(boneCount_, 10);
    public ReadOnlySpan<byte> DataByte => Stream(dataByte_, dataByteCount_);
    public ReadOnlySpan<ushort> DataShort => MemoryMarshal.Cast<byte, ushort>(Stream(dataShort_, dataShortCount_ * 2));
    public ReadOnlySpan<float> DataFloat => MemoryMarshal.Cast<byte, float>(Stream(dataInt_, dataIntCount_ * 4));
    public ReadOnlySpan<short> RandomDataShort => MemoryMarshal.Cast<byte, short>(Stream(randomDataShort_, randomDataShortCount_ * 2));
    public ReadOnlySpan<byte> RandomDataByte => Stream(randomDataByte_, randomDataByteCount_);
    // XAnimParts.indices is a byte table below 0x100 frames; the runtime reads the external table only as ushorts.
    public ReadOnlySpan<ushort> Indices => wide_ ? MemoryMarshal.Cast<byte, ushort>(Stream(indices_, indexCount_ * 2)) : default;
}
