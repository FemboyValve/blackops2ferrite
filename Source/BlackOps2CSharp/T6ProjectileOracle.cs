using System.IO.Compression;
using System.Numerics;
using System.Text.Json;

namespace T6.Game;

// Differential replay of the grenade launch arithmetic (T6GrenadeMath) against t6mp.exe routines run in unicorn by
// Tests/WeaponOracle/proj_oracle.py: G_InitGrenadeMovement 005fc210, vectoangles 005cd2a0, Weapon_Throw_Grenade 004cdc70 (its toss
// velocity and the grenade velocity after the thrower's inherited velocity), InitGrenadeTimer 008344b0 and, from
// Tests/WeaponOracle/rocket_oracle.py, Weapon_RocketLauncher_Fire 00652ce0 (aim direction, knockback, holdrand: T6RocketMath).
//   python projects/BlackOps2CSharp/Tests/WeaponOracle/proj_oracle.py <out.json.gz> 300
//   BlackOps2CSharpTests projectile-oracle <out.json.gz>
public static class T6ProjectileOracle
{
    static Vector3 V(JsonElement e) => new(e[0].GetSingle(), e[1].GetSingle(), e[2].GetSingle());
    static Vector3 B(JsonElement e) => new(BitConverter.UInt32BitsToSingle(e[0].GetUInt32()), BitConverter.UInt32BitsToSingle(e[1].GetUInt32()),
        BitConverter.UInt32BitsToSingle(e[2].GetUInt32()));
    static bool Same(Vector3 a, Vector3 b) =>
        BitConverter.SingleToUInt32Bits(a.X) == BitConverter.SingleToUInt32Bits(b.X) && BitConverter.SingleToUInt32Bits(a.Y) == BitConverter.SingleToUInt32Bits(b.Y)
        && BitConverter.SingleToUInt32Bits(a.Z) == BitConverter.SingleToUInt32Bits(b.Z);

    static IEnumerable<JsonElement> Rows(JsonDocument document, string key) =>
        document.RootElement.TryGetProperty(key, out JsonElement rows) ? (IEnumerable<JsonElement>)rows.EnumerateArray() : Array.Empty<JsonElement>();

    static Vector3 Plain(JsonElement e) => new(e[0].GetSingle(), e[1].GetSingle(), e[2].GetSingle());

    public static int Run(string path)
    {
        using var file = File.OpenRead(path);
        using var zip = new GZipStream(file, CompressionMode.Decompress);
        using var document = JsonDocument.Parse(zip);
        int failures = 0, count = 0, exactAngles = 0, angleCases = 0;
        void Check(bool ok, string text)
        {
            if (!ok && ++failures < 40)
                Console.WriteLine($"FAIL {count}: {text}");
        }
        // The atan2 is the CRT SSE2 routine transcribed in T6Sse2Atan2: expect bit-exact angles, tolerate (and count) a last-bit difference.
        void Angles(Vector3 actual, Vector3 expected, string label)
        {
            ++angleCases;
            if (Same(actual, expected))
                ++exactAngles;
            else
                Check(Vector3.Distance(actual, expected) <= 0.001f, $"{label}: {actual} expected {expected}");
        }

        foreach (JsonElement c in Rows(document, "angles"))
        {
            ++count;
            Angles(T6GrenadeMath.VecToAngles(V(c.GetProperty("dir"))), B(c.GetProperty("out")), "vectoangles");
        }
        foreach (JsonElement c in Rows(document, "movement"))
        {
            ++count;
            JsonElement o = c.GetProperty("out");
            uint holdrand = c.GetProperty("holdrand").GetUInt32();
            T6GrenadeMath.Movement m = T6GrenadeMath.InitMovement(c.GetProperty("lag").GetInt32(), c.GetProperty("time").GetInt32(), V(c.GetProperty("start")),
                V(c.GetProperty("dir")), c.GetProperty("rotate").GetInt32() != 0, c.GetProperty("rotateType").GetInt32(), ref holdrand);
            Check(unchecked((uint)m.PosTime) == o.GetProperty("posTime").GetUInt32(), "pos time");
            Check(Same(m.PosBase, B(o.GetProperty("posBase"))), "pos base");
            Check(Same(m.PosDelta, B(o.GetProperty("posDelta"))), $"pos delta {m.PosDelta} expected {B(o.GetProperty("posDelta"))}");
            Check(Same(m.Origin, B(o.GetProperty("origin"))), "origin");
            Check(m.AposType == o.GetProperty("aposType").GetInt32(), "apos type");
            Check(unchecked((uint)m.AposTime) == o.GetProperty("aposTime").GetUInt32(), "apos time");
            Check(Same(m.AposDelta, B(o.GetProperty("aposDelta"))), $"apos delta {m.AposDelta} expected {B(o.GetProperty("aposDelta"))}");
            Check(holdrand == o.GetProperty("holdrand").GetUInt32(), "holdrand after");
            Angles(m.AposBase, B(o.GetProperty("aposBase")), "apos base");
            Angles(m.Angles, B(o.GetProperty("angles")), "angles");
        }
        foreach (JsonElement c in Rows(document, "throws"))
        {
            ++count;
            Vector3 velocity = T6GrenadeMath.ThrowVelocity(c.GetProperty("speed").GetInt32(), c.GetProperty("speedUp").GetInt32(), c.GetProperty("speedRelUp").GetInt32(),
                c.GetProperty("speedForward").GetInt32(), V(c.GetProperty("forward")), V(c.GetProperty("up")));
            JsonElement rec = c.GetProperty("recorded");
            Check(Same(velocity, V(rec.GetProperty("dir"))), $"toss velocity {velocity} expected {V(rec.GetProperty("dir"))}");
            Vector3 delta = T6GrenadeMath.ThrowInherit(velocity, V(c.GetProperty("psVelocity")), V(c.GetProperty("delta")));
            Check(Same(delta, B(c.GetProperty("outDelta"))), $"inherited delta {delta} expected {B(c.GetProperty("outDelta"))}");
        }
        foreach (JsonElement c in Rows(document, "timers"))
        {
            ++count;
            int cooked = c.GetProperty("cooked").GetInt32();
            bool client = c.GetProperty("client").GetInt32() != 0;
            if (!client)
                cooked = 0;
            int nextthink = c.GetProperty("nextthink").GetInt32();
            T6GrenadeMath.InitTimer(c.GetProperty("activate").GetInt32(), c.GetProperty("fuse").GetInt32(), client, c.GetProperty("timed").GetInt32() != 0, ref cooked,
                c.GetProperty("time").GetInt32(), c.GetProperty("lag").GetInt32(), ref nextthink, out int spawn);
            JsonElement o = c.GetProperty("out");
            Check(nextthink == o.GetProperty("nextthink").GetInt32(), $"nextthink {nextthink} expected {o.GetProperty("nextthink").GetInt32()}");
            Check(spawn == o.GetProperty("spawn").GetInt32(), "spawn time");
            Check(cooked == o.GetProperty("cooked").GetInt32(), "cooked time cleared");
        }
        foreach (JsonElement c in Rows(document, "rockets"))
        {
            ++count;
            uint holdrand = c.GetProperty("holdrand").GetUInt32();
            Vector3 dir = T6RocketMath.AimDirection(c.GetProperty("spread").GetSingle(), ref holdrand, V(c.GetProperty("forward")), V(c.GetProperty("right")), V(c.GetProperty("up")));
            JsonElement rec = c.GetProperty("recorded");
            Check(Same(dir, B(rec.GetProperty("dir"))), $"rocket aim {dir} expected {B(rec.GetProperty("dir"))}");
            Check(holdrand == c.GetProperty("holdrandAfter").GetUInt32(), "rocket holdrand after");
            Vector3 velocity = V(c.GetProperty("psVelocity"));
            bool knockback = c.GetProperty("fireType").GetInt32() != 0
                && (c.GetProperty("dvar").GetString() != "true" || c.GetProperty("wpWeapon").GetUInt32() == c.GetProperty("psWeapon").GetUInt32());
            if (knockback)
                velocity = T6RocketMath.Knockback(V(c.GetProperty("forward")), velocity);
            Check(Same(velocity, B(c.GetProperty("outVelocity"))), $"rocket knockback {velocity} expected {B(c.GetProperty("outVelocity"))}");
        }
        foreach (JsonElement c in Rows(document, "launches"))
        {
            ++count;
            JsonElement o = c.GetProperty("out");
            uint holdrand = c.GetProperty("holdrand").GetUInt32();
            var input = new T6RocketMath.RocketLaunchInput
            {
                Speed = c.GetProperty("speed").GetInt32(), SpeedUp = c.GetProperty("speedUp").GetInt32(), Guided = c.GetProperty("guided").GetInt32(),
                DestabilizeDistance = c.GetProperty("destabDist").GetInt32(), LevelTime = c.GetProperty("time").GetInt32(),
                LastServerTime = c.GetProperty("lastServerTime").GetInt32(), TimeToAccelerate = c.GetProperty("tta").GetSingle(),
                Curvature = c.GetProperty("curvature").GetSingle(), ProjLifetime = c.GetProperty("lifetime").GetSingle(),
                DestabilizationRate = c.GetProperty("destabRate").GetSingle(), AirburstAdjust = c.GetProperty("airburstAdjust").GetSingle(),
                HasClient = c.GetProperty("client").GetInt32() != 0, AirburstWeapon = c.GetProperty("airburstWeapon").GetInt32() != 0,
                AirburstMark = c.GetProperty("mark").GetUInt32(), ShooterFlags = (int)c.GetProperty("shooterFlags").GetUInt32(),
                Dir = V(c.GetProperty("dir")), Launch = V(c.GetProperty("launch")), GunVelAdj = V(c.GetProperty("gunVel")),
                ShooterAposBase = V(c.GetProperty("aposBase")),
            };
            T6RocketMath.RocketLaunch l = T6RocketMath.Launch(input, ref holdrand);
            Check((uint)l.Lag == o.GetProperty("lag").GetUInt32(), $"rocket lag {l.Lag} expected {o.GetProperty("lag").GetUInt32()}");
            Check((uint)l.LaunchTime == o.GetProperty("launchTime").GetUInt32(), $"rocket launch time {l.LaunchTime} expected {o.GetProperty("launchTime").GetUInt32()}");
            Check(BitConverter.SingleToUInt32Bits(l.AirburstTime) == o.GetProperty("airburstTime").GetUInt32(), "rocket airburst time");
            Check(BitConverter.SingleToUInt32Bits(l.AirburstDistance) == o.GetProperty("airburstDist").GetUInt32(), "rocket airburst distance");
            Check((uint)l.NextThink == o.GetProperty("nextthink").GetUInt32(), $"rocket nextthink {l.NextThink} expected {o.GetProperty("nextthink").GetUInt32()}");
            Check(l.PosType == o.GetProperty("posType").GetInt32(), $"rocket pos type {l.PosType} expected {o.GetProperty("posType").GetInt32()}");
            Check((uint)l.PosTime == o.GetProperty("posTime").GetUInt32(), "rocket pos time");
            Check(Same(l.PosBase, B(o.GetProperty("posBase"))), $"rocket pos base {l.PosBase} expected {B(o.GetProperty("posBase"))}");
            Check(Same(l.PosDelta, B(o.GetProperty("posDelta"))), $"rocket pos delta {l.PosDelta} expected {B(o.GetProperty("posDelta"))}");
            Check(l.AposType == o.GetProperty("aposType").GetInt32(), "rocket apos type");
            Check(Same(l.Origin, B(o.GetProperty("origin"))), "rocket origin");
            Angles(l.Angles, B(o.GetProperty("angles")), "rocket angles");
            if (l.Curvature)
                Check(Vector3.Distance(l.CurvatureAccel, B(o.GetProperty("curv"))) <= 1e-3f * Math.Max(1.0f, B(o.GetProperty("curv")).Length()), $"rocket curvature {l.CurvatureAccel} expected {B(o.GetProperty("curv"))}");
            Check(float.IsNaN(l.DestabilizeTime) || BitConverter.SingleToUInt32Bits(l.DestabilizeTime) == o.GetProperty("destab").GetUInt32(), $"rocket destabilize {l.DestabilizeTime}");
            Check(l.FlagsOr == (int)o.GetProperty("flags").GetUInt32(), $"rocket flags {l.FlagsOr} expected {o.GetProperty("flags").GetUInt32()}");
            Check(holdrand == o.GetProperty("holdrand").GetUInt32(), "rocket launch holdrand after");
            Check(Vector3.Distance(l.Dir, B(o.GetProperty("dirAfter"))) <= 1e-5f, $"rocket dir {l.Dir} expected {B(o.GetProperty("dirAfter"))}");
        }
        foreach (JsonElement c in Rows(document, "launchers"))
        {
            ++count;
            Vector3 velocity = T6GrenadeMath.LauncherVelocity(c.GetProperty("speed").GetInt32(), c.GetProperty("speedUp").GetInt32(), V(c.GetProperty("forward")));
            JsonElement rec = c.GetProperty("recorded");
            Check(Same(velocity, B(rec.GetProperty("dir"))), $"launcher velocity {velocity} expected {B(rec.GetProperty("dir"))}");
            bool client = c.GetProperty("client").GetInt32() != 0;
            Vector3 delta = T6GrenadeMath.LauncherInherit(velocity, client, client ? V(c.GetProperty("psVelocity")) : Vector3.Zero, V(c.GetProperty("delta")));
            Check(Same(delta, B(c.GetProperty("outDelta"))), $"launcher delta {delta} expected {B(c.GetProperty("outDelta"))}");
        }
        foreach (JsonElement c in Rows(document, "staticModels"))
        {
            ++count;
            var z = new T6.Content.Loader.XMemory();
            z.Map(0x10000000, 0x200000, "static model oracle");
            uint cursor = 0x10000100;
            uint Alloc(uint size) { uint a = cursor; cursor = (cursor + size + 15u) & ~15u; return a; }
            void WriteFloats(uint address, IEnumerable<double> values) { uint a = address; foreach (double v in values) { BitConverter.TryWriteBytes(z.Span(a, 4), (float)v); a += 4; } }
            JsonElement mdl = c.GetProperty("model");
            uint model = Alloc(0x54), xmodel = Alloc(0xe8);
            WriteFloats(model + 12, mdl.GetProperty("origin").EnumerateArray().Select(e => e.GetDouble()));
            WriteFloats(model + 24, mdl.GetProperty("m").EnumerateArray().Select(e => e.GetDouble()));
            BitConverter.TryWriteBytes(z.Span(model + 4, 4), xmodel);
            BitConverter.TryWriteBytes(z.Span(xmodel + 0xc6, 2), (short)mdl.GetProperty("collLod").GetInt32());
            JsonElement surfs = c.GetProperty("surfaces");
            uint surfMem = Alloc((uint)(0x2c * surfs.GetArrayLength()));
            BitConverter.TryWriteBytes(z.Span(xmodel + 0x98, 4), surfMem);
            BitConverter.TryWriteBytes(z.Span(xmodel + 0x9c, 4), surfs.GetArrayLength());
            for (int k = 0; k < surfs.GetArrayLength(); ++k)
            {
                JsonElement sf = surfs[k];
                uint b = surfMem + (uint)(0x2c * k);
                JsonElement tris = sf.GetProperty("tris");
                uint triMem = Alloc((uint)(0x30 * tris.GetArrayLength()));
                for (int j = 0; j < tris.GetArrayLength(); ++j)
                    WriteFloats(triMem + (uint)(0x30 * j), tris[j].EnumerateArray().Select(e => e.GetDouble()));
                BitConverter.TryWriteBytes(z.Span(b, 4), triMem);
                BitConverter.TryWriteBytes(z.Span(b + 4, 4), tris.GetArrayLength());
                WriteFloats(b + 8, sf.GetProperty("mins").EnumerateArray().Select(e => e.GetDouble()));
                WriteFloats(b + 0x14, sf.GetProperty("maxs").EnumerateArray().Select(e => e.GetDouble()));
                BitConverter.TryWriteBytes(z.Span(b + 0x20, 4), sf.GetProperty("boneIdx").GetInt32());
                BitConverter.TryWriteBytes(z.Span(b + 0x24, 4), sf.GetProperty("contents").GetUInt32());
                BitConverter.TryWriteBytes(z.Span(b + 0x28, 4), sf.GetProperty("surfFlags").GetUInt32());
            }
            var tr = new StaticModelTraceState
            {
                Fraction = c.GetProperty("fraction0").GetSingle(), Normal = new Vector3(0.25f, 0.5f, 0.75f), Sflags = 0xdead0001u, Cflags = 0xdead0002u,
                AllSolid = true, StartSolid = true,
            };
            Vector3 start = V(c.GetProperty("start")), end = V(c.GetProperty("end"));
            if (c.TryGetProperty("sightClear", out JsonElement sightClear))
                Check(T6ServerGame.StaticModelSightComplete(z, model, [start.X, start.Y, start.Z], [end.X, end.Y, end.Z],
                    c.GetProperty("mask").GetUInt32()) == sightClear.GetBoolean(), "native complete static model sight");
            T6ServerGame.StaticModelTrace(z, model, tr, new[] { start.X, start.Y, start.Z }, new[] { end.X, end.Y, end.Z }, c.GetProperty("mask").GetUInt32());
            JsonElement o = c.GetProperty("out");
            Check(BitConverter.SingleToUInt32Bits(tr.Fraction) == o.GetProperty("fraction").GetUInt32(), $"static model fraction {tr.Fraction} expected {BitConverter.UInt32BitsToSingle(o.GetProperty("fraction").GetUInt32())}");
            Check(Same(tr.Normal, B(o.GetProperty("normal"))), $"static model normal {tr.Normal} expected {B(o.GetProperty("normal"))}");
            Check(tr.Sflags == o.GetProperty("sflags").GetUInt32(), "static model surface flags");
            Check(tr.Cflags == o.GetProperty("cflags").GetUInt32(), "static model contents");
            Check(tr.HitType == (int)o.GetProperty("hitType").GetUInt32(), "static model hit type");
            Check(tr.HitId == (int)o.GetProperty("hitId").GetUInt32(), "static model hit id");
            Check(tr.AllSolid == (o.GetProperty("allsolid").GetInt32() != 0) && tr.StartSolid == (o.GetProperty("startsolid").GetInt32() != 0), "static model solid flags");
        }
        foreach (JsonElement c in Rows(document, "dobj"))
        {
            ++count;
            JsonElement shapesJson = c.GetProperty("shapes");
            var shapes = new T6XModelShape[shapesJson.GetArrayLength()];
            var tags = new byte[shapes.Length];
            for (int i = 0; i < shapes.Length; ++i)
            {
                JsonElement s = shapesJson[i];
                uint contents = s.GetProperty("contents").GetUInt32();
                foreach (JsonElement map in s.GetProperty("collmaps").EnumerateArray())
                    contents |= map.GetUInt32();
                shapes[i] = new T6XModelShape(s.GetProperty("radius").GetSingle(), Plain(s.GetProperty("mins")), Plain(s.GetProperty("maxs")), contents,
                    s.GetProperty("numBones").GetInt32());
                tags[i] = (byte)s.GetProperty("tag").GetInt32();
            }
            T6ServerDObjMath.CalcBounds(shapes, tags, out Vector3 mins, out Vector3 maxs);
            Check(Same(mins, Plain(c.GetProperty("mins"))), $"DObj mins {mins} expected {Plain(c.GetProperty("mins"))}");
            Check(Same(maxs, Plain(c.GetProperty("maxs"))), $"DObj maxs {maxs} expected {Plain(c.GetProperty("maxs"))}");
            Check(BitConverter.SingleToUInt32Bits(T6ServerDObjMath.Radius(shapes, tags)) == BitConverter.SingleToUInt32Bits(c.GetProperty("radius").GetSingle()), "DObj radius");
            Check(T6ServerDObjMath.Contents(shapes) == c.GetProperty("contents").GetUInt32(), "DObj contents");
        }
        // DObjGeomTraceline 004432d0 / XModelTraceLineAnimated 00616500 (T6DObjGeomTrace) over the fake DObjs of
        // Tests/WeaponOracle/dobj_geom_trace_oracle.py: every member of DObjTrace_s bit for bit.
        foreach (JsonElement c in Rows(document, "dobjGeomTrace"))
        {
            ++count;
            var z = new T6.Content.Loader.XMemory();
            uint next = 0x10000000;
            uint Alloc(int size)
            {
                uint at = next;
                z.Map(at, (uint)Math.Max(16, size), "dobj geom trace oracle");
                next += ((uint)Math.Max(16, size) + 0xfffu) & ~0xfffu;
                return at;
            }
            void F(uint at, IEnumerable<float> values)
            {
                foreach (float value in values) { System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(z.Span(at, 4), value); at += 4; }
            }
            IEnumerable<float> Floats(JsonElement e) => e.EnumerateArray().Select(x => x.GetSingle());
            IEnumerable<float> Mat(JsonElement m) => Floats(m.GetProperty("quat")).Concat(Floats(m.GetProperty("trans"))).Append(m.GetProperty("tw").GetSingle());
            var models = new List<uint>();
            var skeleton = new List<T6DObjAnimMat>();
            foreach (JsonElement model in c.GetProperty("models").EnumerateArray())
            {
                int bones = model.GetProperty("numBones").GetInt32();
                uint x = Alloc(T6.Content.Loader.L.XModel.Size);
                z.Span(x + 4, 1)[0] = (byte)bones;
                System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(z.Span(x + (uint)T6.Content.Loader.L.XModel.collLod, 2),
                    (short)model.GetProperty("collLod").GetInt32());
                uint baseMats = Alloc(32 * bones);
                int b = 0;
                foreach (JsonElement m in model.GetProperty("base").EnumerateArray()) F(baseMats + (uint)(32 * b++), Mat(m));
                z.W32(x + (uint)T6.Content.Loader.L.XModel.baseMat, baseMats);
                uint names = Alloc(2 * bones);
                b = 0;
                foreach (JsonElement name in model.GetProperty("names").EnumerateArray())
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(z.Span(names + (uint)(2 * b++), 2), (ushort)name.GetInt32());
                z.W32(x + (uint)T6.Content.Loader.L.XModel.field5_0x8, names);
                JsonElement surfacesJson = model.GetProperty("surfaces");
                uint surfaces = Alloc(0x2c * Math.Max(1, surfacesJson.GetArrayLength()));
                int s = 0;
                foreach (JsonElement surface in surfacesJson.EnumerateArray())
                {
                    JsonElement trisJson = surface.GetProperty("tris");
                    uint tris = Alloc(0x30 * trisJson.GetArrayLength());
                    int t = 0;
                    foreach (JsonElement tri in trisJson.EnumerateArray())
                        F(tris + (uint)(0x30 * t++), Floats(tri.GetProperty("plane")).Concat(Floats(tri.GetProperty("svec"))).Concat(Floats(tri.GetProperty("tvec"))));
                    uint at = surfaces + (uint)(0x2c * s++);
                    z.W32(at, tris);
                    z.W32(at + 4, (uint)trisJson.GetArrayLength());
                    F(at + 8, Floats(surface.GetProperty("mins")));
                    F(at + 0x14, Floats(surface.GetProperty("maxs")));
                    z.W32(at + 0x20, surface.GetProperty("bone").GetUInt32());
                    z.W32(at + 0x24, surface.GetProperty("contents").GetUInt32());
                    z.W32(at + 0x28, surface.GetProperty("surfFlags").GetUInt32());
                }
                z.W32(x + (uint)T6.Content.Loader.L.XModel.collSurfs, surfaces);
                z.W32(x + (uint)T6.Content.Loader.L.XModel.numCollSurfs, (uint)surfacesJson.GetArrayLength());
                foreach (JsonElement m in model.GetProperty("bones").EnumerateArray())
                {
                    float[] f = Mat(m).ToArray();
                    skeleton.Add(new T6DObjAnimMat(new Quaternion(f[0], f[1], f[2], f[3]), new Vector3(f[4], f[5], f[6]), f[7]));
                }
                models.Add(x);
            }
            uint[] hidden = c.GetProperty("hidden").EnumerateArray().Select(x => x.GetUInt32()).ToArray();
            var result = new T6DObjGeomTrace.DObjTrace { Fraction = BitConverter.UInt32BitsToSingle(c.GetProperty("fraction").GetUInt32()) };
            T6DObjGeomTrace.DObjGeomTraceline(z, models.ToArray(), hidden, skeleton.ToArray(), Plain(c.GetProperty("start")),
                Plain(c.GetProperty("end")), c.GetProperty("mask").GetUInt32(), ref result);
            JsonElement o = c.GetProperty("out");
            Check(BitConverter.SingleToUInt32Bits(result.Fraction) == o.GetProperty("fraction").GetUInt32(),
                $"DObjGeomTraceline fraction {result.Fraction} expected {BitConverter.UInt32BitsToSingle(o.GetProperty("fraction").GetUInt32())}");
            Check(result.Sflags == o.GetProperty("sflags").GetUInt32(), "DObjGeomTraceline surface flags");
            Check(Same(result.Normal, B(o.GetProperty("normal"))), $"DObjGeomTraceline normal {result.Normal} expected {B(o.GetProperty("normal"))}");
            Check(result.ModelIndex == o.GetProperty("modelIndex").GetUInt32() && result.PartName == o.GetProperty("partName").GetUInt32() &&
                result.PartGroup == o.GetProperty("partGroup").GetUInt32() && result.LocalBoneIndex == o.GetProperty("bone").GetInt32(),
                $"DObjGeomTraceline hit model {result.ModelIndex} part {result.PartName} bone {result.LocalBoneIndex} expected {o}");
        }
        // DObjTraceline 00499ce0 (T6DObjTraceline) over the fake DObjs of Tests/WeaponOracle/dobj_traceline_oracle.py.
        foreach (JsonElement c in Rows(document, "dobjTraceline"))
        {
            ++count;
            var z = new T6.Content.Loader.XMemory();
            uint next = 0x10000000;
            uint Alloc(int size)
            {
                uint at = next;
                z.Map(at, (uint)Math.Max(16, size), "dobj traceline oracle");
                next += ((uint)Math.Max(16, size) + 0xfffu) & ~0xfffu;
                return at;
            }
            void F(uint at, IEnumerable<float> values)
            {
                foreach (float value in values) { System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(z.Span(at, 4), value); at += 4; }
            }
            void Bytes(uint at, IEnumerable<int> values) { foreach (int value in values) z.Span(at++, 1)[0] = (byte)value; }
            IEnumerable<float> Floats(JsonElement e) => e.EnumerateArray().Select(x => x.GetSingle());
            IEnumerable<int> Ints(JsonElement e) => e.EnumerateArray().Select(x => x.GetInt32());
            IEnumerable<float> Mat(JsonElement m) => Floats(m.GetProperty("quat")).Concat(Floats(m.GetProperty("trans"))).Append(m.GetProperty("tw").GetSingle());
            var models = new List<uint>();
            var parents = new List<byte>();
            var skeleton = new List<T6DObjAnimMat>();
            foreach (JsonElement model in c.GetProperty("models").EnumerateArray())
            {
                int bones = model.GetProperty("numBones").GetInt32();
                uint x = Alloc(T6.Content.Loader.L.XModel.Size);
                Bytes(x + 4, [bones, model.GetProperty("numRootBones").GetInt32()]);
                uint names = Alloc(2 * bones);
                int b = 0;
                foreach (int name in Ints(model.GetProperty("names")))
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(z.Span(names + (uint)(2 * b++), 2), (ushort)name);
                z.W32(x + (uint)T6.Content.Loader.L.XModel.field5_0x8, names);
                uint parentList = Alloc(Math.Max(1, model.GetProperty("parents").GetArrayLength()));
                Bytes(parentList, Ints(model.GetProperty("parents")));
                z.W32(x + (uint)T6.Content.Loader.L.XModel.field6_0xc, parentList);
                uint classes = Alloc(bones);
                Bytes(classes, Ints(model.GetProperty("classes")));
                z.W32(x + (uint)T6.Content.Loader.L.XModel.partClassification, classes);
                uint baseMats = Alloc(32 * bones);
                b = 0;
                foreach (JsonElement m in model.GetProperty("base").EnumerateArray()) F(baseMats + (uint)(32 * b++), Mat(m));
                z.W32(x + (uint)T6.Content.Loader.L.XModel.baseMat, baseMats);
                uint infos = Alloc(0x2c * bones);
                b = 0;
                foreach (JsonElement info in model.GetProperty("infos").EnumerateArray())
                    F(infos + (uint)(0x2c * b++), Floats(info.GetProperty("mins")).Concat(Floats(info.GetProperty("maxs")))
                        .Concat(Floats(info.GetProperty("offset"))).Append(info.GetProperty("radiusSquared").GetSingle()));
                z.W32(x + (uint)T6.Content.Loader.L.XModel.field17_0xa4, infos);
                System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(z.Span(x + (uint)T6.Content.Loader.L.XModel.collLod, 2),
                    (short)model.GetProperty("collLod").GetInt32());
                JsonElement surfacesJson = model.GetProperty("surfaces");
                uint surfaces = Alloc(0x2c * Math.Max(1, surfacesJson.GetArrayLength()));
                int s = 0;
                foreach (JsonElement surface in surfacesJson.EnumerateArray())
                {
                    JsonElement trisJson = surface.GetProperty("tris");
                    uint tris = Alloc(0x30 * trisJson.GetArrayLength());
                    int t = 0;
                    foreach (JsonElement tri in trisJson.EnumerateArray())
                        F(tris + (uint)(0x30 * t++), Floats(tri.GetProperty("plane")).Concat(Floats(tri.GetProperty("svec"))).Concat(Floats(tri.GetProperty("tvec"))));
                    uint at = surfaces + (uint)(0x2c * s++);
                    z.W32(at, tris);
                    z.W32(at + 4, (uint)trisJson.GetArrayLength());
                    F(at + 8, Floats(surface.GetProperty("mins")));
                    F(at + 0x14, Floats(surface.GetProperty("maxs")));
                    z.W32(at + 0x20, surface.GetProperty("bone").GetUInt32());
                    z.W32(at + 0x24, surface.GetProperty("contents").GetUInt32());
                    z.W32(at + 0x28, surface.GetProperty("surfFlags").GetUInt32());
                }
                z.W32(x + (uint)T6.Content.Loader.L.XModel.collSurfs, surfaces);
                z.W32(x + (uint)T6.Content.Loader.L.XModel.numCollSurfs, (uint)surfacesJson.GetArrayLength());
                foreach (JsonElement m in model.GetProperty("bones").EnumerateArray())
                {
                    float[] f = Mat(m).ToArray();
                    skeleton.Add(new T6DObjAnimMat(new Quaternion(f[0], f[1], f[2], f[3]), new Vector3(f[4], f[5], f[6]), f[7]));
                }
                models.Add(x);
                parents.Add((byte)model.GetProperty("modelParent").GetInt32());
            }
            byte[] pairs = Ints(c.GetProperty("pairs")).Select(x => (byte)x).Append((byte)0).ToArray();
            uint[] hidden = c.GetProperty("hidden").EnumerateArray().Select(x => x.GetUInt32()).ToArray();
            byte[] priority = Ints(c.GetProperty("priority")).Select(x => (byte)x).ToArray();
            var result = new T6DObjGeomTrace.DObjTrace { Fraction = BitConverter.UInt32BitsToSingle(c.GetProperty("fraction").GetUInt32()) };
            var obj = new T6DObjTraceline.DObj(models.ToArray(), parents.ToArray(), c.GetProperty("ignore").GetUInt32(), pairs, hidden,
                skeleton.ToArray());
            T6DObjTraceline.Trace(z, obj, Plain(c.GetProperty("start")), Plain(c.GetProperty("end")), priority, ref result);
            JsonElement o = c.GetProperty("out");
            Check(BitConverter.SingleToUInt32Bits(result.Fraction) == o.GetProperty("fraction").GetUInt32(),
                $"DObjTraceline fraction {result.Fraction} expected {BitConverter.UInt32BitsToSingle(o.GetProperty("fraction").GetUInt32())}");
            Check(result.Sflags == o.GetProperty("sflags").GetUInt32(), "DObjTraceline surface flags");
            Check(Same(result.Normal, B(o.GetProperty("normal"))), $"DObjTraceline normal {result.Normal} expected {B(o.GetProperty("normal"))}");
            Check(result.ModelIndex == o.GetProperty("modelIndex").GetUInt32() && result.PartName == o.GetProperty("partName").GetUInt32() &&
                result.PartGroup == o.GetProperty("partGroup").GetUInt32() && result.LocalBoneIndex == o.GetProperty("bone").GetInt32(),
                $"DObjTraceline hit model {result.ModelIndex} part {result.PartName} group {result.PartGroup} bone {result.LocalBoneIndex} expected {o}");
        }
        // The destructible pieces' pool (T6PiecePool; 0040f160 / 005ce710 / 0068d100 run on the real image by pool_oracle.py): after every
        // operation its return value, the pool header, the free list walked from +0x14 and the SHA-1 of the sequence's whole buffer.
        const uint PoolAddress = 0x02bcfab0;
        foreach (JsonElement sequence in Rows(document, "pool"))
        {
            var z = new T6.Content.Loader.XMemory();
            z.Map(PoolAddress, 0x12000, "pool oracle");
            z.Span(PoolAddress, 0x12000).Fill(0xa5);
            int size = 0x12000;
            foreach (JsonElement op in sequence.GetProperty("ops").EnumerateArray())
            {
                ++count;
                switch (op.GetProperty("op").GetString())
                {
                    case "create":
                        size = op.GetProperty("size").GetInt32();
                        Check(T6PiecePool.Create(z, PoolAddress, (uint)size, 2, 0, 0x00c0d194, 0) == op.GetProperty("ret").GetUInt32(), "pool create return");
                        break;
                    case "alloc":
                        Check(T6PiecePool.Alloc(z, PoolAddress, op.GetProperty("size").GetInt32(), op.GetProperty("align").GetUInt32()) == op.GetProperty("ret").GetUInt32(),
                            $"pool alloc {op.GetProperty("size").GetInt32()} return");
                        break;
                    default:
                        T6PiecePool.Free(z, PoolAddress, op.GetProperty("ptr").GetUInt32());
                        break;
                }
                JsonElement header = op.GetProperty("header");
                for (int i = 0; i < 10; ++i)
                    Check(z.U32(PoolAddress + (uint)(i * 4)) == header[i].GetUInt32(), $"pool header word {i}");
                var free = new List<(uint Block, uint Size)>();
                for (uint node = z.U32(PoolAddress + 0x14); node != 0 && free.Count < 10000; node = z.U32(node))
                    free.Add((node, z.U32(node + 4)));
                JsonElement expectedFree = op.GetProperty("free");
                bool sameFree = free.Count == expectedFree.GetArrayLength();
                for (int i = 0; sameFree && i < free.Count; ++i)
                    sameFree = free[i].Block == expectedFree[i][0].GetUInt32() && free[i].Size == expectedFree[i][1].GetUInt32();
                Check(sameFree, "pool free list");
                Check(Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(z.Span(PoolAddress, size))).Equals(op.GetProperty("sha1").GetString(),
                    StringComparison.OrdinalIgnoreCase), "pool buffer bytes");
            }
        }
        // Destructible stages and hidden-part bits (00556360 / 0057a490 / 00440a10 on fake defs, instances and models in the unicorn heap):
        // the structures are laid out at the same addresses; each call's piece states are written, then the stage of every piece
        // and the five-plus partBits words are compared (the bits accumulate across the calls of a row, the lifecycle).
        const uint HeapAddress = 0x40000000;
        foreach (JsonElement c in Rows(document, "destructible"))
        {
            byte[] heap = Convert.FromBase64String(c.GetProperty("heap").GetString()!);
            var z = new T6.Content.Loader.XMemory();
            z.Map(HeapAddress, (uint)heap.Length + 0x1000, "destructible oracle");
            heap.CopyTo(z.Span(HeapAddress, heap.Length));
            uint def = c.GetProperty("def").GetUInt32(), model = c.GetProperty("model").GetUInt32();
            uint inst = c.GetProperty("inst").GetUInt32(), bits = c.GetProperty("bits").GetUInt32();
            int pieces = c.GetProperty("pieces").GetInt32();
            foreach (JsonElement call in c.GetProperty("calls").EnumerateArray())
            {
                ++count;
                byte[] states = Convert.FromBase64String(call.GetProperty("states").GetString()!);
                states.CopyTo(z.Span(z.U32(inst + 4), states.Length));
                for (int p = 0; p < pieces; ++p)
                    Check(T6ServerGame.Destructible_StageIndex(z, def, p, z.I16(z.U32(inst + 4) + (uint)(p * 0x18))) == (int)call.GetProperty("stage")[p].GetUInt32(), $"destructible stage of piece {p}");
                T6ServerGame.Destructible_HiddenParts(z, z, inst, bits);
                for (int k = 0; k < 8; ++k)
                    Check(z.U32(bits + (uint)(k * 4)) == call.GetProperty("bits")[k].GetUInt32(), $"destructible hidden part word {k}");
            }
            foreach (JsonElement lookup in c.GetProperty("lookups").EnumerateArray())
            {
                ++count;
                bool hit = T6ServerGame.XModelBoneIndex(z, model, lookup.GetProperty("name").GetUInt32(), out int index);
                Check(hit == (lookup.GetProperty("hit").GetInt32() != 0) && (!hit || index == lookup.GetProperty("index").GetInt32()), "destructible bone lookup");
            }
        }
        Console.WriteLine($"projectile oracle: {count} routine runs, {failures} failures, {exactAngles}/{angleCases} angle results bit-exact");
        return failures == 0 ? 0 : 1;
    }
}
