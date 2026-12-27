using System.Numerics;

namespace T6.Game;

// Actual client Phys_ObjAddCustomForce004fade0 / Phys_ObjBulletImpact006cb340.
// The result is an accumulated force transaction, never a timestep-scaled
// impulse. The neutral physics consumer must apply it to the captured body.
internal static class T6ClientDynEntForces
{
    internal readonly record struct Transaction(Vector3 Force, Vector3 WorldPoint,
        Vector3 AngularVelocityDelta)
    {
        internal bool DirectForceSum => WorldPoint.Y * WorldPoint.Y + WorldPoint.X * WorldPoint.X +
            WorldPoint.Z * WorldPoint.Z == 0;
    }

    internal static Transaction Capture(T6DestructiblePhysicsCapture.Preset preset,
        T6ClientDebrisBodies.Hit hit, Vector3 centerOfMass, Func<string, float> dvar, Func<int> crtRandom)
    {
        ArgumentNullException.ThrowIfNull(dvar);
        ArgumentNullException.ThrowIfNull(crtRandom);
        if (hit.Mod == 0)
        {
            var direction = Normalize(hit.Direction, out float originalLength);
            direction.Z += .5f; // Actual data00c85208, before the second normalization.
            direction = Normalize(direction, out _);
            float scale = originalLength * preset.BulletForceScale;
            var point = new Vector3((hit.Point.X - centerOfMass.X) * 3 + hit.Point.X,
                (hit.Point.Y - centerOfMass.Y) * 3 + hit.Point.Y,
                (hit.Point.Z - centerOfMass.Z) * 3 + hit.Point.Z);
            return new(new(direction.X * scale, direction.Y * scale, direction.Z * scale), point, default);
        }
        if (hit.Mod == 17)
        {
            // Actual client uses shared thread CRT rand through randomRange;
            // it does not use the server game's holdrand or a private seed.
            float Range() => (float)((double)crtRandom() * 10 *
                (double)BitConverter.Int32BitsToSingle(0x38000100) - 5);
            var delta = new Vector3(Range(), Range(), Range());
            return new(hit.Direction, centerOfMass, delta);
        }
        bool explosion = hit.Mod is 4 or 6 or 15;
        float forceScale = explosion ? preset.ExplosiveForceScale * dvar("dynEnt_explodeForce") :
            preset.BulletForceScale * dvar("dynEnt_bulletForce");
        float pointScale = explosion ? BitConverter.Int32BitsToSingle(0x3e19999a) :
            BitConverter.Int32BitsToSingle(0x3f4ccccd);
        return new(new(hit.Direction.X * forceScale, hit.Direction.Y * forceScale, hit.Direction.Z * forceScale),
            new((hit.Point.X - centerOfMass.X) * pointScale + centerOfMass.X,
                (hit.Point.Y - centerOfMass.Y) * pointScale + centerOfMass.Y,
                (hit.Point.Z - centerOfMass.Z) * pointScale + centerOfMass.Z), default);
    }

    static Vector3 Normalize(Vector3 value, out float length)
    {
        length = MathF.Sqrt((value.X * value.X + value.Y * value.Y) + value.Z * value.Z);
        float divisor = -length < 0 ? length : 1;
        float reciprocal = 1 / divisor;
        return new(value.X * reciprocal, value.Y * reciprocal, value.Z * reciprocal);
    }
}
