using System.Numerics;
using System.Text.Json;
using Ferrite.Managed;
using T6.Content;
using T6.Content.Loader;

internal static class DpvsPortalCommand
{
    internal static int Run(string[] args)
    {
        if (args.Length != 1) throw new ArgumentException("dpvs-portal requires an original walk oracle");
        using var document = JsonDocument.Parse(File.ReadAllBytes(args[0]));
        JsonElement root = document.RootElement;
        if (root.GetProperty("sha256").GetString() != "293647b8c9adac63a54eb21f1add24ca5aee8c0219814409b6c84c4bf457e2ce" ||
            root.GetProperty("function").GetString() != "007207b0" || root.GetProperty("hooks").GetArrayLength() != 1 ||
            root.GetProperty("hooks")[0].GetString() != "read-only R_AddCellSurfaces 0071fc10 argument observation" ||
            !root.GetProperty("mappedCodeBytesUnchanged").GetBoolean() || root.GetProperty("seams").GetArrayLength() != 0)
            throw new InvalidDataException("Portal oracle provenance mismatch");
        static float[] Floats(JsonElement value) => value.EnumerateArray().Select(v => BitConverter.UInt32BitsToSingle(v.GetUInt32())).ToArray();
        static Vector4 Plane(JsonElement value) { float[] f = Floats(value); return new(f[0], f[1], f[2], f[3]); }
        static uint[] Bits(Vector4 p) => [BitConverter.SingleToUInt32Bits(p.X), BitConverter.SingleToUInt32Bits(p.Y), BitConverter.SingleToUInt32Bits(p.Z), BitConverter.SingleToUInt32Bits(p.W)];
        int checks = 0;
        foreach (JsonElement item in root.GetProperty("cases").EnumerateArray())
        {
            uint address = root.GetProperty("memoryBase").GetUInt32();
            byte[] bytes = Convert.FromBase64String(item.GetProperty("memory").GetString()!);
            var memory = new XMemory(); memory.Map(address, (uint)bytes.Length, "original portal ownership fixture");
            bytes.AsSpan().CopyTo(memory.Span(address, bytes.Length));
            var actual = new List<(int Cell, Vector4[] Planes)>();
            Vector4[] planes = item.GetProperty("planesBits").EnumerateArray().Select(Plane).ToArray();
            var input = new T6DpvsPortalInputs(Floats(root.GetProperty("inverseBits")), Plane(root.GetProperty("nearBits")),
                item.GetProperty("farBits").ValueKind == JsonValueKind.Null ? null : Plane(item.GetProperty("farBits")), .02f, .7f,
                item.GetProperty("walkLimit").GetInt32(), item.GetProperty("minDepth").GetInt32())
                { ForceInvisibleCellIndices = item.GetProperty("forceInvisible").EnumerateArray().Select(v => v.GetInt32()).ToArray() };
            int[] submitted = T6DpvsPortalVisibility.Walk(memory, root.GetProperty("cells").GetUInt32(), root.GetProperty("cellCount").GetInt32(), 0,
                Vector3.Zero, Floats(root.GetProperty("matrixBits")), planes, input, [], (cell, p) => actual.Add((cell, p)));
            JsonElement[] expected = item.GetProperty("records").EnumerateArray().ToArray();
            if (actual.Count != expected.Length) throw new Exception($"Portal record count case {item.GetProperty("index")}: {actual.Count} != {expected.Length}");
            ++checks;
            for (int i = 0; i < actual.Count; ++i)
            {
                if (actual[i].Cell != expected[i].GetProperty("cell").GetInt32())
                    throw new Exception($"Portal submission order case {item.GetProperty("index")} record {i}: {actual[i].Cell}");
                JsonElement[] wanted = expected[i].GetProperty("planesBits").EnumerateArray().ToArray();
                if (wanted.Length != actual[i].Planes.Length) throw new Exception($"Portal plane count case {item.GetProperty("index")} record {i}: {actual[i].Planes.Length} != {wanted.Length}");
                for (int j = 0; j < wanted.Length; ++j)
                    if (!Bits(actual[i].Planes[j]).SequenceEqual(wanted[j].EnumerateArray().Select(v => v.GetUInt32())))
                        throw new Exception($"Portal plane bits case {item.GetProperty("index")} record {i} plane {j}: {string.Join(',', Bits(actual[i].Planes[j]).Select(v => v.ToString("x8")))}");
                ++checks;
            }
            if (!submitted.SequenceEqual(actual.Select(r => r.Cell).Distinct())) throw new Exception("Portal submitted cell census mismatch");
            // Descriptor for the SAME original raw cell/portal graph; no scene/provider/world
            // publication is inferred from this numerical ownership fixture.
            const uint boundedWorld = 0x70000000;
            memory.Map(boundedWorld, (uint)L.GfxWorld.Size, "bounded original portal graph descriptor");
            memory.W32(boundedWorld + L.GfxWorld.cells, root.GetProperty("cells").GetUInt32());
            memory.W32(boundedWorld + L.GfxWorld.dpvsPlanes + L.GfxWorldDpvsPlanes.cellCount, root.GetProperty("cellCount").GetUInt32());
            using (var physical = new BoundedDemandChecks.PhysicalResource())
            {
                using var boundedMatrix = new T6DpvsBuffer<float>(physical, 16, ExternalContentSourceAllocationClass.Temporary);
                Floats(root.GetProperty("matrixBits")).AsSpan().CopyTo(boundedMatrix.Values);
                using var boundedOccluders = new T6DpvsBuffer<Vector4>(physical, 0, ExternalContentSourceAllocationClass.Temporary);
                int record = 0;
                using (var boundedWalk = new T6BoundedDpvsPortalWalk(physical, memory, boundedWorld, 0, 0,
                    Vector3.Zero, boundedMatrix, boundedOccluders, input, default, (cell, observed) =>
                    {
                        if (record >= actual.Count || cell != actual[record].Cell || observed.Length != actual[record].Planes.Length)
                            throw new Exception("Bounded original portal submission differs");
                        for (int j = 0; j < observed.Length; ++j)
                            if (!Bits(observed[j]).SequenceEqual(Bits(actual[record].Planes[j])))
                                throw new Exception("Bounded original portal plane bits differ");
                        ++record;
                    }))
                {
                    boundedWalk.Run(0, planes);
                    if (record != actual.Count || !boundedWalk.SubmittedCells.SequenceEqual(submitted))
                        throw new Exception("Bounded original portal record/cell census differs");
                }
                checks += record + 1;
            }
            if (!bytes.SequenceEqual(memory.Span(address, bytes.Length).ToArray())) throw new Exception("Portal walk modified persistent loaded source arrays");
            checks += 2;
        }
        if (root.GetProperty("inverseFunction").GetString() != "00598400" || root.GetProperty("hullFunction").GetString() != "004c1130")
            throw new InvalidDataException("Portal leaf owner provenance mismatch");
        foreach (JsonElement item in root.GetProperty("inverseCases").EnumerateArray())
        {
            uint[] actual = T6DpvsPortalMatrix.Inverse(Floats(item.GetProperty("inputBits"))).Select(BitConverter.SingleToUInt32Bits).ToArray();
            if (!actual.SequenceEqual(item.GetProperty("outputBits").EnumerateArray().Select(v => v.GetUInt32()))) throw new Exception("Original portal inverse bits differ");
            ++checks;
        }
        Span<Vector2> boundedHull = stackalloc Vector2[64];
        foreach (JsonElement item in root.GetProperty("hullCases").EnumerateArray())
        {
            float[] input = Floats(item.GetProperty("inputBits"));
            Vector2[] points = Enumerable.Range(0, input.Length / 2).Select(i => new Vector2(input[i * 2], input[i * 2 + 1])).ToArray();
            Vector2[] chargedPoints = points.ToArray();
            uint[] actual = T6DpvsPortalHull.Build(points).SelectMany(v => new[] { BitConverter.SingleToUInt32Bits(v.X), BitConverter.SingleToUInt32Bits(v.Y) }).ToArray();
            if (!actual.SequenceEqual(item.GetProperty("outputBits").EnumerateArray().Select(v => v.GetUInt32()))) throw new Exception("Original portal hull bits differ");
            ++checks;
            if (chargedPoints.Length <= 64)
            {
                int count = T6BoundedDpvsHull.Build(chargedPoints, boundedHull);
                uint[] boundedBits = boundedHull[..count].ToArray().SelectMany(v => new[] { BitConverter.SingleToUInt32Bits(v.X), BitConverter.SingleToUInt32Bits(v.Y) }).ToArray();
                if (!boundedBits.SequenceEqual(actual)) throw new Exception("Bounded original portal hull bits differ");
                ++checks;
            }
        }
        Console.WriteLine($"dpvs-portal: {checks} checks passed; original traversal submissions/planes and inverse/hull bits, no call substitutions");
        return 0;
    }
}
