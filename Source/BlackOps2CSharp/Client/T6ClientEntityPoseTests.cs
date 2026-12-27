using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;

namespace T6.Game;

internal static class T6ClientEntityPoseTests
{
    [HudSuite("client-entity-link-matrix")]
    static void RetailMatrix(T6HudRig rig)
    {
        string? path = null;
        for (string? directory = Directory.GetCurrentDirectory(); directory != null && path == null;
            directory = Path.GetDirectoryName(directory))
            foreach (string relative in new[] { "Tests/ViewOracle/Data/client_entity_link_matrix.json",
                "projects/BlackOps2CSharp/Tests/ViewOracle/Data/client_entity_link_matrix.json" })
            {
                string candidate = Path.Combine(directory, relative);
                if (File.Exists(candidate)) { path = candidate; break; }
            }
        if (path == null) throw new FileNotFoundException("Missing unchanged client linked pose matrix oracle.");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        rig.CheckEqual(document.RootElement.GetProperty("hooks").GetArrayLength(), 0, "retail matrix oracle has no hooks");
        rig.CheckEqual(document.RootElement.GetProperty("patches").GetArrayLength(), 0, "retail matrix oracle has no patches");
        foreach (var row in document.RootElement.GetProperty("cases").EnumerateArray())
        {
            float[] Read(string key) => row.GetProperty(key).EnumerateArray().Select(x =>
                BitConverter.Int32BitsToSingle(unchecked((int)x.GetUInt32()))).ToArray();
            var result = new float[12];
            T6MissilePresentation.Multiply43(Read("leftBits"), Read("rightBits"), result);
            int index = 0;
            foreach (var expected in row.GetProperty("resultBits").EnumerateArray())
                rig.CheckEqual(unchecked((uint)BitConverter.SingleToInt32Bits(result[index++])), expected.GetUInt32(),
                    "unchanged client linked matrix scalar ordering");
        }
    }

    [HudSuite("client-ordinary-entity-pose")]
    static void SourceBranches(T6HudRig rig)
    {
        // CG_CalcEntityLerpPositions: type10+nonmissile takes interpolation,
        // not CG_CalcEntityPhysicsPositions. Different bases prove both states
        // are used rather than a query-time trajectory-base fallback.
        var previous = State(6, 10, new(10, 20, 30), new(350, 0, 0));
        var next = State(6, 10, new(30, 60, 90), new(10, 0, 0));
        var entity = new T6MissilePresentation.Entity(previous, 100)
        { Current = next, CurrentTime = 200 };
        var pose = T6ClientEntityPose.Interpolate(entity, .25f, _ => throw new InvalidOperationException("Stationary branch must not query gravity."));
        rig.CheckEqual(pose.Origin, new Vector3(15, 30, 45), "ordinary type10 interpolates both snapshot bases");
        rig.Check(MathF.Abs(pose.Angles.X - 355) < .0001f, "ordinary interpolation wraps authored angles across360");
        pose = T6ClientEntityPose.Interpolate(entity, 1.5f, _ => 800);
        rig.CheckEqual(pose.Origin, new Vector3(40, 80, 120), "source frameInterpolation is not silently clamped");
        bool rejected = false;
        entity.Current = State(4, 10, Vector3.Zero, Vector3.Zero);
        try { T6ClientEntityPose.Interpolate(entity, .5f, _ => 800); }
        catch (InvalidOperationException) { rejected = true; }
        rig.Check(rejected, "ordinary evaluator cannot consume missile physics ownership");

        var parent = T6ClientEntityPose.Frame(new(100, 200, 300), new(0, 90, 0));
        pose = T6ClientEntityPose.Link(new(10, 0, 0), new(0, 30, 0), parent);
        rig.Check(Vector3.Distance(pose.Origin, new(100, 210, 300)) < .0001f,
            "source link deltas rotate around evaluated parent world origin");
        rig.Check(MathF.Abs(pose.Angles.Y - 120) < .0001f, "source linked angle composes local and parent rotations");
        var tag = T6ClientEntityPose.Frame(new(7, 11, 13), new(0, 180, 0));
        pose = T6ClientEntityPose.Link(new(3, 0, 0), Vector3.Zero, tag);
        rig.Check(Vector3.Distance(pose.Origin, new(4, 11, 13)) < .0001f,
            "world tag matrix is composed directly without adding parent origin twice");
        pose = T6ClientEntityPose.Link(new(3, 5, 7), Vector3.Zero, T6FxEvaluation.Orientation.Identity);
        rig.CheckEqual(pose.Origin, new Vector3(3, 5, 7),
            "CG_GetTagMatrix missing-tag identity world branch retains genuine local offset");
    }

    static T6MissilePresentation.State State(int type, byte trajectory, Vector3 origin, Vector3 angles)
    {
        byte[] image = new byte[GL.entityState_s.Size];
        BinaryPrimitives.WriteInt16LittleEndian(image.AsSpan(GL.entityState_s.eType), checked((short)type));
        int pos = GL.entityState_s.lerp + GL.LerpEntityState.pos;
        int apos = GL.entityState_s.lerp + GL.LerpEntityState.apos;
        image[pos] = trajectory; image[apos] = 0;
        Write(pos + 12, origin); Write(apos + 12, angles);
        return new(71, 9, image, false, -1, null);
        void Write(int offset, Vector3 value)
        {
            for (int axis = 0; axis < 3; ++axis)
                BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(offset + axis * 4),
                    BitConverter.SingleToInt32Bits(value[axis]));
        }
    }
}
