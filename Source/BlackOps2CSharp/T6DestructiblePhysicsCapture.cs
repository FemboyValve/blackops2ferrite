using System.Numerics;
using Ferrite.Managed;
using T6.Content.Loader;

namespace T6.Game;

// Immutable source captures for create_gjk_geom(XModel), 0073d220, and
// CG_DestructibleBreakPiece, 0072b020. Zone pointers never survive capture.
internal static class T6DestructiblePhysicsCapture
{
    internal enum Kind { Convex, Cylinder }
    internal sealed record Geometry(Kind Type, IReadOnlyList<Vector3> Points,
        Matrix4x4 LocalToModel, float HalfHeight, float Radius, uint Contents);
    internal sealed record Preset(string Name, uint Flags, float Mass, float Bounce,
        float Friction, float BulletForceScale, float ExplosiveForceScale,
        float Spread, float UpwardVelocity, int CanFloat, float GravityScale,
        Vector3 CenterOfMassOffset, Vector3 BuoyancyMin, Vector3 BuoyancyMax,
        string SndAliasPrefix = "");
    internal sealed record Model(string Name, uint Contents, IReadOnlyList<Geometry> Geometry,
        Preset Physics, bool UsedAuthoredBoundsFallback);
    internal readonly record struct Break(int Stage, int NextStage);
    internal readonly record struct BodyProperties(Vector3 BoundsMinimum, Vector3 BoundsMaximum,
        Vector3 CenterOfMass, Vector3 Inertia);

    internal static BodyProperties Properties(Model model)
    {
        if (model.Geometry.Count == 0 || !float.IsFinite(model.Physics.Mass) || model.Physics.Mass <= 0)
            throw new InvalidDataException("Debris body requires positive authored mass and collision geometry.");
        var minimum = new Vector3(float.PositiveInfinity);
        var maximum = new Vector3(float.NegativeInfinity);
        foreach (var geometry in model.Geometry)
        {
            if (geometry.Type == Kind.Convex)
            {
                foreach (Vector3 point in geometry.Points)
                {
                    Vector3 transformed = Vector3.Transform(point, geometry.LocalToModel);
                    minimum = Vector3.Min(minimum, transformed); maximum = Vector3.Max(maximum, transformed);
                }
            }
            else
            {
                // gjk_cylinder_t::calc_aabb (0073b780) unions endpoint spheres.
                // This conservative retail AABB also drives COM and inertia, even
                // though the actual cylinder support has flat caps.
                Vector3 axis = new(geometry.LocalToModel.M11, geometry.LocalToModel.M12, geometry.LocalToModel.M13);
                Vector3 first = geometry.LocalToModel.Translation + geometry.HalfHeight * axis;
                Vector3 second = geometry.LocalToModel.Translation - geometry.HalfHeight * axis;
                var radius = new Vector3(geometry.Radius);
                minimum = Vector3.Min(minimum, Vector3.Min(first - radius, second - radius));
                maximum = Vector3.Max(maximum, Vector3.Max(first + radius, second + radius));
            }
        }
        Vector3 dimensions = maximum - minimum;
        Vector3 inertia = Inertia(dimensions, model.Physics.Mass);
        return new(minimum, maximum, (minimum + maximum) * .5f + model.Physics.CenterOfMassOffset, inertia);
    }

    internal static Vector3 Inertia(Vector3 dimensions, float mass)
    {
        // Full paired helper: server00902da0/client00a0b9c0. x87 PC53 keeps
        // double intermediates until each explicit fstp float. In particular,
        // squared dimensions are rounded BEFORE multiplying by the volume factor.
        float volume = (float)((double)dimensions.X * dimensions.Y * dimensions.Z);
        double constant = BitConverter.Int64BitsToDouble(unchecked((long)0x3fb5555560000000));
        float factor = (float)((double)dimensions.X * constant * dimensions.Y * dimensions.Z);
        float xx = (float)((double)factor * (float)((double)dimensions.X * dimensions.X));
        float yy = (float)((double)(float)((double)dimensions.Y * dimensions.Y) * factor);
        float zz = (float)((double)factor * (float)((double)dimensions.Z * dimensions.Z));
        float scale = mass / volume; // Phys_CreateBodyFromState final SSE divss.
        Vector3 inertia = new(scale * (zz + yy), (xx + zz) * scale, (xx + yy) * scale);
        if (!float.IsFinite(volume) || volume <= 0 || !float.IsFinite(inertia.X) || !float.IsFinite(inertia.Y) || !float.IsFinite(inertia.Z))
            throw new InvalidDataException("Debris collision bounds produce invalid body inertia.");
        return inertia;
    }

    internal static IReadOnlyList<Break> Transitions(XMemory memory, uint piece, int oldStage, int newStage)
    {
        if (oldStage is < 0 or > 5 || newStage is < 0 or > 5)
            throw new InvalidDataException("Invalid destructible stage transition.");
        if (oldStage == 5 || newStage <= oldStage) return Array.Empty<Break>();
        int stop = newStage;
        if (newStage == 5)
        {
            stop = 0;
            while (stop < 5 && memory.U16(piece + (uint)(stop * L.DestructibleStage.Size + L.DestructibleStage.showBone)) != 0) ++stop;
        }
        var breaks = new List<Break>();
        for (int current = oldStage; current < stop; ++current)
            breaks.Add(new(current, current == stop - 1 && newStage == 5 ? 5 : current + 1));
        return breaks.AsReadOnly();
    }

    // fallbackPreset: DynEntCl_CreateEntityModel (recomp Game/Client/src/Misc/DynEntity_client.cpp:783-860) takes the model's own PhysPreset, else the
    // caller's (param_7); without either the capture refuses, as before.
    internal static Model CaptureModel(XMemory memory, uint model, uint brushMask = 0x280ec93, Preset? fallbackPreset = null)
    {
        if (model == 0) throw new ArgumentException("A debris XModel is required.", nameof(model));
        uint preset = memory.U32(model + L.XModel.physPreset);
        if (preset == 0 && fallbackPreset is null) throw new InvalidDataException("Authored debris XModel has no PhysPreset.");
        uint contents = memory.U32(model + L.XModel.contents);
        uint map = memory.U8(model + L.XModel.numCollmaps) == 0 ? 0 : memory.U32(model + L.XModel.collmaps);
        uint list = map == 0 ? 0 : memory.U32(map + L.Collmap.geomList);
        var output = new List<Geometry>();
        bool seen = false;
        if (list != 0)
        {
            uint count = memory.U32(list + L.PhysGeomList.count);
            uint geoms = memory.U32(list + L.PhysGeomList.geoms);
            if (count > 64 || count != 0 && geoms == 0)
                throw new InvalidDataException("Debris collision geometry exceeds the admitted compound capacity.");
            for (uint index = 0; index < count; ++index)
            {
                uint geom = checked(geoms + index * L.PhysGeomInfo.Size);
                uint brush = memory.U32(geom + L.PhysGeomInfo.brush);
                if (brush != 0)
                {
                    uint brushContents = memory.U32(brush + L.BrushWrapper.contents);
                    if ((brushContents & brushMask) == 0) continue;
                    seen = true;
                    if (memory.U32(brush + L.BrushWrapper.numsides) == 0)
                        output.Add(Box(ReadVector(memory, brush + L.BrushWrapper.mins), ReadVector(memory, brush + L.BrushWrapper.maxs), Matrix4x4.Identity, brushContents));
                    else
                    {
                        int vertices = memory.I32(brush + L.BrushWrapper.numverts);
                        uint points = memory.U32(brush + L.BrushWrapper.verts);
                        if (vertices is < 4 or > 256 || points == 0)
                            throw new InvalidDataException("Authored debris brush has invalid convex vertices.");
                        var copied = new Vector3[vertices];
                        for (int vertex = 0; vertex < vertices; ++vertex) copied[vertex] = ReadVector(memory, checked(points + (uint)(vertex * 12)));
                        // Brush support uses the captured points directly: no PhysGeom orientation/offset.
                        output.Add(new(Kind.Convex, Array.AsReadOnly(copied), Matrix4x4.Identity, 0, 0, brushContents));
                    }
                }
                else
                {
                    seen = true;
                    Vector3 dimensions = ReadVector(memory, geom + L.PhysGeomInfo.halfLengths);
                    Matrix4x4 transform = ReadTransform(memory, geom);
                    if (memory.I32(geom + L.PhysGeomInfo.type) == 1)
                    {
                        // The original chooses AABB when all three orientation rows are degenerate.
                        // CoDMPServer_s_PC.exe 00abcc50, ACTOR_DEFAULT_FOV_COS = float bits 3c23d70a.
                        if (RowLengthSquared(transform, 0) <= .01f && RowLengthSquared(transform, 1) <= .01f && RowLengthSquared(transform, 2) <= .01f)
                            transform = Matrix4x4.CreateTranslation(transform.Translation);
                        output.Add(Box(-dimensions, dimensions, transform, contents));
                    }
                    else
                    {
                        if (dimensions.X <= 0 || dimensions.Y <= 0)
                            throw new InvalidDataException("Authored debris cylinder dimensions must be positive.");
                        // Cylinder support has direction=0: exact local X axis, not a polygon approximation.
                        output.Add(new(Kind.Cylinder, Array.Empty<Vector3>(), transform, dimensions.X, dimensions.Y, contents));
                    }
                }
            }
        }
        if (!seen)
        {
            Vector3 minimum = ReadVector(memory, model + L.XModel.mins), maximum = ReadVector(memory, model + L.XModel.maxs);
            if (minimum.X == maximum.X || minimum.Y == maximum.Y || minimum.Z == maximum.Z)
                throw new NotSupportedException("Degenerate retail fallback bounds require authenticated fallback constants.");
            output.Add(Box(minimum, maximum, Matrix4x4.Identity, contents));
        }
        return new(memory.CString(memory.U32(model + L.XModel.name)), contents, output.AsReadOnly(), preset == 0 ? fallbackPreset! : CapturePreset(memory, preset), !seen);
    }

    internal static Preset CapturePreset(XMemory memory, uint address)
    {
        float Read(int offset) { float value = memory.F32(address + (uint)offset); if (!float.IsFinite(value)) throw new InvalidDataException("PhysPreset contains a nonfinite property."); return value; }
        uint sndPrefixPtr = memory.U32(address + L.PhysPreset.sndAliasPrefix);
        string sndAliasPrefix = sndPrefixPtr != 0 ? memory.CString(sndPrefixPtr) : "";
        return new(memory.CString(memory.U32(address + L.PhysPreset.name)), memory.U32(address + L.PhysPreset.flags),
            Read(L.PhysPreset.mass), Read(L.PhysPreset.bounce), Read(L.PhysPreset.friction),
            Read(L.PhysPreset.bulletForceScale), Read(L.PhysPreset.explosiveForceScale),
            Read(L.PhysPreset.piecesSpreadFraction), Read(L.PhysPreset.piecesUpwardVelocity),
            memory.I32(address + L.PhysPreset.canFloat), Read(L.PhysPreset.gravityScale),
            ReadVector(memory, address + L.PhysPreset.centerOfMassOffset),
            ReadVector(memory, address + L.PhysPreset.buoyancyBoxMin), ReadVector(memory, address + L.PhysPreset.buoyancyBoxMax),
            sndAliasPrefix);
    }

    // SDK22 admits exact convex geometry only. Callers must preflight before publishing
    // a break; typed cylinders remain intact for the generic primitive capability.
    internal static IReadOnlyList<WorldPhysicsHull> ConvexHulls(Model model)
    {
        if (model.Geometry.Any(geometry => geometry.Type == Kind.Cylinder))
            throw new NotSupportedException("Exact authored debris cylinders require compound primitive physics capture.");
        if (model.Geometry.Count == 0) throw new InvalidDataException("All authored debris geometry was filtered from collision.");
        return Array.AsReadOnly(model.Geometry.Select(geometry => new WorldPhysicsHull(geometry.Points.ToArray(), geometry.LocalToModel)).ToArray());
    }

    static Geometry Box(Vector3 min, Vector3 max, Matrix4x4 transform, uint contents)
    {
        if (min.X >= max.X || min.Y >= max.Y || min.Z >= max.Z) throw new InvalidDataException("Invalid authored debris box.");
        var points = new Vector3[8];
        for (int corner = 0; corner < 8; ++corner) points[corner] = new((corner & 1) == 0 ? min.X : max.X, (corner & 2) == 0 ? min.Y : max.Y, (corner & 4) == 0 ? min.Z : max.Z);
        return new(Kind.Convex, Array.AsReadOnly(points), transform, 0, 0, contents);
    }
    static Matrix4x4 ReadTransform(XMemory memory, uint geom)
    {
        Vector3 x = ReadVector(memory, geom + L.PhysGeomInfo.orientation), y = ReadVector(memory, geom + L.PhysGeomInfo.orientation + 12), z = ReadVector(memory, geom + L.PhysGeomInfo.orientation + 24), offset = ReadVector(memory, geom + L.PhysGeomInfo.offset);
        return new(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, offset.X, offset.Y, offset.Z, 1);
    }
    static float RowLengthSquared(Matrix4x4 matrix, int index) => index switch { 0 => matrix.M11 * matrix.M11 + matrix.M12 * matrix.M12 + matrix.M13 * matrix.M13, 1 => matrix.M21 * matrix.M21 + matrix.M22 * matrix.M22 + matrix.M23 * matrix.M23, _ => matrix.M31 * matrix.M31 + matrix.M32 * matrix.M32 + matrix.M33 * matrix.M33 };
    static Vector3 ReadVector(XMemory memory, uint address)
    {
        var value = new Vector3(memory.F32(address), memory.F32(address + 4), memory.F32(address + 8));
        if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || !float.IsFinite(value.Z)) throw new InvalidDataException("Authored debris geometry contains a nonfinite vector.");
        return value;
    }
}
