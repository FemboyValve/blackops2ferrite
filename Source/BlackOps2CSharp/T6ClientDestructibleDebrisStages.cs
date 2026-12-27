using System.Numerics;
using Ferrite.Managed;
using T6.Content.Loader;

namespace T6.Game;

// Stage spawn-model branch of CG_DestructibleBreakPiece0072b020. Bone-launch
// XDolls, attached constraints, and vehicle-specific traces are separate real
// consumers, never replaced with an ordinary debris model.
internal sealed class T6ClientDestructibleDebrisStages(XMemory zone, T6ClientDebrisBodies bodies, Action<string> warning)
{
    internal void Prepare(uint definition)
    {
        uint pieces = zone.U32(definition + L.DestructibleDef.pieces);
        int count = zone.I32(definition + L.DestructibleDef.numPieces);
        if (count is < 0 or > 32) throw new InvalidDataException("Invalid authored destructible piece count.");
        var models = new HashSet<uint>();
        for (int piece = 0; piece < count; ++piece)
            for (int stage = 0; stage < 5; ++stage)
                for (int spawn = 0; spawn < 3; ++spawn)
                {
                    uint model = zone.U32(pieces + (uint)(piece * L.DestructiblePiece.Size + stage * L.DestructibleStage.Size + L.DestructibleStage.spawnModel + spawn * 4));
                    if (model != 0 && zone.U32(model + L.XModel.physPreset) != 0) models.Add(model);
                }
        foreach (uint model in models)
        {
            try { bodies.Prepare(model); }
            catch (Exception error) when (error is InvalidDataException or NotSupportedException or ArgumentException)
            {
                string modelName = zone.CString(zone.U32(model + L.XModel.name));
                warning($"Skipping debris model {modelName}: {error.Message}");
            }
        }
    }

    internal IReadOnlyList<int> Break(T6ClientDestructibles.Instance instance, int piece, int stage,
        int begin, Matrix4x4 worldTagTransform, T6ClientDebrisBodies.Hit hit, ref uint holdrand)
    {
        if (stage is < 0 or >= 5 || (uint)piece >= (uint)zone.I32(instance.Definition + L.DestructibleDef.numPieces))
            throw new ArgumentOutOfRangeException(nameof(stage));
        uint authored = zone.U32(instance.Definition + L.DestructibleDef.pieces) + (uint)(piece * L.DestructiblePiece.Size);
        uint constraint = zone.U32(authored + L.DestructiblePiece.physConstraints);
        uint data = constraint == 0 ? 0 : constraint + L.PhysConstraints.data;
        bool launch = data != 0 && zone.I32(data + L.PhysConstraint.type) == 7;
        var spawned = new List<int>();
        for (int spawn = 0; spawn < 3; ++spawn)
        {
            uint model = zone.U32(authored + (uint)(stage * L.DestructibleStage.Size + L.DestructibleStage.spawnModel + spawn * 4));
            if (model == 0) continue;
            if (zone.U32(model + L.XModel.physPreset) == 0)
            {
                warning($"Spawn model {zone.CString(zone.U32(model + L.XModel.name))} for destructible {zone.CString(zone.U32(instance.Definition + L.DestructibleDef.name))} doesn't have physPreset.");
                continue; // Exact source warning-and-skip path.
            }
            if (!bodies.IsPrepared(model)) continue;
            var applied = launch ? LaunchHit(zone, data, instance.Angles, hit, ref holdrand) : hit;
            int debrisId = bodies.Spawn(model, instance.Entity, instance.Generation, begin, worldTagTransform, applied);
            if (constraint != 0 && !launch)
                AttachConstraints(zone, constraint, worldTagTransform, debrisId, bodies);
            spawned.Add(debrisId);
        }
        return spawned.AsReadOnly();
    }

    static void AttachConstraints(XMemory zone, uint physConstraints, Matrix4x4 worldTagTransform,
        int debrisId, T6ClientDebrisBodies bodies)
    {
        uint data = physConstraints + L.PhysConstraints.data;
        int rawCount = zone.I32(physConstraints + L.PhysConstraints.count);
        int count = rawCount > 0
            ? Math.Min(rawCount, 16)
            : (zone.I32(data + L.PhysConstraint.type) != 0 ? 1 : 0);
        for (int i = 0; i < count; ++i)
        {
            uint entry = data + (uint)(i * L.PhysConstraint.Size);
            if (TryBuildConstraint(zone, entry, worldTagTransform) is { } description)
                bodies.AttachConstraint(debrisId, description);
        }
    }

    // Maps authored T6 PhysConstraint types (1=Point, 2=Distance, 3=Hinge, 4=Joint/ConeTwist, 8=Rope)
    // to Ferrite ConstraintDescription. Type 7 (Launch) is handled by LaunchHit and returns null here.
    internal static ConstraintDescription? TryBuildConstraint(XMemory zone, uint entry, Matrix4x4 worldTagTransform)
    {
        int type = zone.I32(entry + L.PhysConstraint.type);
        ConstraintKind? maybeKind = type switch
        {
            1 => ConstraintKind.Point,
            2 or 8 => ConstraintKind.Distance,
            3 => ConstraintKind.Hinge,
            4 => ConstraintKind.ConeTwist,
            _ => null,
        };
        if (maybeKind is not { } kind) return null;

        Vector3 localAnchor = ReadFiniteVector(zone, entry + L.PhysConstraint.offset, Vector3.Zero);
        Vector3 worldAnchor = Vector3.Transform(localAnchor, worldTagTransform);
        if (!IsFinite(worldAnchor)) worldAnchor = IsFinite(worldTagTransform.Translation) ? worldTagTransform.Translation : Vector3.Zero;

        ConstraintFrame referenceFrame;
        ConstraintFrame attachedFrame;
        if (kind is ConstraintKind.Hinge or ConstraintKind.ConeTwist)
        {
            Vector3 localAxis = ReadUnitAxis(zone, entry + L.PhysConstraint.dir);
            attachedFrame = ConstraintFrame.AlongAxis(localAnchor, localAxis);
            Quaternion tagRotation = ExtractRotation(worldTagTransform);
            Quaternion referenceRotation = Quaternion.Normalize(tagRotation * attachedFrame.Rotation);
            referenceFrame = new ConstraintFrame(worldAnchor, referenceRotation);
        }
        else
        {
            referenceFrame = ConstraintFrame.At(worldAnchor);
            attachedFrame = ConstraintFrame.At(localAnchor);
        }

        ConstraintTuning tuning;
        if (kind == ConstraintKind.Distance)
        {
            float distance = zone.F32(entry + L.PhysConstraint.distance);
            if (!float.IsFinite(distance) || distance <= 0f)
            {
                Vector3 tagOrigin = IsFinite(worldTagTransform.Translation) ? worldTagTransform.Translation : Vector3.Zero;
                distance = MathF.Max(1f, Vector3.Distance(worldAnchor, tagOrigin));
                if (!float.IsFinite(distance) || distance <= 0f)
                    distance = 1f;
            }
            tuning = new ConstraintTuning { Limits = ConstraintLimits.Range(0f, distance) };
        }
        else if (kind == ConstraintKind.Hinge)
        {
            float minAngle = zone.F32(entry + L.PhysConstraint.minAngle);
            float maxAngle = zone.F32(entry + L.PhysConstraint.maxAngle);
            ConstraintLimits? limits = float.IsFinite(minAngle) && float.IsFinite(maxAngle) &&
                minAngle <= maxAngle && (minAngle < 0f || maxAngle > 0f)
                ? ConstraintLimits.Range(Math.Clamp(minAngle, -180f, 0f), Math.Clamp(maxAngle, 0f, 180f))
                : null;
            float damp = zone.F32(entry + L.PhysConstraint.damp);
            float? friction = float.IsFinite(damp) && damp > 0f ? damp : null;
            tuning = new ConstraintTuning { Limits = limits, Friction = friction };
        }
        else if (kind == ConstraintKind.ConeTwist)
        {
            float minAngle = zone.F32(entry + L.PhysConstraint.minAngle);
            float maxAngle = zone.F32(entry + L.PhysConstraint.maxAngle);
            ConstraintLimits? limits = null;
            if (float.IsFinite(maxAngle) && maxAngle > 0f)
            {
                float swing = Math.Clamp(maxAngle, 0f, 180f);
                float twistMin = float.IsFinite(minAngle) ? Math.Clamp(minAngle, -180f, 0f) : -swing;
                float twistMax = Math.Clamp(maxAngle, 0f, 180f);
                limits = ConstraintLimits.Cone(twistMin, twistMax, swing, swing);
            }
            float damp = zone.F32(entry + L.PhysConstraint.damp);
            float? friction = float.IsFinite(damp) && damp > 0f ? damp : null;
            tuning = new ConstraintTuning { Limits = limits, Friction = friction };
        }
        else
        {
            tuning = new ConstraintTuning();
        }

        return new ConstraintDescription
        {
            Kind = kind,
            Reference = null,
            Attached = null,
            ReferenceFrame = referenceFrame,
            AttachedFrame = attachedFrame,
            Tuning = tuning,
        };
    }

    static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    static bool IsFinite(Quaternion q) => float.IsFinite(q.X) && float.IsFinite(q.Y) && float.IsFinite(q.Z) && float.IsFinite(q.W);

    static Quaternion ExtractRotation(Matrix4x4 transform)
    {
        var x = new Vector3(transform.M11, transform.M12, transform.M13);
        var y = new Vector3(transform.M21, transform.M22, transform.M23);
        var z = new Vector3(transform.M31, transform.M32, transform.M33);
        if (!IsFinite(x) || !IsFinite(y) || !IsFinite(z) || x.LengthSquared() < 1e-6f)
            return Quaternion.Identity;
        x = Vector3.Normalize(x);
        y -= Vector3.Dot(y, x) * x;
        if (y.LengthSquared() < 1e-6f)
            return Quaternion.Identity;
        y = Vector3.Normalize(y);
        z = Vector3.Cross(x, y);
        var basis = new Matrix4x4(
            x.X, x.Y, x.Z, 0f,
            y.X, y.Y, y.Z, 0f,
            z.X, z.Y, z.Z, 0f,
            0f, 0f, 0f, 1f);
        var rotation = Quaternion.CreateFromRotationMatrix(basis);
        return IsFinite(rotation) && rotation.LengthSquared() >= 1e-6f
            ? Quaternion.Normalize(rotation)
            : Quaternion.Identity;
    }

    static Vector3 ReadFiniteVector(XMemory zone, uint address, Vector3 fallback)
    {
        var v = new Vector3(zone.F32(address), zone.F32(address + 4), zone.F32(address + 8));
        return IsFinite(v) ? v : fallback;
    }

    static Vector3 ReadUnitAxis(XMemory zone, uint address)
    {
        var dir = new Vector3(zone.F32(address), zone.F32(address + 4), zone.F32(address + 8));
        return IsFinite(dir) && dir.LengthSquared() >= 1e-6f ? Vector3.Normalize(dir) : Vector3.UnitZ;
    }

    internal static T6ClientDebrisBodies.Hit LaunchHit(XMemory zone, uint data,
        Vector3 entityAngles, T6ClientDebrisBodies.Hit hit, ref uint holdrand)
    {
        const float radians = .01745329238474369f; // 3c8efa35
        float yaw = (zone.F32(data + L.PhysConstraint.scale + 4) + entityAngles.Y) * radians;
        float pitch = (zone.F32(data + L.PhysConstraint.scale) + entityAngles.X) * radians;
        float power = zone.F32(data + L.PhysConstraint.power);
        float cosPitch = (float)Math.Cos(pitch);
        Vector3 direction = new(cosPitch * (float)Math.Cos(yaw) * power,
            cosPitch * (float)Math.Sin(yaw) * power, -(float)Math.Sin(pitch) * power);
        uint first = unchecked(holdrand * 0x343fd + 0x269ec3);
        uint second = unchecked(first * 0x343fd + 0x269ec3);
        holdrand = unchecked(second * 0x343fd + 0x269ec3);
        float spin = zone.F32(data + L.PhysConstraint.spin_scale);
        float Offset(uint value) => ((float)(value >> 17) * 2 * .000030517578125f - 1) * spin;
        return new(new Vector3(Offset(holdrand) + hit.Point.X, Offset(second) + hit.Point.Y, Offset(first) + hit.Point.Z), direction, hit.Mod);
    }
}
