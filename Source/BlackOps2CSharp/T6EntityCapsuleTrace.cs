using System.Numerics;

namespace T6.Game;

/// <summary>Retail client CM_TraceCapsuleThroughCapsule (00885810), including its sphere and cylinder helpers.
/// Inputs are the CM_Trace centred extents, not entity absbounds. Temp box collision is a capsule, never an AABB sweep.</summary>
internal static class T6EntityCapsuleTrace
{
    internal sealed class State
    {
        public float Fraction = 1f;
        public Vector3 Normal;
        public uint SurfaceFlags, Contents;
        public bool AllSolid, StartSolid, Walkable;
    }

    internal static void Clip(Vector3 start, Vector3 end, Vector3 size, Vector3 modelMin, Vector3 modelMax,
        uint contents, State trace)
    {
        float radius = size.X <= size.Z ? size.X : size.Z;
        float offset = size.Z - radius;
        Vector3 lo = new(MathF.Min(start.X, end.X) - radius, MathF.Min(start.Y, end.Y) - radius,
            (MathF.Min(start.Z, end.Z) - offset) - radius);
        Vector3 hi = new(MathF.Max(start.X, end.X) + radius, MathF.Max(start.Y, end.Y) + radius,
            (MathF.Max(start.Z, end.Z) + offset) + radius);
        if (lo.X > modelMax.X + 1f || lo.Y > modelMax.Y + 1f || lo.Z > modelMax.Z + 1f ||
            modelMin.X - 1f > hi.X || modelMin.Y - 1f > hi.Y || modelMin.Z - 1f > hi.Z) return;
        Vector3 mid = (modelMin + modelMax) * 0.5f;
        float modelRadius = modelMax.X - mid.X;
        float modelHeight = modelMax.Z - mid.Z;
        if (modelRadius > modelHeight) modelRadius = modelHeight;
        float modelOffset = modelHeight - modelRadius;
        Vector3 startTop = new(start.X, start.Y, start.Z + offset);
        Vector3 startBottom = new(start.X, start.Y, start.Z - offset);
        Vector3 endTop = new(end.X, end.Y, end.Z + offset);
        Vector3 endBottom = new(end.X, end.Y, end.Z - offset);
        Vector3 modelTop = new(mid.X, mid.Y, mid.Z + modelOffset);
        Vector3 modelBottom = new(mid.X, mid.Y, mid.Z - modelOffset);
        Vector3 delta = end - start;
        float deltaSquared = (delta.Y * delta.Y + delta.X * delta.X) + delta.Z * delta.Z;
        if (startBottom.Z > modelTop.Z)
        {
            if (!Sphere(startBottom, endBottom, modelTop, delta, deltaSquared, radius, modelRadius, contents, trace)) return;
            if (delta.Z >= 0f) return; // 00885a08/00885a48: above the upper cap, moving away
        }
        else if (modelBottom.Z > startTop.Z)
        {
            if (!Sphere(startTop, endTop, modelBottom, delta, deltaSquared, radius, modelRadius, contents, trace)) return;
            if (delta.Z <= 0f) return; // 00885a41/00885a48: below the lower cap, moving away
        }
        if (!Cylinder(start, end, size, mid, delta, radius, modelRadius, modelOffset, contents, trace)) return;
        if (endBottom.Z > modelTop.Z) // 00885a7a..00885a89: end bottom crosses the model upper cap
        {
            if (modelTop.Z < startBottom.Z) return; // 00885a8b..00885a90
            Sphere(startBottom, endBottom, modelTop, delta, deltaSquared, radius, modelRadius, contents, trace);
        }
        else if (modelBottom.Z > endTop.Z) // 00885abd..00885ac8: end top crosses the model lower cap
        {
            if (startTop.Z < modelBottom.Z) return; // 00885aca..00885ad3
            Sphere(startTop, endTop, modelBottom, delta, deltaSquared, radius, modelRadius, contents, trace);
        }
    }

    // 00885350 returns false when it updates the trace, true when the caller should continue.
    static bool Sphere(Vector3 start, Vector3 end, Vector3 center, Vector3 delta, float deltaSquared,
        float radius, float modelRadius, uint contents, State trace)
    {
        Vector3 rel = start - center;
        float combined = radius + modelRadius;
        float rr = combined * combined;
        float distanceSquared = (rel.Y * rel.Y + rel.X * rel.X) + rel.Z * rel.Z;
        float outside = distanceSquared - rr;
        if (outside <= 0f)
        {
            float length = MathF.Sqrt(distanceSquared);
            float inverse = 1f / (length > 0f ? length : 1f);
            trace.Fraction = 0f; trace.StartSolid = true; trace.Walkable = false;
            trace.Normal = new(rel.X * inverse, rel.Y * inverse, rel.Z * inverse);
            trace.Contents = contents; trace.SurfaceFlags = 0;
            Vector3 endRel = end - center;
            if (rr >= (endRel.Y * endRel.Y + endRel.X * endRel.X) + endRel.Z * endRel.Z) trace.AllSolid = true;
            return false;
        }
        float dot = (delta.Y * rel.Y + delta.X * rel.X) + delta.Z * rel.Z;
        if (dot >= 0f) return true;
        float discriminant = dot * dot - deltaSquared * outside;
        if (discriminant < 0f) return true;
        float distance = MathF.Sqrt(distanceSquared);
        float reciprocal = 1f / (distance > 0f ? distance : 1f);
        float fraction = ((-dot - MathF.Sqrt(discriminant)) / deltaSquared) + (distance * 0.125f) / dot;
        if (trace.Fraction <= fraction) return true;
        if (fraction < 0f) fraction = 0f;
        trace.Fraction = fraction;
        trace.Normal = new(rel.X * reciprocal, rel.Y * reciprocal, rel.Z * reciprocal);
        trace.Contents = contents; trace.SurfaceFlags = 0; trace.Walkable = false;
        return false;
    }

    // 00885560 uses the un-biased contact fraction to test height, then writes the epsilon-biased fraction.
    static bool Cylinder(Vector3 start, Vector3 end, Vector3 size, Vector3 center, Vector3 delta,
        float radius, float modelRadius, float modelOffset, uint contents, State trace)
    {
        float x = start.X - center.X, y = start.Y - center.Y;
        float distanceSquared = y * y + x * x;
        float combined = radius + modelRadius;
        float outside = distanceSquared - combined * combined;
        float height = (size.Z - radius) + modelOffset;
        if (outside <= 0f)
        {
            if (MathF.Abs(start.Z - center.Z) > height) return true;
            float length = MathF.Sqrt(distanceSquared);
            float inverse = 1f / (length > 0f ? length : 1f);
            trace.Fraction = 0f; trace.StartSolid = true; trace.Walkable = false;
            trace.Normal = new(x * inverse, y * inverse, 0f * inverse);
            trace.Contents = contents; trace.SurfaceFlags = 0;
            if (height >= MathF.Abs(end.Z - center.Z)) trace.AllSolid = true;
            return false;
        }
        float dot = delta.Y * y + delta.X * x;
        if (dot >= 0f) return true;
        float horizontalSquared = delta.Y * delta.Y + delta.X * delta.X;
        float discriminant = dot * dot - horizontalSquared * outside;
        if (discriminant < 0f) return true;
        float distance = MathF.Sqrt(distanceSquared);
        float inverseDistance = 1f / (distance > 0f ? distance : 1f);
        float epsilonFraction = (distance * 0.125f) / dot;
        float fraction = ((-dot - MathF.Sqrt(discriminant)) / horizontalSquared) + epsilonFraction;
        if (trace.Fraction <= fraction) return true;
        float contactZ = ((fraction - epsilonFraction) * delta.Z + start.Z) - center.Z;
        if (MathF.Abs(contactZ) > height) return true;
        trace.Fraction = fraction - 0f >= 0f ? fraction : 0f; // native 0056ff70, preserving signed-zero selection
        trace.Normal = new(x * inverseDistance, y * inverseDistance, 0f * inverseDistance);
        trace.Contents = contents; trace.SurfaceFlags = 0; trace.Walkable = false;
        return false;
    }
}
