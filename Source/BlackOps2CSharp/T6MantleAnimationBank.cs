using System.Numerics;
using T6.Content.Loader;

namespace T6.Game;

// PLAYER_MANTLE is a blend root and ten authored leaves, not eleven parts assets.
// The bank copies the delta streams so no pmove retains unloadable zone pointers.
internal sealed class T6MantleAnimationBank : IT6MantleAnims, IDisposable
{
    internal sealed record Leaf(int Frames, float Rate, bool HasDelta, Vector3 Constant,
        Vector3 Minimum, Vector3 Scale, int[] Keys, Vector3[] Values)
    {
        internal Vector3 Sample(float time)
        {
            if (!HasDelta) return Vector3.Zero;
            if (Values.Length == 0) return Constant;
            Vector3 encoded;
            if (time == 1f || Frames == 0) encoded = Values[^1];
            else
            {
                float frame = Frames * time;
                int index = 0;
                while (index + 1 < Keys.Length - 1 && Keys[index + 1] <= (int)frame) ++index;
                float fraction = (frame - Keys[index]) / (Keys[index + 1] - Keys[index]);
                encoded = (Values[index + 1] - Values[index]) * fraction + Values[index];
            }
            return encoded * Scale + Minimum;
        }
    }

    Leaf[]? leaves;
    T6MantleAnimationBank(Leaf[] leaves) => this.leaves = leaves;
    Leaf Get(int index)
    {
        ObjectDisposedException.ThrowIf(leaves is null, this);
        if (index is < 1 or > 10) throw new ArgumentOutOfRangeException(nameof(index), "Entry zero is the PLAYER_MANTLE blend root.");
        return leaves[index - 1];
    }
    public int NumFrames(int animIndex) => Get(animIndex).Frames;
    public float Framerate(int animIndex) => Get(animIndex).Rate;
    public Vector3 AbsDeltaTranslation(int animIndex, float time)
    {
        ObjectDisposedException.ThrowIf(leaves is null, this);
        if (!float.IsFinite(time) || time < 0 || time > 1) throw new ArgumentOutOfRangeException(nameof(time));
        return animIndex == 0 ? Vector3.Zero : Get(animIndex).Sample(time);
    }
    public void Dispose() => leaves = null;

    internal static Leaf CaptureLeaf(XMemory memory, uint parts)
    {
        int frames = memory.U16(parts + L.XAnimParts.numframes);
        float rate = memory.F32(parts + L.XAnimParts.framerate);
        if (!float.IsFinite(rate) || rate <= 0) throw new InvalidDataException("Mantle leaf has an invalid authored framerate.");
        bool hasDelta = memory.U8(parts + L.XAnimParts.bDelta) != 0 || memory.U8(parts + L.XAnimParts.bDelta3D) != 0;
        if (!hasDelta) return new(frames, rate, false, default, default, default, [], []);
        uint delta = memory.U32(parts + L.XAnimParts.deltaPart);
        if (delta == 0) throw new InvalidDataException("Mantle delta animation has no deltaPart.");
        uint trans = memory.U32(delta + L.XAnimDeltaPart.trans);
        if (trans == 0) return new(frames, rate, true, default, default, default, [], []);
        uint data = trans + L.XAnimPartTrans.u;
        Vector3 ReadVector(uint at) => new(memory.F32(at), memory.F32(at + 4), memory.F32(at + 8));
        int size = memory.U16(trans + L.XAnimPartTrans.size);
        if (size == 0) return new(frames, rate, true, ReadVector(data), default, default, [], []);
        uint source = memory.U32(data + L.XAnimPartTransFrames.frames);
        if (source == 0) throw new InvalidDataException("Mantle translation keys have no values.");
        uint indices = data + L.XAnimPartTransFrames.indices;
        bool small = memory.U8(trans + L.XAnimPartTrans.smallTrans) != 0;
        var keys = new int[size + 1]; var values = new Vector3[size + 1];
        for (int i = 0; i <= size; ++i)
        {
            keys[i] = frames < 256 ? memory.U8(indices + (uint)i) : memory.U16(indices + (uint)i * 2);
            if (i > 0 && keys[i] <= keys[i - 1]) throw new InvalidDataException("Mantle translation indices are not strictly increasing.");
            uint at = source + (uint)(i * (small ? 3 : 6));
            values[i] = small ? new(memory.U8(at), memory.U8(at + 1), memory.U8(at + 2))
                : new(memory.U16(at), memory.U16(at + 2), memory.U16(at + 4));
        }
        if (keys[0] != 0 || keys[^1] != frames) throw new InvalidDataException("Mantle translation keys do not span the authored frame interval.");
        return new(frames, rate, true, default, ReadVector(data), ReadVector(data + 12), keys, values);
    }

    public static T6MantleAnimationBank Capture(XAssetDatabase database)
    {
        var leaves = new Leaf[10];
        for (int index = 1; index < 11; ++index)
        {
            string name = T6Mantle.AnimNames[index];
            var asset = database.Find(XAssetType.XAnimParts, name)
                ?? throw new InvalidDataException($"Missing PLAYER_MANTLE leaf '{name}'.");
            if (asset.IsDefault) throw new InvalidDataException($"PLAYER_MANTLE leaf '{name}' is a default asset.");
            var leaf = CaptureLeaf(database.Memory, asset.Header);
            Vector3 end = leaf.Sample(1f);
            if (leaf.Frames == 0 || !float.IsFinite(end.X) || !float.IsFinite(end.Y) || !float.IsFinite(end.Z))
                throw new InvalidDataException($"PLAYER_MANTLE leaf '{name}' has no finite authored movement interval.");
            Vector3 expected = index < 8 ? new(16, 0, T6Mantle.Transitions[index - 1].Height) : new(31, 0, -18);
            if (MathF.Abs(end.X - expected.X) > 1 || MathF.Abs(end.Y - expected.Y) > 1 || MathF.Abs(end.Z - expected.Z) > 1)
                throw new InvalidDataException($"Mantle anim [{name}] has translation {end}, should be {expected}.");
            leaves[index - 1] = leaf;
        }
        return new(leaves);
    }
}

internal sealed partial class T6ServerGame
{
    internal T6MantleAnimationBank? MantleAnimations { get; private set; }
    void CreateMantleAnimations()
    {
        if (MantleAnimations is null) MantleAnimations = T6MantleAnimationBank.Capture(Database);
    }
    void RetireMantleAnimations() { MantleAnimations?.Dispose(); MantleAnimations = null; }
}
