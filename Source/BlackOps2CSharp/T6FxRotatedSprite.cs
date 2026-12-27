using System.Numerics;
using static T6.Game.T6FxEvaluation;

namespace T6.Game;

// Actual t6mp FX_DrawElem_RotatedSprite_NoCull0080db70 samples spawn
// angles in radians, then calls FX_AnglesToOrientedAxis00643c60. This is
// distinct from the visual state's in-plane rotation in the quad generator.
internal static class T6FxRotatedSprite
{
    internal static Orientation Sample(T6FxGraph.Element element, int seed, Orientation orientation) =>
        Axes(new(element.SpawnAngles[0].Sample(T6FxRandom.Float(seed + 12)),
            element.SpawnAngles[1].Sample(T6FxRandom.Float(seed + 13)),
            element.SpawnAngles[2].Sample(T6FxRandom.Float(seed + 14))), orientation);

    internal static Orientation Axes(Vector3 angles, Orientation orientation)
    {
        float cy = (float)Math.Cos(angles.Y), sy = (float)Math.Sin(angles.Y);
        float cp = (float)Math.Cos(angles.X), sp = (float)Math.Sin(angles.X);
        float cr = (float)Math.Cos(angles.Z), sr = (float)Math.Sin(angles.Z);
        // Keep the source multiply/add order; Quaternion/Euler conversion
        // changes signs, precision and the relative orientation contract.
        Vector3 Transform(float forward, float right, float up) => new(
            orientation.Right.X * right + orientation.Forward.X * forward + up * orientation.Up.X,
            orientation.Right.Y * right + orientation.Forward.Y * forward + orientation.Up.Y * up,
            orientation.Right.Z * right + orientation.Forward.Z * forward + orientation.Up.Z * up);
        Vector3 normal = Transform(cp * cy, cp * sy, T6FxGeometry.Negative(sp));
        Vector3 tangent = Transform(sr * sp * cy - cr * sy, sr * sp * sy + cr * cy, sr * cp);
        Vector3 binormal = Transform(cr * sp * cy + sr * sy, cr * sp * sy - sr * cy, cr * cp);
        return new(orientation.Origin, normal, tangent, binormal);
    }
}
