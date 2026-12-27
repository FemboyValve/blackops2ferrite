using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using T6.Content.Loader;

namespace T6.Game;

/// <summary>Replays Tests/WeaponOracle/physcollmap_oracle.py's corpus (the image's 008852d0 / 00884870 / 00885170 over PhysGeomList
/// scenes) through <see cref="T6PhysCollmapTrace"/> by raw float bits.</summary>
public static class T6PhysCollmapOracle
{
    const uint Base = 0x10000;
    static float F(JsonElement v) => BitConverter.UInt32BitsToSingle(v.GetUInt32());
    static uint Bits(float f) => BitConverter.SingleToUInt32Bits(f);

    sealed class Scene(XMemory memory)
    {
        public readonly XMemory Memory = memory;
        uint next_ = Base;
        public uint Alloc(uint size)
        {
            uint address = next_;
            next_ += (size + 15u) & ~15u;
            return address;
        }
        public void Bits3(uint address, JsonElement bits)
        {
            for (int i = 0; i < 3; ++i)
                Memory.W32(address + (uint)i * 4, bits[i].GetUInt32());
        }
    }

    public static int Run(string path)
    {
        using var file = File.OpenRead(path);
        using var zip = new GZipStream(file, CompressionMode.Decompress);
        using var doc = JsonDocument.Parse(zip);
        int count = 0, failures = 0;
        foreach (JsonElement c in doc.RootElement.GetProperty("cases").EnumerateArray())
        {
            ++count;
            var memory = new XMemory();
            memory.Map(Base, 0x40000, "physcollmap oracle");
            var scene = new Scene(memory);
            JsonElement geoms = c.GetProperty("geoms");
            uint list = scene.Alloc(12);
            uint array = scene.Alloc((uint)Math.Max(1, geoms.GetArrayLength()) * (uint)L.PhysGeomInfo.Size);
            memory.W32(list + (uint)L.PhysGeomList.count, (uint)geoms.GetArrayLength());
            memory.W32(list + (uint)L.PhysGeomList.geoms, array);
            int index = 0;
            foreach (JsonElement g in geoms.EnumerateArray())
            {
                uint info = array + (uint)index++ * (uint)L.PhysGeomInfo.Size;
                if (g.ValueKind == JsonValueKind.Null)
                    continue;
                uint brush = scene.Alloc((uint)L.BrushWrapper.Size);
                memory.W32(info + (uint)L.PhysGeomInfo.brush, brush);
                scene.Bits3(brush + (uint)L.BrushWrapper.mins, g.GetProperty("mins"));
                scene.Bits3(brush + (uint)L.BrushWrapper.maxs, g.GetProperty("maxs"));
                memory.W32(brush + (uint)L.BrushWrapper.contents, g.GetProperty("contents").GetUInt32());
                for (int k = 0; k < 6; ++k)
                {
                    memory.W32(brush + (uint)L.BrushWrapper.axial_cflags + (uint)k * 4, g.GetProperty("axial_c")[k].GetUInt32());
                    memory.W32(brush + (uint)L.BrushWrapper.axial_sflags + (uint)k * 4, g.GetProperty("axial_s")[k].GetUInt32());
                }
                JsonElement sides = g.GetProperty("sides");
                uint sideArray = scene.Alloc((uint)Math.Max(1, sides.GetArrayLength()) * (uint)L.cbrushside_t.Size);
                memory.W32(brush + (uint)L.BrushWrapper.numsides, (uint)sides.GetArrayLength());
                memory.W32(brush + (uint)L.BrushWrapper.sides, sideArray);
                int sideIndex = 0;
                foreach (JsonElement s in sides.EnumerateArray())
                {
                    uint side = sideArray + (uint)sideIndex++ * (uint)L.cbrushside_t.Size;
                    uint plane = scene.Alloc((uint)L.cplane_s.Size);
                    scene.Bits3(plane + (uint)L.cplane_s.normal, s.GetProperty("normal"));
                    memory.W32(plane + (uint)L.cplane_s.dist, s.GetProperty("dist").GetUInt32());
                    memory.W32(side + (uint)L.cbrushside_t.plane, plane);
                    memory.W32(side + (uint)L.cbrushside_t.cflags, s.GetProperty("cflags").GetUInt32());
                    memory.W32(side + (uint)L.cbrushside_t.sflags, s.GetProperty("sflags").GetUInt32());
                }
            }

            Span<float> start = [F(c.GetProperty("start")[0]), F(c.GetProperty("start")[1]), F(c.GetProperty("start")[2])];
            Span<float> end = [F(c.GetProperty("end")[0]), F(c.GetProperty("end")[1]), F(c.GetProperty("end")[2])];
            var work = new T6PhysCollmapTrace.Work(start, end, F(c.GetProperty("radius")), F(c.GetProperty("offset")),
                c.GetProperty("contents").GetUInt32());
            JsonElement normal = c.GetProperty("normal");
            var state = new T6EntityCapsuleTrace.State
            {
                Fraction = F(c.GetProperty("initial")),
                Normal = new Vector3(F(normal[0]), F(normal[1]), F(normal[2])),
                SurfaceFlags = c.GetProperty("iflags")[0].GetUInt32(),
                Contents = c.GetProperty("iflags")[1].GetUInt32(),
                AllSolid = c.GetProperty("allsolid").GetInt32() != 0,
            };
            if (c.GetProperty("kind").GetString() == "moving")
                T6PhysCollmapTrace.Trace(memory, work, list, state);
            else
                T6PhysCollmapTrace.Test(memory, work, list, state);

            JsonElement r = c.GetProperty("result");
            bool ok = Bits(state.Fraction) == r.GetProperty("fraction").GetUInt32()
                && Bits(state.Normal.X) == r.GetProperty("normal")[0].GetUInt32()
                && Bits(state.Normal.Y) == r.GetProperty("normal")[1].GetUInt32()
                && Bits(state.Normal.Z) == r.GetProperty("normal")[2].GetUInt32()
                && state.SurfaceFlags == r.GetProperty("surface").GetUInt32()
                && state.Contents == r.GetProperty("contents").GetUInt32()
                && state.AllSolid == (r.GetProperty("allsolid").GetInt32() != 0)
                && state.StartSolid == (r.GetProperty("startsolid").GetInt32() != 0)
                && state.Walkable == (r.GetProperty("walkable").GetInt32() != 0);
            if (!ok && ++failures <= 30)
                Console.WriteLine($"FAIL phys collmap {count} ({c.GetProperty("kind").GetString()}): fraction {Bits(state.Fraction):x8}/{r.GetProperty("fraction").GetUInt32():x8} " +
                    $"normal {Bits(state.Normal.X):x8},{Bits(state.Normal.Y):x8},{Bits(state.Normal.Z):x8} expected {r.GetProperty("normal")} " +
                    $"contents {state.Contents:x8}/{r.GetProperty("contents").GetUInt32():x8} solids {state.StartSolid}/{state.AllSolid}");
        }
        Console.WriteLine($"Phys collmap native replay: {count} cases, {failures} failures (raw float bits, no NaN normalization)");
        return failures == 0 ? 0 : 1;
    }
}
