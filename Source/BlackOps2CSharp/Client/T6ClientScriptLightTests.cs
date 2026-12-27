using System.Buffers.Binary;
using System.Numerics;
using Ferrite.Managed;
using T6.Content.Gsc;

namespace T6.Game;

internal static class T6ClientScriptLightTests
{
    // The client script lights (T6ClientScriptLights.cs): makelight and the light setters / getters over a client
    // entity and the level's compiled primary lights, the prevState copy of the snapshot transition, and
    // CG_PrimaryLight's per-frame values.
    [HudSuite("client-script-lights")]
    static void Lights(T6HudRig rig)
    {
        using var f = new T6ClientScriptEntityTests.Fixture(rig);
        var world = f.World;
        var instance = f.Instance;
        int count = world.ComPrimaryLightCount(0);
        // The map's script-controllable lights: the structs _lights::init_lights collects (classname "light").
        int lightStructs = T6ClientScriptStructs.ReadEntities(rig.Game.CM_EntityString()).Count(fields =>
            fields.Any(field => field.Key.Equals("classname", StringComparison.OrdinalIgnoreCase) && field.Value == "light"));
        Console.WriteLine($"client-script-lights: {count} compiled primary lights, {lightStructs} \"light\" structs in the map's entity string " +
            "(_lights::init_lights makes one script light per struct)");
        rig.Check(count >= 2, "the level has compiled primary lights (0 none, 1 the sun)");
        f.Admit();

        // A compiled light with a radius (a spot or omni light); the rig's map may have none.
        int index = Enumerable.Range(0, count).FirstOrDefault(i => world.ComPrimaryLight(i, 0).Radius > 0f, -1);
        if (index < 0) index = count - 1;
        var compiled = world.ComPrimaryLight(index, 0);
        int number = f.Spawn(1, 2, 3);
        var entity = world.FakeEntities.FindEntity(number)!;
        rig.CheckEqual(f.Error(() => f.On(0x007c3510, number)), "Function can only be called on a 'light' entity", "a light getter on a plain entity");
        rig.CheckEqual(f.Error(() => f.On(0x007c3310, number)), "Function can only be called on a 'light' entity.", "getlightcolor's own error text");

        f.On(0x007c3120, number, index);
        float max = MathF.Max(compiled.Color.X, MathF.Max(compiled.Color.Y, compiled.Color.Z));
        var image = entity.Image;
        rig.CheckEqual(BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.eType)), (short)10, "makelight makes the entity a primary light");
        rig.CheckEqual(T6ClientScriptLightBuiltins.LightIndex(image), index, "makelight stores the primary light index");
        rig.Check((BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags)) & 0x20) != 0, "the light entity is not drawn (eFlags 0x20)");
        rig.Check(entity.Origin == compiled.Origin, "the entity takes the compiled light's origin");
        Span<float> negated = stackalloc float[3] { -compiled.Dir.X, -compiled.Dir.Y, -compiled.Dir.Z }, angles = stackalloc float[3];
        GscVmMath.vectoangles(negated, angles);
        rig.Check(entity.Angles == new Vector3(angles[0], angles[1], angles[2]), "the entity faces along the negated light direction");
        rig.CheckEqual(Float(f.On(0x007c3510, number)), max, "getlightintensity is the largest colour channel");
        rig.CheckEqual(Float(f.On(0x007c36c0, number)), compiled.Radius, "getlightradius is the compiled radius");
        rig.CheckEqual(Int(f.On(0x007c3ce0, number)), compiled.Exponent, "getlightexponent is the compiled exponent");
        var color = Vector(f.On(0x007c3310, number));
        var u = T6ClientScriptLightBuiltins.LightState(image).ToArray();
        rig.Check(color == new Vector3(u[0] * 0.003921569f, u[1] * 0.003921569f, u[2] * 0.003921569f), "getlightcolor unpacks the colour bytes (byte * 1/255)");
        if (max > 0f)
            rig.Check(u[0] == Pack(compiled.Color.X / max) && u[1] == Pack(compiled.Color.Y / max) && u[2] == Pack(compiled.Color.Z / max),
                "makelight packs the colour normalised by its largest channel");
        else rig.Check(u[0] == 255 && u[1] == 255 && u[2] == 255, "a black compiled light is white at intensity 0");
        rig.CheckEqual(Float(f.On(0x007c39b0, number)), MathF.Acos(compiled.CosHalfFovOuter) * 2f * 57.2957764f, "getlightfovouter");
        rig.CheckEqual(Float(f.On(0x007c38e0, number)), MathF.Acos(compiled.CosHalfFovInner) * 2f * 57.2957764f, "getlightfovinner");

        // Byte4PackRgba (00589270).
        byte[] packed = new byte[4];
        T6ClientScriptLightBuiltins.PackRgba(1f, 0.5f, -1f, 2f, packed);
        rig.Check(packed is [255, 128, 0, 255], "Byte4PackRgba rounds to nearest even and clamps to 0..255");
        T6ClientScriptLightBuiltins.PackRgba(0.25f, 0f, float.NaN, -3f, packed);
        rig.Check(packed is [64, 0, 0, 0], "Byte4PackRgba: 63.75 -> 64, NaN (the integer indefinite) -> 0, negative alpha -> 0");

        // intensity
        f.On(0x007c35d0, number, 0.5f);
        rig.CheckEqual(Float(f.On(0x007c3510, number)), 0.5f, "setlightintensity");
        f.On(0x007c35d0, number, -0.0005f);
        rig.CheckEqual(Float(f.On(0x007c3510, number)), 0f, "an intensity just below 0 stores 0 without an error");
        rig.CheckEqual(f.Error(() => f.On(0x007c35d0, number, -1f)), "intensity must be >= 0", "setlightintensity rejects a negative value");
        // radius
        f.On(0x007c3780, number, compiled.Radius * 0.5f);
        rig.CheckEqual(Float(f.On(0x007c36c0, number)), compiled.Radius * 0.5f, "setlightradius below the compiled radius");
        f.On(0x007c3780, number, compiled.Radius + 0.0005f);
        rig.CheckEqual(Float(f.On(0x007c36c0, number)), compiled.Radius, "a radius within 0.001 above the compiled one stores the compiled radius");
        rig.CheckEqual(f.Error(() => f.On(0x007c3780, number, compiled.Radius + 1f)),
            $"radius must be less than the bsp radius ({GscCrt.FormatG(compiled.Radius)})", "setlightradius rejects a larger radius");
        rig.CheckEqual(f.Error(() => f.On(0x007c3780, number, -1f)), "radius must be >= 0", "setlightradius rejects a negative radius");
        f.On(0x007c3780, number, 0f);
        rig.CheckEqual(Float(f.On(0x007c36c0, number)), 0f, "radius 0");
        f.On(0x007c3780, number, compiled.Radius);
        // colour and exponent
        f.On(0x007c3d90, number, 7);
        f.On(0x007c3430, number, new float[] { 1f, 0.5f, 0f });
        rig.Check(Vector(f.On(0x007c3310, number)) == new Vector3(255 * 0.003921569f, 128 * 0.003921569f, 0f), "setlightcolor packs the colour");
        rig.CheckEqual(Int(f.On(0x007c3ce0, number)), 7, "setlightexponent; setlightcolor keeps the exponent byte");
        rig.CheckEqual(f.Error(() => f.On(0x007c3d90, number, 101)), "exponent must be in the range from 0 to 100", "setlightexponent range");
        // fov
        rig.CheckEqual(f.Error(() => f.On(0x007c3a80, number, 0.5f)), "outer fov must be in the range of 1 to 136", "setlightfovrange lower bound");
        rig.CheckEqual(f.Error(() => f.On(0x007c3a80, number, 136.5f)), "outer fov must be in the range of 1 to 136", "setlightfovrange upper bound");
        float compiledOuterFov = MathF.Acos(compiled.CosHalfFovOuter) * 2f * 57.2957764f;
        if (compiledOuterFov > 4f && compiledOuterFov < 130f)
        {
            float outer = compiledOuterFov * 0.5f;
            float cosOuter = SpawnLibm.cosf(outer * GscBuiltinsCommon.DEG2RAD * 0.5f);
            f.On(0x007c3a80, number, outer);
            var state = T6ClientScriptLightBuiltins.LightState(image);
            rig.CheckEqual(BitConverter.ToSingle(state[0xc..]), cosOuter, "a narrower outer fov stores its half-angle cosine");
            rig.CheckEqual(BitConverter.ToSingle(state[0x10..]), compiled.CosHalfFovInner - (cosOuter + 0.001f) >= 0f ? cosOuter + 0.001f : compiled.CosHalfFovInner,
                "without an inner fov the inner cosine is the compiled one bounded by outer + 0.001");
            f.On(0x007c3a80, number, outer, outer * 0.5f);
            float cosInner = SpawnLibm.cosf(outer * 0.5f * GscBuiltinsCommon.DEG2RAD * 0.5f);
            rig.CheckEqual(BitConverter.ToSingle(T6ClientScriptLightBuiltins.LightState(image)[0x10..]), cosInner, "an inner fov stores its half-angle cosine");
            rig.CheckEqual(f.Error(() => f.On(0x007c3a80, number, outer, outer + 1f)), "inner fov must be in the range of 0 to outer fov", "the inner fov is at most the outer fov");
            rig.CheckEqual(f.Error(() => f.On(0x007c3a80, number, compiledOuterFov + 4f)),
                "outer fov cannot be larger than the fov when the map was compiled", "the outer fov is at most the compiled one");
        }

        // CG_PrimaryLight: prevState is makelight's until a snapshot transition copies nextState over it.
        var cg = rig.ClientEngine.cgArray!;
        cg.snap = new() { serverTime = 1000 }; cg.nextSnap = new() { serverTime = 1050 };
        f.On(0x007c35d0, number, 0.5f);
        f.On(0x007c3430, number, new float[] { 1f, 1f, 1f });
        f.SetClientTime(1025);
        rig.CheckEqual(world.FrameInterpolation(), 0.5f, "cg.frameInterpolation between the two snapshots");
        world.ProcessClientScriptEntities(f.Runtime);
        rig.Check(world.ScriptPrimaryLights.TryGetValue(index, out var light), "CG_ProcessFakeEntity runs CG_PrimaryLight for the light entity");
        float prevR = u[0] * 0.003921569f * max, nextR = 255 * 0.003921569f * 0.5f;
        rig.CheckEqual(light.Color.X, (nextR - prevR) * 0.5f + prevR, "the colour blends prevState * intensity towards nextState * intensity");
        rig.CheckEqual(light.Radius, compiled.Radius, "the radius blends prevState towards nextState");
        rig.CheckEqual(light.Exponent, (int)((float)(7 - compiled.Exponent) * 0.5f) + compiled.Exponent, "the exponent blend truncates");
        rig.Check((light.Dir == null) == !(compiled.RotationLimit < 1f) && (light.Origin == null) == !(0f < compiled.TranslationLimit),
            "direction and origin are written only for a light with a rotation / translation limit");
        f.Admit();   // CG_TransitionSnapshot: prevState = nextState.lerp
        cg.snap = new() { serverTime = 1000 }; cg.nextSnap = new() { serverTime = 1050 };
        f.SetClientTime(1025);
        world.ProcessClientScriptEntities(f.Runtime);
        light = world.ScriptPrimaryLights[index];
        rig.CheckEqual(light.Color.X, nextR, "after the transition both states agree");
        rig.CheckEqual(light.Exponent, 7, "the exponent after the transition");

        // The evaluation itself, on a synthetic compiled light that may rotate and translate.
        var free = new T6ClientScriptWorld.CompiledLight(4, Vector3.One, new(1, 0, 0), new(100, 0, 0), 300f, 0.5f, 0.9f, -1f, 50f);
        byte[] moved = (byte[])image.Clone();
        WriteVector(moved, GL.entityState_s.lerp + GL.LerpEntityState.apos + GL.trajectory_t.trBase, new(0, 90, 0));
        WriteVector(moved, GL.entityState_s.lerp + GL.LerpEntityState.pos + GL.trajectory_t.trBase, new(100, 200, 0));
        byte[] previous = new byte[GL.LerpEntityState.Size];
        moved.AsSpan(GL.entityState_s.lerp, GL.LerpEntityState.Size).CopyTo(previous);
        var result = T6ClientScriptWorld.EvaluatePrimaryLight(moved, previous, free, 0, 2f, _ => 0f);
        rig.Check(result.Dir is { } dir && MathF.Abs(dir.X) < 1e-6f && dir.Y == -1f && dir.Z == 0f, "the direction is the negated forward vector of the entity's angles");
        rig.Check(result.Origin == new Vector3(100, 50, 0), "the origin is clamped to translationLimit from the compiled origin");
        rig.CheckEqual(result.Radius, BitConverter.ToSingle(T6ClientScriptLightBuiltins.LightState(moved)[8..]), "an interpolation above 1 uses 1 for the radius");
        var cone = free with { RotationLimit = 0.5f };
        result = T6ClientScriptWorld.EvaluatePrimaryLight(moved, previous, cone, 0, 0f, _ => 0f);
        rig.Check(result.Dir is { } clamped && MathF.Abs(Vector3.Dot(clamped, cone.Dir) - 0.5f) < 1e-5f && MathF.Abs(clamped.Length() - 1f) < 1e-5f,
            "CG_ClampPrimaryLightDir brings the direction onto the rotation limit cone");

        // CG_PrimaryLight against the retail routine (t6mp 0079fa80 in unicorn), bit for bit.
        ReplayOracle(rig);
        // The consumer: refdef.primaryLights -> keyed overrides of the world-record lights.
        PublicationChecks(rig);
        // The live slot through the publication, over an authored light standing for G-B6a's record of this light.
        f.On(0x007c35d0, number, 0.25f);
        f.Admit();
        cg.snap = new() { serverTime = 1000 }; cg.nextSnap = new() { serverTime = 1050 };
        f.SetClientTime(1025);
        world.ProcessClientScriptEntities(f.Runtime);
        var authoredLight = new WorldLightDescription
        {
            Kind = WorldLightKind.Point, Position = compiled.Origin, LinearColor = compiled.Color,
            AttenuationRadius = compiled.Radius > 0f ? compiled.Radius : 1f, Mobility = WorldLightMobility.Stationary,
            StableId = (ulong)index,
        };
        var liveSink = new RecordingSink([authoredLight]);
        using (var live = new T6PrimaryLightPublication(liveSink, () => world.ScriptPrimaryLights, _ => { }))
        {
            live.PublishPrimaryLights();
            var slot = world.ScriptPrimaryLights[index];
            rig.CheckEqual(liveSink.Adds, 1, "the script-driven slot is published as one keyed override");
            rig.Check(liveSink.Lights.Count == 1 && liveSink.Lights[0].Value.StableId == (ulong)index &&
                liveSink.Lights[0].Value.LinearColor == slot.Color, "the override carries the slot's stable id and refdef colour");
            live.PublishPrimaryLights();
            rig.CheckEqual(live.PrimaryLightCalls, 1, "an unchanged slot is not re-published the next frame");
        }
        rig.Check(liveSink.Lights.All(light => light.Disposed), "the cgame's release disposes its overrides");

        // The entity leaves: its prevState goes with it.
        f.On(0x007c28e0, number);
        f.Admit();
        world.ProcessClientScriptEntities(f.Runtime);
        rig.Check(world.FakeEntities.FindEntity(number) == null, "delete frees the light entity at the next transition");

        // Packet ET_PRIMARY_LIGHT (eType 10) entities: intensity 0 -> 1 -> 0, snapshot transitions, stale removal, and publication.
        PacketPrimaryLightChecks(rig, f, index, compiled);
        // Linked client primary light (CG_LinkTransformForEntity before CG_PrimaryLight).
        LinkedPrimaryLightChecks(rig, f, index);

        static byte Pack(float channel) { byte[] to = new byte[4]; T6ClientScriptLightBuiltins.PackRgba(channel, 0, 0, 0, to); return to[0]; }
        static void WriteVector(byte[] to, int at, Vector3 value)
        {
            BitConverter.TryWriteBytes(to.AsSpan(at), value.X); BitConverter.TryWriteBytes(to.AsSpan(at + 4), value.Y);
            BitConverter.TryWriteBytes(to.AsSpan(at + 8), value.Z);
        }
        float Float(VariableValue value) { rig.CheckEqual(value.type, VarType.VAR_FLOAT, "the builtin returns a float"); return BitConverter.UInt32BitsToSingle(value.u); }
        int Int(VariableValue value) { rig.CheckEqual(value.type, VarType.VAR_INTEGER, "the builtin returns an integer"); return unchecked((int)value.u); }
        Vector3 Vector(VariableValue value)
        {
            rig.CheckEqual(value.type, VarType.VAR_VECTOR, "the builtin returns a vector");
            return new(GscVariable.VectorComponent(instance, value.u, 0), GscVariable.VectorComponent(instance, value.u, 1), GscVariable.VectorComponent(instance, value.u, 2));
        }
    }

    // T6ClientPrimaryLightOracle rows (Tests/ViewOracle/client_primary_light_oracle.py): retail's GfxLight after
    // CG_PrimaryLight against EvaluatePrimaryLight over the same compiled light, states, trajectories, time and
    // frameInterpolation. Every float compared as its bit pattern; dir / origin "not written" against null.
    static void ReplayOracle(T6HudRig rig)
    {
        int rows = 0, failures = 0;
        foreach (uint[] row in T6ClientPrimaryLightOracle.Rows)
        {
            float F(int at) => BitConverter.UInt32BitsToSingle(row[at]);
            Vector3 V(int at) => new(F(at), F(at + 1), F(at + 2));
            var compiled = new T6ClientScriptWorld.CompiledLight(0, Vector3.Zero, V(0), V(3), 0f, 0f, 0f, F(6), F(7));
            byte[] image = new byte[GL.entityState_s.Size];
            byte[] previous = new byte[GL.LerpEntityState.Size];
            for (int word = 0; word < 5; ++word)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(previous.AsSpan(GL.LerpEntityState.u + word * 4), row[8 + word]);
                BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.u + word * 4), row[13 + word]);
            }
            WriteTrajectory(image, GL.entityState_s.lerp + GL.LerpEntityState.apos, row.AsSpan(18, 9));
            WriteTrajectory(image, GL.entityState_s.lerp + GL.LerpEntityState.pos, row.AsSpan(27, 9));
            var light = T6ClientScriptWorld.EvaluatePrimaryLight(image, previous, compiled, unchecked((int)row[37]), F(36),
                _ => throw new InvalidOperationException("the oracle's trajectories read no gravity"));
            const int Out = 38;
            bool Same(Vector3? value, int at) => value is { } v
                ? Bits(v.X) == row[at] && Bits(v.Y) == row[at + 1] && Bits(v.Z) == row[at + 2]
                : row[at] == T6ClientPrimaryLightOracle.NotWritten && row[at + 1] == T6ClientPrimaryLightOracle.NotWritten &&
                  row[at + 2] == T6ClientPrimaryLightOracle.NotWritten;
            bool ok = Same(light.Color, Out) && Same(light.Dir, Out + 3) && Same(light.Origin, Out + 6) &&
                Bits(light.Radius) == row[Out + 9] && Bits(light.CosHalfFovOuter) == row[Out + 10] &&
                Bits(light.CosHalfFovInner) == row[Out + 11] && unchecked((uint)light.Exponent) == row[Out + 12] &&
                // diffuseColor = color, w = 1: what the publication sends as the light colour.
                row[Out + 13] == row[Out] && row[Out + 14] == row[Out + 1] && row[Out + 15] == row[Out + 2] && row[Out + 16] == 0x3f800000u;
            ++rows;
            if (!ok && ++failures <= 5)
                Console.WriteLine($"primary light oracle row {rows - 1}: got color {light.Color} dir {light.Dir} origin {light.Origin} " +
                    $"radius {light.Radius} cos {light.CosHalfFovOuter}/{light.CosHalfFovInner} exponent {light.Exponent}; retail " +
                    string.Join(" ", row.AsSpan(Out).ToArray().Select(word => word.ToString("x8"))));
        }
        Console.WriteLine($"client-script-lights: CG_PrimaryLight oracle {rows} rows, {failures} differ");
        rig.Check(rows > 0 && failures == 0, "CG_PrimaryLight is bit-exact with t6mp 0079fa80 over the oracle rows");

        static uint Bits(float value) => BitConverter.SingleToUInt32Bits(value);
        static void WriteTrajectory(byte[] image, int at, ReadOnlySpan<uint> words)
        {
            image[at + GL.trajectory_t.trType] = (byte)words[0];
            BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(at + GL.trajectory_t.trTime), words[1]);
            BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(at + GL.trajectory_t.trDuration), words[2]);
            for (int k = 0; k < 6; ++k)
                BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(at + GL.trajectory_t.trBase + k * 4), words[3 + k]);
        }
    }

    sealed class RecordingSink(IReadOnlyList<WorldLightDescription> authored) : T6PrimaryLightPublication.ISink
    {
        internal readonly List<Keyed> Lights = [];
        internal int Adds, Updates;
        public IReadOnlyList<WorldLightDescription> WorldLights() => authored;
        public T6PrimaryLightPublication.IKeyedLight Add(WorldLightDescription description)
        {
            ++Adds;
            var light = new Keyed(this, description);
            Lights.Add(light);
            return light;
        }
        internal sealed class Keyed(RecordingSink owner, WorldLightDescription value) : T6PrimaryLightPublication.IKeyedLight
        {
            internal WorldLightDescription Value { get; private set; } = value;
            internal bool Disposed { get; private set; }
            public void Update(WorldLightDescription description) { ++owner.Updates; Value = description; }
            public void Dispose() => Disposed = true;
        }
    }

    // T6PrimaryLightPublication over a recording sink: only changed slots reach the engine, by stable id.
    static void PublicationChecks(T6HudRig rig)
    {
        float cos30 = (float)Math.Cos(30.0 * Math.PI / 180.0);
        // The authored cone as G-B6a converts the compiled cosines (T6WorldLights.ConeAngle, the same conversion).
        float authoredOuter = (float)Math.Cos(60.0 * Math.PI / 180.0), authoredInner = cos30;
        var spot = new WorldLightDescription
        {
            Kind = WorldLightKind.Spot, Position = new(10, 20, 30), Direction = new(0, 0, -1), LinearColor = new(2, 1, 0.5f),
            AttenuationRadius = 300, OuterConeAngle = T6PrimaryLightPublication.ConeAngle(authoredOuter),
            InnerConeAngle = T6PrimaryLightPublication.ConeAngle(authoredInner), Mobility = WorldLightMobility.Stationary,
            CastShadows = true, ShadowResolution = 512, StableId = 7,
        };
        var omni = new WorldLightDescription
        {
            Kind = WorldLightKind.Point, Position = new(1, 2, 3), LinearColor = Vector3.One, AttenuationRadius = 100, StableId = 9,
        };
        var sink = new RecordingSink([spot, omni]);
        var slots = new Dictionary<int, T6ClientScriptWorld.ScriptPrimaryLight>();
        var lines = new List<string>();
        var publication = new T6PrimaryLightPublication(sink, () => slots, lines.Add);

        publication.PublishPrimaryLights();
        rig.CheckEqual(sink.Adds + sink.Updates, 0, "no script light: nothing is published");

        var same = new T6ClientScriptWorld.ScriptPrimaryLight(spot.LinearColor, null, null, 300, authoredOuter, authoredInner, 0);
        slots[7] = same;
        rig.Check(T6PrimaryLightPublication.Describe(spot, same, (_, _) => { }) == spot, "an unchanged slot describes exactly its authored light");
        publication.PublishPrimaryLights();
        rig.CheckEqual(sink.Adds, 0, "a slot equal to its authored light takes no keyed override");

        slots[7] = same with
        {
            Color = new(1, 0.5f, 0.25f), Radius = 200, CosHalfFovOuter = cos30, CosHalfFovInner = cos30 + 0.01f,
            Dir = new(0, 1, 0), Origin = new(5, 5, 5),
        };
        publication.PublishPrimaryLights();
        rig.CheckEqual(sink.Adds, 1, "a changed slot is published as a keyed light");
        var value = sink.Lights[0].Value;
        rig.Check(value.StableId == 7 && value.Kind == WorldLightKind.Spot && value.CastShadows && value.ShadowResolution == 512 &&
            value.Mobility == WorldLightMobility.Stationary, "the override keeps the slot's stable id, kind and shadow settings");
        rig.Check(value.LinearColor == new Vector3(1, 0.5f, 0.25f) && value.Intensity == 1f, "colour = refdef colour (diffuseColor), intensity 1");
        rig.Check(value.Direction == new Vector3(0, -1, 0) && value.Position == new Vector3(5, 5, 5), "direction = -dir, position = origin");
        rig.Check(value.AttenuationRadius == 200f && MathF.Abs(value.OuterConeAngle - 30f) < 1e-3f && value.InnerConeAngle < value.OuterConeAngle,
            "radius and the cone half angles from the cosines");
        publication.PublishPrimaryLights();
        publication.PublishPrimaryLights();
        rig.CheckEqual(sink.Adds + sink.Updates, 1, "an unchanged slot makes no native call (no per-frame churn)");

        slots[7] = slots[7] with { Color = new(0.5f, 0.5f, 0.5f) };
        publication.PublishPrimaryLights();
        rig.Check(sink.Updates == 1 && sink.Adds == 1 && sink.Lights[0].Value.LinearColor == new Vector3(0.5f),
            "a slot that changes again is WorldLight.Update'd in place");

        slots[7] = slots[7] with { Radius = 0f, Exponent = 3 };
        publication.PublishPrimaryLights();
        value = sink.Lights[0].Value;
        rig.Check(!value.Enabled && value.AttenuationRadius == 0f,
            "radius 0 disables the light (Enabled = false, AttenuationRadius = 0)");
        rig.Check(value.Attenuation.Model == WorldLightAttenuationModel.Exponent && value.Attenuation.FalloffExponent == 3f,
            "nonzero exponent within 1..64 maps to WorldLightAttenuationModel.Exponent");
        rig.CheckEqual(lines.Count, 0, "radius 0 and in-range exponent emit no divergence or omission notes");

        slots[7] = slots[7] with { Radius = 300, Exponent = 80 };
        publication.PublishPrimaryLights();
        value = sink.Lights[0].Value;
        rig.Check(value.Enabled && value.AttenuationRadius == 300f &&
            value.Attenuation.Model == WorldLightAttenuationModel.Exponent && value.Attenuation.FalloffExponent == 64f,
            "exponent above 64 clamps to engine maximum 64 and re-enables with positive radius");
        rig.Check(lines.Count(line => line.Contains("exponent 80")) == 1, "exponent clamp divergence is logged once");
        publication.PublishPrimaryLights();
        rig.CheckEqual(lines.Count, 1, "the note is not repeated");

        slots[7] = slots[7] with { Radius = 300, Exponent = 0, Color = new(-0.25f, 1, 1) };
        publication.PublishPrimaryLights();
        rig.Check(sink.Lights[0].Value.LinearColor == new Vector3(0, 1, 1), "an extrapolated negative channel is published as 0");

        slots[9] = new(new(3, 3, 3), new(1, 0, 0), null, 50, 0.1f, 0.2f, 0);
        slots[4] = slots[9];
        publication.PublishPrimaryLights();
        rig.Check(sink.Adds == 2 && sink.Lights[1].Value.Kind == WorldLightKind.Point && sink.Lights[1].Value.Direction == omni.Direction &&
            sink.Lights[1].Value.AttenuationRadius == 50f, "an omni slot keeps its point kind (no cone, no direction)");
        rig.Check(lines.Count(line => line.Contains("primary light 4") && line.Contains("PORT-OMITTED")) == 1,
            "a slot without an authored light is not drawn and is logged");

        slots.Remove(9);
        publication.PublishPrimaryLights();
        rig.Check(sink.Lights[1].Disposed && !sink.Lights[0].Disposed, "a slot the script world dropped (level cleared) returns to the authored light");
        publication.Dispose();
        rig.Check(sink.Lights.All(light => light.Disposed), "disposing the publication (CG_Shutdown) removes every override");
        bool threw = false;
        try { T6PrimaryLightPublication.Describe(spot, same with { CosHalfFovOuter = 0.9f, CosHalfFovInner = 0.5f }, (_, _) => { }); }
        catch (InvalidDataException) { threw = true; }
        rig.Check(threw, "an inverted cone fails loudly");
    }

    // Server-spawned packet ET_PRIMARY_LIGHT (eType 10) entities: CG_ProcessEntity -> CG_PrimaryLight,
    // prevState seeding on first sight, transition across snapshots (0 -> 1 -> 0), stale prevState cleanup
    // when a packet light leaves, and immediate T6PrimaryLightPublication updates.
    static void PacketPrimaryLightChecks(T6HudRig rig, T6ClientScriptEntityTests.Fixture f, int index,
        T6ClientScriptWorld.CompiledLight compiled)
    {
        const int PacketSlot = 42;
        const float Inv255 = 0.003921569f;
        var world = f.World;
        var cg = rig.ClientEngine.cgArray!;

        byte[] MakePacketLightImage(float intensity)
        {
            byte[] img = new byte[GL.entityState_s.Size];
            BinaryPrimitives.WriteInt32LittleEndian(img.AsSpan(GL.entityState_s.number), PacketSlot);
            BinaryPrimitives.WriteUInt16LittleEndian(img.AsSpan(GL.entityState_s.eType), 10);
            BinaryPrimitives.WriteInt16LittleEndian(img.AsSpan(GL.entityState_s.index), (short)index);
            var u = T6ClientScriptLightBuiltins.LightState(img);
            u[0] = 255; u[1] = 255; u[2] = 255; u[3] = compiled.Exponent;
            BitConverter.TryWriteBytes(u[4..], intensity);
            BitConverter.TryWriteBytes(u[8..], compiled.Radius > 0f ? compiled.Radius : 200f);
            BitConverter.TryWriteBytes(u[0xc..], compiled.CosHalfFovOuter);
            BitConverter.TryWriteBytes(u[0x10..], compiled.CosHalfFovInner);
            return img;
        }

        void AdmitPacket(params (int Slot, byte[] Image)[] entities)
        {
            using var data = new MemoryStream();
            using (var writer = new BinaryWriter(data, System.Text.Encoding.UTF8, true))
            {
                writer.Write(1);
                writer.Write(entities.Length);
                foreach (var (slot, img) in entities)
                {
                    writer.Write(slot);
                    writer.Write(1);
                    writer.Write(img.Length);
                    writer.Write(img);
                }
            }
            byte[] ps = new byte[GL.playerState_s.Size];
            BinaryPrimitives.WriteUInt32LittleEndian(ps.AsSpan(GL.playerState_s.otherFlags), 2);
            world.AdmitSnapshot(new ServerSnapshot
            {
                ServerTime = f.Time,
                PlayerState = ps,
                MatchState = new byte[GL.MatchState.Size],
                ClientStates = [],
                Extensions = new Dictionary<string, byte[]> { [T6ServerGame.MovementEntityStateExtension] = data.ToArray() }
            }, _ => null);
            cg.snap = new() { serverTime = f.Time - 50 };
            cg.nextSnap = new() { serverTime = f.Time };
            f.SetClientTime(f.Time);
            f.Time += 50;
        }

        var authored = new WorldLightDescription
        {
            Kind = WorldLightKind.Point, Position = compiled.Origin, LinearColor = Vector3.One,
            AttenuationRadius = compiled.Radius > 0f ? compiled.Radius : 200f, Mobility = WorldLightMobility.Stationary,
            StableId = (ulong)index,
        };
        var sink = new RecordingSink([authored]);
        using var pub = new T6PrimaryLightPublication(sink, () => world.ScriptPrimaryLights, _ => { });

        // Snapshot 1: packet light spawns with intensity 0 (unpowered). First sight seeds prevState from nextState.lerp.
        AdmitPacket((PacketSlot, MakePacketLightImage(0f)));
        f.SetClientTime(cg.snap.serverTime + 25); // frameInterpolation = 0.5
        world.ProcessClientScriptEntities(f.Runtime);
        rig.Check(world.ScriptPrimaryLights.TryGetValue(index, out var slotLight) && slotLight.Color == Vector3.Zero,
            "packet eType 10 light at intensity 0 seeds prevState and evaluates to zero colour");
        pub.PublishPrimaryLights();
        rig.Check(sink.Adds == 1 && sink.Lights[0].Value.LinearColor == Vector3.Zero,
            "T6PrimaryLightPublication publishes packet light intensity 0 immediately");

        // Snapshot 2: power turns on (intensity 0 -> 1). Mid-snapshot blends to 0.5, end-of-snapshot reaches 1.
        AdmitPacket((PacketSlot, MakePacketLightImage(1f)));
        f.SetClientTime(cg.snap.serverTime + 25); // frameInterpolation = 0.5
        world.ProcessClientScriptEntities(f.Runtime);
        float expectedHalf = 255 * Inv255 * 0.5f;
        rig.CheckEqual(world.ScriptPrimaryLights[index].Color.X, expectedHalf,
            "packet eType 10 light blends prevState (0) towards nextState (1) across snapshots");
        f.SetClientTime(cg.nextSnap.serverTime); // frameInterpolation = 1.0
        world.ProcessClientScriptEntities(f.Runtime);
        float expectedFull = 255 * Inv255 * 1f;
        rig.CheckEqual(world.ScriptPrimaryLights[index].Color.X, expectedFull,
            "packet eType 10 light reaches full intensity 1 at end of snapshot");
        pub.PublishPrimaryLights();
        rig.Check(sink.Updates == 1 && sink.Lights[0].Value.LinearColor == new Vector3(expectedFull),
            "T6PrimaryLightPublication updates Ferrite world light cleanly when intensity changes 0 -> 1");

        // Snapshot 3: power turns off (intensity 1 -> 0).
        AdmitPacket((PacketSlot, MakePacketLightImage(0f)));
        f.SetClientTime(cg.nextSnap.serverTime); // frameInterpolation = 1.0
        world.ProcessClientScriptEntities(f.Runtime);
        rig.Check(world.ScriptPrimaryLights[index].Color == Vector3.Zero,
            "packet eType 10 light returns to zero colour when intensity changes 1 -> 0");
        pub.PublishPrimaryLights();
        rig.Check(sink.Updates == 2 && sink.Lights[0].Value.LinearColor == Vector3.Zero,
            "T6PrimaryLightPublication updates Ferrite world light cleanly when intensity changes 1 -> 0");

        // Snapshot 4: packet light disappears; Snapshot 5: reappears at intensity 2. Stale prevState must be gone.
        AdmitPacket();
        world.ProcessClientScriptEntities(f.Runtime);
        AdmitPacket((PacketSlot, MakePacketLightImage(2f)));
        f.SetClientTime(cg.snap.serverTime); // frameInterpolation = 0.0 (reads pure prevState)
        world.ProcessClientScriptEntities(f.Runtime);
        rig.CheckEqual(world.ScriptPrimaryLights[index].Color.X, 255 * Inv255 * 2f,
            "stale packet light prevState is removed when the entity disappears so reappearance re-seeds cleanly");
        AdmitPacket();
    }

    // Linked client primary light (CG_ProcessFakeEntity case 10): CG_LinkTransformForEntity runs before CG_PrimaryLight
    // without trapping and tracks the parent mover's position.
    static void LinkedPrimaryLightChecks(T6HudRig rig, T6ClientScriptEntityTests.Fixture f, int index)
    {
        var world = f.World;
        var compiled = world.ComPrimaryLight(index, 0);
        int parent = f.Spawn(100, 200, 300, "script_origin");
        int light = f.Spawn(0, 0, 0);
        f.On(0x007c3120, light, index);
        f.On(0x007c6cb0, light, new scr_entref_t((ushort)parent, 0, 0));

        // Move the parent by (+400, 0, 0) and process client script entities.
        var parentEntity = world.FakeEntities.FindEntity(parent)!;
        var movedParent = new Vector3(500, 200, 300);
        parentEntity.Origin = movedParent;
        int posBase = GL.entityState_s.lerp + GL.LerpEntityState.pos + GL.trajectory_t.trBase;
        BitConverter.TryWriteBytes(parentEntity.Image.AsSpan(posBase), movedParent.X);
        BitConverter.TryWriteBytes(parentEntity.Image.AsSpan(posBase + 4), movedParent.Y);
        BitConverter.TryWriteBytes(parentEntity.Image.AsSpan(posBase + 8), movedParent.Z);

        world.ProcessClientScriptEntities(f.Runtime);
        var lightEntity = world.FakeEntities.FindEntity(light)!;
        var expected = compiled.Origin + new Vector3(400, 0, 0);
        rig.Check(Vector3.Distance(lightEntity.Origin, expected) < 1e-3f,
            "linked client primary light applies CG_LinkTransformForEntity before CG_PrimaryLight without trapping");
        rig.Check(world.ScriptPrimaryLights.ContainsKey(index),
            "linked client primary light still publishes its slot into ScriptPrimaryLights");

        f.On(0x007c28e0, light);
        f.On(0x007c28e0, parent);
        f.Admit();
    }
}
