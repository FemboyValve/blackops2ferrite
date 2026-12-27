using System.Numerics;

namespace T6.Content;

// ============================================================================
// The retail ragdoll definitions (ragdoll.cfg) and their physics description.
//
// Retail (t6mp) reads the definitions from the console commands `exec ragdoll.cfg` runs (Ragdoll_Register, ragdoll.cpp
// 310-330), into ragdollDefs[2] (RagdollDef, 0xf08 bytes each):
//   ragdoll_clear <def>                                                    Ragdoll_Clear_f      0074f4c0
//   ragdoll_bone <def> <p0> <p1> <radius> <cog lerp> <mass> <friction> <parent> <mirror> <geom> <buoyancy>
//                                                                          Ragdoll_Bone_f       0074f700
//   ragdoll_baselerp_bone <def> <bone> <lerp ms>                           Ragdoll_BaseLerpBone_f 0074fe50
//   ragdoll_pin_bone <def> <bone> <ragdoll bone>                           Ragdoll_PinBone_f    0074ffc0
//   ragdoll_joint <def> <ragdoll bone> <none|hinge|swivel>                 Ragdoll_Joint_f      0074fab0
//   ragdoll_limit <def> <joint> <axis> <friction> <min deg> <max deg>      Ragdoll_Limit_f      0074fba0
//   ragdoll_selfpair <def> <ragdoll bone> <ragdoll bone>                   Ragdoll_Selfpair_f   0074fd40
// Every ragdoll the client creates uses definition 1 (Ragdoll_CreateRagdollForDObj 0074ed40: body->ragdollDef = 1).
//
// The physics description (T6RagdollPhysicsBuilder) is what Ragdoll_CreatePhysObj (00751c00) and
// Ragdoll_CreatePhysJoints (00752290) build from a definition and the DObj's base pose:
//   - one rigid body per ragdoll bone at the base-pose origin of p0, oriented as p0 (Ragdoll_GetDObjBaseBoneOriginQuat),
//     times quatZRot (0, 0, 1, 0) when the bone is mirrored (Ragdoll_CopyMirrorQuat 00750bc0): +X then points from p0 to p1;
//   - its geometry one capsule (gjk_double_sphere) of the bone's radius between (c.x - h, c.y, c.z) and (c.x + h, c.y, c.z),
//     h = |p1 - p0| * 0.5 (DCONSThud_flash_period_offhand 00ad1a6c), plus 2.0 (DCONSTcg_hudLegacySplitscreenScale 00ad10b4)
//     for ragdoll bone 3; c = (h, 0, 0), except ragdoll bone 0 (the root), whose half length lands in c.z: c = (0, 0, h)
//     (the store through Bone +4 + 0x14 - 8 * (index != 0): Bone.center.x, or Bone.center.z for the root);
//   - mass = the cfg mass * delta_min (00ea2ac8, 0.001), friction = the cfg friction, bounce 0 (the PhysPreset);
//   - one joint per ragdoll_joint at the child body's origin (its p0), its limit axes in the child body's frame; a joint
//     without limits gets z, -pi/2 .. pi/2, friction 0. A hinge (Phys_CreateHinge) turns about axis 0 within [min, max]
//     with friction axisFriction[0] * 15 (ACTOR_NEAR_NODE_DIST 00abcc88); a swivel (Phys_CreateSwivel 00748030) twists
//     about axis 0 within [max(min, -1.2), min(max, 1.2)] radians (__real_bf99999a / __real_3f99999a) and limits the
//     turn about each further axis to its [min, max]; it has no friction.
//   - the bodies of one ragdoll collide only in the listed self pairs.
// Units: positions are the skeleton's (retail inches, the project's world units). Ferrite masses are kilograms: one
// retail mass unit (cfg mass * 0.001) is taken as 1000 kg-equivalents, i.e. the Ferrite mass is the cfg value, and the
// joint friction torques scale by the same factor (/ delta_min), so the dynamics are unchanged by the unit choice.
// ============================================================================

/// <summary>One ragdoll_bone (BoneDef, 0x50 bytes).</summary>
internal sealed record T6RagdollBoneDef(string P0, string P1, float Radius, float Percent, float Mass, float Friction,
    int ParentBone, bool Mirror, T6RagdollGeom Geom, float Buoyancy);

/// <summary>PhysicsGeomType in geomNames order (geomNames 6 entries; Ragdoll_ReadGeomType accepts none .. capsule).</summary>
internal enum T6RagdollGeom { None = 0, Box = 1, Brushmodel = 2, Cylinder = 3, Orientedbox = 4, Capsule = 5 }

internal enum T6RagdollJointType { None = 0, Hinge = 1, Swivel = 2 }

/// <summary>One ragdoll_joint (JointDef, 0x54 bytes): the child ragdoll bone, its type, and up to 3 limit axes with their
/// min / max angles (radians, clamped to [-pi, pi]) and friction.</summary>
internal sealed class T6RagdollJointDef(int bone, T6RagdollJointType type)
{
    internal int Bone { get; } = bone;
    internal T6RagdollJointType Type { get; } = type;
    internal List<(Vector3 Axis, float Min, float Max, float Friction)> Limits { get; } = [];
}

internal sealed record T6RagdollBaseLerpBoneDef(string Bone, int ParentBoneIndex, int LerpTime);

/// <summary>One RagdollDef.</summary>
internal sealed class T6RagdollDef
{
    internal const int MaxBones = 14, MaxBaseLerpBones = 9, MaxJoints = 28, MaxSelfPairs = 33;
    internal List<T6RagdollBoneDef> Bones { get; } = [];
    internal List<T6RagdollBaseLerpBoneDef> BaseLerpBones { get; } = [];
    internal List<T6RagdollJointDef> Joints { get; } = [];
    internal List<(int First, int Second)> SelfPairs { get; } = [];
    internal bool InUse => Bones.Count != 0;
}

internal static class T6RagdollConfig
{
    /// <summary>The definition every client ragdoll uses (Ragdoll_CreateRagdollForDObj).</summary>
    internal const int ClientDef = 1;
    const float DegreesToRadians = 0.0174532924f;   // __real_3c8efa35
    const float MinMass = 1e-6f;                    // __real_3eb0c6f7a0b5ed8d (|mass| after the delta_min scale)
    internal const float DeltaMin = 0.001f;         // delta_min 00ea2ac8

    /// <summary>
    /// Runs the ragdoll commands of a cfg text in order, as `exec ragdoll.cfg` does (each line one command; `//` starts a
    /// comment). The retail console messages of refused commands (channel 0x19) are returned in <paramref name="messages"/>.
    /// </summary>
    internal static T6RagdollDef[] Parse(string text, List<string> messages)
    {
        var defs = new[] { new T6RagdollDef(), new T6RagdollDef() };
        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine;
            int comment = line.IndexOf("//", StringComparison.Ordinal);
            if (comment >= 0) line = line[..comment];
            string[] argv = line.Split([' ', '\t', '\r'], StringSplitOptions.RemoveEmptyEntries);
            if (argv.Length == 0) continue;
            string Arg(int i) => i < argv.Length ? argv[i] : "";
            switch (argv[0].ToLowerInvariant())
            {
                case "ragdoll_clear":
                    if (argv.Length > 1 && DefIndex(Arg(1)) is { } clear) defs[clear] = new T6RagdollDef();
                    break;
                case "ragdoll_bone": Bone(defs, argv, Arg, messages); break;
                case "ragdoll_baselerp_bone": BaseLerp(defs, argv, Arg, messages); break;
                case "ragdoll_pin_bone": break;   // Ragdoll_PinBone_f: the shipped cfg only has it commented out; nothing reads it.
                case "ragdoll_joint": Joint(defs, argv, Arg, messages); break;
                case "ragdoll_limit": Limit(defs, argv, Arg, messages); break;
                case "ragdoll_selfpair": SelfPair(defs, argv, Arg, messages); break;
                default: throw new InvalidDataException($"ragdoll.cfg: unknown command '{argv[0]}'");
            }
        }
        return defs;
    }

    // atoi as uint (the def index check `uVar < 2`): a negative or non-numeric def is refused silently.
    static int? DefIndex(string text) => uint.TryParse(Atoi(text).ToString(System.Globalization.CultureInfo.InvariantCulture),
        out uint value) && value < 2 ? (int)value : null;

    static int Atoi(string text)
    {
        int i = 0, sign = 1, value = 0;
        while (i < text.Length && char.IsWhiteSpace(text[i])) ++i;
        if (i < text.Length && (text[i] == '-' || text[i] == '+')) { if (text[i] == '-') sign = -1; ++i; }
        while (i < text.Length && char.IsAsciiDigit(text[i])) value = unchecked(value * 10 + (text[i++] - '0'));
        return sign * value;
    }

    static float Atof(string text)
    {
        int end = 0;
        while (end < text.Length && (char.IsAsciiDigit(text[end]) || text[end] is '.' or '-' or '+' or 'e' or 'E')) ++end;
        return float.TryParse(text[..end], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture,
            out float value) ? value : 0f;
    }

    // Ragdoll_Bone_f: at least 12 arguments (argc >= 0xc); bone names truncated to 19 characters (char[20]).
    static void Bone(T6RagdollDef[] defs, string[] argv, Func<int, string> arg, List<string> messages)
    {
        if (argv.Length < 12 || DefIndex(arg(1)) is not { } index) return;
        var def = defs[index];
        if (def.Bones.Count > T6RagdollDef.MaxBones - 1)
        {
            messages.Add($"Ragdoll: Too many ragdoll bones, max {T6RagdollDef.MaxBones}");
            return;
        }
        static string Name(string text) => text.Length > 19 ? text[..19] : text;
        int parent = Atoi(arg(8));
        if (parent != -1 && def.Bones.Count <= parent)
        {
            messages.Add($"Ragdoll: Child bones must come after parent bones: {def.Bones.Count}");
            return;
        }
        string geomText = arg(10);
        T6RagdollGeom? geom = null;
        // Ragdoll_ReadGeomType: I_strnicmp(name, arg, strlen(name)), names none, box, brushmodel, cylinder, orientedbox, capsule.
        string[] geomNames = ["none", "box", "brushmodel", "cylinder", "orientedbox", "capsule"];
        for (int g = 0; g < geomNames.Length; ++g)
            if (geomText.StartsWith(geomNames[g], StringComparison.OrdinalIgnoreCase)) { geom = (T6RagdollGeom)g; break; }
        if (geom is null)
        {
            messages.Add($"Ragdoll: Unknown bone geom type {geomText}");
            return;
        }
        // argv 4 radius (+0x10), 5 cog lerp (+0x14), 6 mass (+0x18), 7 friction (+0x1c), 8 parent, 9 mirror, 10 geom, 11 buoyancy.
        float mass = Atof(arg(6));
        if (MathF.Abs(mass * DeltaMin) < MinMass)
        {
            messages.Add($"Ragdoll: Bone {def.Bones.Count} validation failed");
            return;
        }
        def.Bones.Add(new(Name(arg(2)), Name(arg(3)), Atof(arg(4)), Atof(arg(5)), mass, Atof(arg(7)), parent,
            Atoi(arg(9)) != 0, geom.Value, Atof(arg(11))));
    }

    // Ragdoll_BaseLerpBone_f: argc > 2; at most 9 per def.
    static void BaseLerp(T6RagdollDef[] defs, string[] argv, Func<int, string> arg, List<string> messages)
    {
        if (argv.Length <= 2 || DefIndex(arg(1)) is not { } index) return;
        var def = defs[index];
        if (def.BaseLerpBones.Count > T6RagdollDef.MaxBaseLerpBones - 1)
        {
            messages.Add($"Ragdoll: Too many base pose lerping bones, max {T6RagdollDef.MaxBaseLerpBones}");
            return;
        }
        string name = arg(2).Length > 19 ? arg(2)[..19] : arg(2);
        def.BaseLerpBones.Add(new(name, -1, Atoi(arg(3))));
    }

    // Ragdoll_Joint_f: argc > 3; the bone must exist and have a parent (bone 0 is refused); Ragdoll_ReadJointType.
    static void Joint(T6RagdollDef[] defs, string[] argv, Func<int, string> arg, List<string> messages)
    {
        if (argv.Length <= 3 || DefIndex(arg(1)) is not { } index) return;
        var def = defs[index];
        if (def.Joints.Count > T6RagdollDef.MaxJoints - 1)
        {
            messages.Add($"Ragdoll: Too many ragdoll joints, max {T6RagdollDef.MaxJoints}");
            return;
        }
        int bone = Atoi(arg(2)) & 0xff;
        if (bone >= def.Bones.Count)
        {
            messages.Add("Ragdoll: Joint referenced nonexistent bone");
            return;
        }
        if (bone == 0)
        {
            messages.Add("Ragdoll: Joint referenced bone with no parent (0)");
            return;
        }
        string[] jointNames = ["none", "hinge", "swivel"];
        int type = Array.FindIndex(jointNames, name => name.Equals(arg(3), StringComparison.OrdinalIgnoreCase));
        if (type < 0)
        {
            messages.Add($"Ragdoll: Unknown joint type {arg(3)}");
            return;
        }
        def.Joints.Add(new(bone, (T6RagdollJointType)type));
    }

    // Ragdoll_Limit_f: argc > 6; the joint must exist; at most 3 axes; Ragdoll_ReadAxis (x, y, z, a leading '-' negates);
    // the angles converted to radians and clamped to [-pi, pi].
    static void Limit(T6RagdollDef[] defs, string[] argv, Func<int, string> arg, List<string> messages)
    {
        if (argv.Length <= 6 || DefIndex(arg(1)) is not { } index) return;
        var def = defs[index];
        int joint = Atoi(arg(2));
        if (joint >= def.Joints.Count || joint < 0)
        {
            messages.Add($"Ragdoll: Angular limit added to nonexistent joint {joint}");
            return;
        }
        var target = def.Joints[joint];
        if (target.Limits.Count > 2)
        {
            messages.Add($"Ragdoll: Too many limit axes for joint {joint}, max 3");
            return;
        }
        string axisText = arg(3);
        bool negate = axisText.StartsWith('-');
        if (negate) axisText = axisText[1..];
        Vector3? axis = axisText.ToLowerInvariant() switch
        {
            "x" => Vector3.UnitX, "y" => Vector3.UnitY, "z" => Vector3.UnitZ, _ => null,
        };
        if (axis is null)
        {
            messages.Add($"Ragdoll: Unknown bone axis {axisText}");
            return;
        }
        float min = Math.Clamp(Atof(arg(5)) * DegreesToRadians, -MathF.PI, MathF.PI);
        float max = Math.Clamp(Atof(arg(6)) * DegreesToRadians, -MathF.PI, MathF.PI);
        target.Limits.Add((negate ? -axis.Value : axis.Value, min, max, Atof(arg(4))));
    }

    // Ragdoll_Selfpair_f: argc > 3; each bone index at most numBones (the retail check is `numBones < bone`).
    static void SelfPair(T6RagdollDef[] defs, string[] argv, Func<int, string> arg, List<string> messages)
    {
        if (argv.Length <= 3 || DefIndex(arg(1)) is not { } index) return;
        var def = defs[index];
        if (def.SelfPairs.Count > T6RagdollDef.MaxSelfPairs - 1)
        {
            messages.Add($"Ragdoll: Too many ragdoll self collision pairs, max {T6RagdollDef.MaxSelfPairs}");
            return;
        }
        int first = Atoi(arg(2)) & 0xff, second = Atoi(arg(3)) & 0xff;
        if (first > def.Bones.Count || second > def.Bones.Count) return;
        def.SelfPairs.Add((first, second));
    }
}

/// <summary>A rigid transform (position, rotation).</summary>
internal readonly record struct T6RagdollFrame(Vector3 Position, Quaternion Rotation);

/// <summary>A capsule in its body's frame: the segment from A to B, swept by Radius.</summary>
internal readonly record struct T6RagdollCapsule(Vector3 A, Vector3 B, float Radius);

/// <summary>One rigid body, attached to its bone by <see cref="BodyToBone"/> (the body frame relative to the bone).</summary>
internal sealed record T6RagdollBody(string Name, string Bone, T6RagdollFrame BodyToBone, T6RagdollCapsule Capsule,
    float Mass, float Friction, float Restitution);

/// <summary>One joint: the constraint frame in the parent's and in the child's body frame; per constraint axis (X, Y, Z)
/// the angular range in degrees and the friction torque (kg * unit^2 / s^2, world units).</summary>
internal sealed record T6RagdollConstraint(string Parent, string Child, T6RagdollFrame ParentFrame, T6RagdollFrame ChildFrame,
    Vector3 AngularMinDegrees, Vector3 AngularMaxDegrees, Vector3 Friction);

/// <summary>The physics description of a ragdoll definition bound to one skeleton.</summary>
internal sealed record T6RagdollPhysics(IReadOnlyList<T6RagdollBody> Bodies, IReadOnlyList<T6RagdollConstraint> Constraints,
    IReadOnlyList<(string First, string Second)> DisabledPairs);

/// <summary>A skeleton bone with its model-space bind pose (XModel baseMat).</summary>
internal readonly record struct T6RagdollSkeletonBone(string Name, Vector3 ModelTranslation, Quaternion ModelRotation);

internal static class T6RagdollPhysicsBuilder
{
    const float HalfLengthScale = 0.5f;          // DCONSThud_flash_period_offhand 00ad1a6c
    const float HeadExtension = 2.0f;            // DCONSTcg_hudLegacySplitscreenScale 00ad10b4 (ragdoll bone 3)
    const float HingeFrictionScale = 15.0f;      // ACTOR_NEAR_NODE_DIST 00abcc88
    const float SwivelTwistLimit = 1.2f;         // __real_bf99999a / __real_3f99999a, radians
    static readonly Quaternion QuatZRot = new(0f, 0f, 1f, 0f);   // quatZRot 00bc23b0

    /// <summary>
    /// The physics of <paramref name="def"/> on a skeleton, or null when one of its bones' p0 / p1 is not in the skeleton
    /// (Ragdoll_CreatePhysObj binds by name over the DObj: a model without the definition's bones, such as view hands,
    /// gets no ragdoll).
    /// </summary>
    internal static T6RagdollPhysics? Build(T6RagdollDef def, IReadOnlyList<T6RagdollSkeletonBone> skeleton)
    {
        if (!def.InUse) return null;
        var byName = new Dictionary<string, T6RagdollSkeletonBone>(StringComparer.OrdinalIgnoreCase);
        foreach (var bone in skeleton) byName.TryAdd(bone.Name, bone);
        int count = def.Bones.Count;
        var world = new T6RagdollFrame[count];
        var bodies = new T6RagdollBody[count];
        for (int i = 0; i < count; ++i)
        {
            var boneDef = def.Bones[i];
            if (boneDef.Geom != T6RagdollGeom.Capsule)
                throw new InvalidDataException($"ragdoll bone {i}: geometry {boneDef.Geom} is not the capsule Ragdoll_CreatePhysObj builds");
            if (!byName.TryGetValue(boneDef.P0, out var p0) || !byName.TryGetValue(boneDef.P1, out var p1)) return null;
            // Ragdoll_CopyMirrorQuat: dest = src * quatZRot (Hamilton product, src first).
            Quaternion bodyToBone = boneDef.Mirror ? QuatZRot : Quaternion.Identity;
            Quaternion rotation = boneDef.Mirror ? Hamilton(p0.ModelRotation, QuatZRot) : p0.ModelRotation;
            world[i] = new(p0.ModelTranslation, rotation);
            float half = Vector3.Distance(p0.ModelTranslation, p1.ModelTranslation) * HalfLengthScale + (i == 3 ? HeadExtension : 0f);
            Vector3 center = i == 0 ? new(0f, 0f, half) : new(half, 0f, 0f);
            var capsule = new T6RagdollCapsule(center - new Vector3(half, 0f, 0f), center + new Vector3(half, 0f, 0f), boneDef.Radius);
            bodies[i] = new(boneDef.P0, boneDef.P0, new(Vector3.Zero, bodyToBone), capsule, boneDef.Mass, boneDef.Friction, 0f);
        }
        var constraints = new List<T6RagdollConstraint>();
        foreach (var joint in def.Joints)
        {
            int child = joint.Bone, parent = def.Bones[child].ParentBone;
            if (parent < 0) continue;   // Ragdoll_Joint_f refuses bone 0; a later parentless bone has no parent body.
            var limits = joint.Limits.Count != 0 ? joint.Limits : [(Vector3.UnitZ, -MathF.PI / 2f, MathF.PI / 2f, 0f)];
            Quaternion axes = AxisFrame(limits.Select(l => l.Axis).ToArray());
            Vector3 min, max, friction = Vector3.Zero;
            if (joint.Type == T6RagdollJointType.Hinge)
            {
                // Phys_CreateHinge(axis 0, axisFriction[0] * 15, min[0], max[0]): the other two axes are fixed.
                min = new(Degrees(limits[0].Min), 0f, 0f);
                max = new(Degrees(limits[0].Max), 0f, 0f);
                friction = new(limits[0].Friction * HingeFrictionScale / T6RagdollConfig.DeltaMin, 0f, 0f);
            }
            else if (joint.Type == T6RagdollJointType.Swivel)
            {
                // Phys_CreateSwivel: twist about axis 0 within the clamped stops; each further axis limits the turn about it;
                // an axis without a limit is free. Phys_CreateSwivel takes no friction.
                float[] lo = [-180f, -180f, -180f], hi = [180f, 180f, 180f];
                lo[0] = Degrees(MathF.Max(limits[0].Min, -SwivelTwistLimit));
                hi[0] = Degrees(MathF.Min(limits[0].Max, SwivelTwistLimit));
                for (int a = 1; a < limits.Count; ++a) { lo[a] = Degrees(limits[a].Min); hi[a] = Degrees(limits[a].Max); }
                min = new(lo[0], lo[1], lo[2]);
                max = new(hi[0], hi[1], hi[2]);
            }
            else continue;   // RAGDOLL_JOINT_NONE: Ragdoll_CreatePhysJoints creates no joint.
            // The joint sits at the child body's origin; its axes are the limit axes in the child body's frame.
            var childFrame = new T6RagdollFrame(Vector3.Zero, axes);
            Quaternion inverseParent = Quaternion.Conjugate(world[parent].Rotation);
            Vector3 anchorInParent = Vector3.Transform(world[child].Position - world[parent].Position, inverseParent);
            Quaternion parentAxes = Quaternion.Normalize(Hamilton(inverseParent, Hamilton(world[child].Rotation, axes)));
            constraints.Add(new(bodies[parent].Name, bodies[child].Name, new(anchorInParent, parentAxes), childFrame, min, max, friction));
        }
        var pairs = def.SelfPairs.Select(p => (Math.Min(p.First, p.Second), Math.Max(p.First, p.Second))).ToHashSet();
        var disabled = new List<(string, string)>();
        for (int a = 0; a < count; ++a)
            for (int b = a + 1; b < count; ++b)
                if (!pairs.Contains((a, b))) disabled.Add((bodies[a].Name, bodies[b].Name));
        return new(bodies, constraints, disabled);
    }

    static float Degrees(float radians) => radians * (180f / MathF.PI);

    // The Hamilton product a * b (b applied first to a vector), as Ragdoll_CopyMirrorQuat writes it.
    static Quaternion Hamilton(Quaternion a, Quaternion b) => new(
        a.W * b.X + a.X * b.W + a.Y * b.Z - a.Z * b.Y,
        a.W * b.Y - a.X * b.Z + a.Y * b.W + a.Z * b.X,
        a.W * b.Z + a.X * b.Y - a.Y * b.X + a.Z * b.W,
        a.W * b.W - a.X * b.X - a.Y * b.Y - a.Z * b.Z);

    // The constraint frame whose X is limit axis 0, Y limit axis 1 (or a perpendicular), Z = X x Y.
    static Quaternion AxisFrame(Vector3[] axes)
    {
        Vector3 x = Vector3.Normalize(axes[0]);
        Vector3 y = axes.Length > 1 ? axes[1] : (MathF.Abs(x.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitX);
        y = Vector3.Normalize(y - Vector3.Dot(y, x) * x);
        Vector3 z = Vector3.Cross(x, y);
        var basis = new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(basis));
    }
}
