using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6FxCollisionWorld
{
    internal void ValidateSubmodelLeaf(T6ClipMap.Leaf leaf)
    {
        ObjectDisposedException.ThrowIf(clip is null, this);
        var c=clip!;
        if ((uint)leaf.LeafBrushNode >= c.LeafBrushNodes.Length ||
            (uint)leaf.FirstCollAabbIndex+leaf.CollAabbCount > c.AabbTrees.Length)
            throw new InvalidDataException("CM submodel leaf references geometry outside its captured map.");
        var active=new HashSet<int>();var complete=new HashSet<int>();
        void Visit(int index)
        {
            if ((uint)index>=c.LeafBrushNodes.Length || !active.Add(index))
                throw new InvalidDataException("CM submodel leaf-brush hierarchy is cyclic or out of range.");
            if (!complete.Contains(index))
            {
                var node=c.LeafBrushNodes[index];
                if (node.LeafBrushCount<=0)
                {
                    if (node.Axis>2 || node.ChildOffset0==0 || node.ChildOffset1==0)
                        throw new InvalidDataException("CM submodel leaf-brush split is invalid.");
                    if(node.LeafBrushCount<0)Visit(index+1);
                    Visit(index+node.ChildOffset0);Visit(index+node.ChildOffset1);
                }
                complete.Add(index);
            }
            active.Remove(index);
        }
        if (leaf.LeafBrushNode!=0) Visit(leaf.LeafBrushNode);
    }
    // CM_TransformedBoxTrace 00481bb0 / rotated 00481930. The capsule remains
    // vertical in model space: source transforms the centered segment, not size.
    internal T6CmTrace.Result TraceSubmodel(T6ClipMap.Leaf leaf, Vector3 start, Vector3 end,
        Vector3 mins, Vector3 maxs, Vector3 origin, Vector3 angles, uint contents,
        T6CmTrace.Result prior)
    {
        ObjectDisposedException.ThrowIf(clip is null, this);
        Vector3 center = (maxs + mins) * .5f;
        Vector3 symmetricMins = mins - center, symmetricMaxs = maxs - center;
        Vector3 a = (start + center) - origin, b = (end + center) - origin;
        bool rotated = angles.X != 0 || angles.Y != 0 || angles.Z != 0;
        float[] axis = new float[9];
        if (rotated)
        {
            GscBuiltinsCommon.AnglesToAxis([angles.X, angles.Y, angles.Z], axis);
            a = ToLocal(a, axis); b = ToLocal(b, axis);
        }
        // CM_Trace performs its own symmetric recenter, retaining source float
        // operation order instead of collapsing the two wrapper/core steps.
        Vector3 mid = (symmetricMins + symmetricMaxs) * .5f;
        Vector3 size = symmetricMaxs - mid;
        a += mid; b += mid;
        float radius = size.X <= size.Z ? size.X : size.Z, offset = size.Z - radius;
        var w = new Work { Start = a, End = b, Size = size, Radius = radius, OffsetZ = offset,
            Contents = contents, Stationary = a == b, IsPoint = size.Y + size.X + size.Z == 0,
            BoundingRadius = MathF.Sqrt(size.Y * size.Y + size.X * size.X + size.Z * size.Z), Hit = prior };
        Vector3 lo = Vector3.Min(a, b), hi = Vector3.Max(a, b);
        w.Bounds0 = new(lo.X-radius, lo.Y-radius, (lo.Z-offset)-radius);
        w.Bounds1 = new(hi.X+radius, hi.Y+radius, (hi.Z+offset)+radius);
        Vector3 extent = w.Bounds1-w.Bounds0, delta = b-a;
        w.AxialCullOnly = extent.Y*extent.X*extent.Z < size.Y*size.X*size.Z*16f*
            MathF.Sqrt(delta.Y*delta.Y+delta.X*delta.X+delta.Z*delta.Z);
        if (w.Stationary) w.IsPoint = false;
        if (!w.Stationary || !prior.AllSolid) Leaf(w, leaf);
        // CM's walkability fallback is evaluated before transforming the normal.
        if (!w.Hit.Walkable && !w.Hit.StartSolid)
            w.Hit = w.Hit with { Walkable = w.Hit.Normal.Z >= .7f };
        if (rotated && w.Hit.Fraction < prior.Fraction)
        {
            Vector3 n = w.Hit.Normal;
            w.Hit = w.Hit with { Normal = new(axis[3]*n.Y+axis[0]*n.X+axis[6]*n.Z,
                axis[4]*n.Y+axis[1]*n.X+axis[7]*n.Z, axis[5]*n.Y+axis[2]*n.X+axis[8]*n.Z) };
        }
        return w.Hit;
    }
    static Vector3 ToLocal(Vector3 v, float[] axis) => new(
        v.X*axis[0]+v.Y*axis[1]+v.Z*axis[2],
        axis[4]*v.Y+axis[3]*v.X+axis[5]*v.Z,
        axis[6]*v.X+axis[7]*v.Y+axis[8]*v.Z);
}
