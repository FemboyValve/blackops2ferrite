using System.Numerics;
using System.Text.Json;
using T6.Content;
using T6.Content.Loader;

internal static class DpvsStaticCommand
{
    internal static int Run(string[] args)
    {
        if (args.Length < 1 || args.Length > 3) { Console.Error.WriteLine("dpvs-static <aabb-oracle.json> [occluder-oracle.json] [frustum-oracle.json]"); return 2; }
        using var document = JsonDocument.Parse(File.ReadAllBytes(args[0]));
        var root = document.RootElement;
        if (root.GetProperty("sha256").GetString() != "293647b8c9adac63a54eb21f1add24ca5aee8c0219814409b6c84c4bf457e2ce" ||
            root.GetProperty("function").GetString() != "0075ec10" ||
            root.GetProperty("hooks").GetArrayLength() != 0 || root.GetProperty("seams").GetArrayLength() != 0)
            throw new InvalidDataException("Static DPVS oracle provenance mismatch");
        int checks = 0;
        static byte[] Bytes(JsonElement item) => item.EnumerateArray().Select(v => v.GetByte()).ToArray();
        foreach (var item in root.GetProperty("cases").EnumerateArray())
        {
            byte[] snapshot = Convert.FromBase64String(item.GetProperty("memory").GetString()!);
            var memory = new XMemory();
            uint memoryBase = root.GetProperty("memoryBase").GetUInt32();
            memory.Map(memoryBase, (uint)snapshot.Length, "unchanged original DPVS input fixture");
            snapshot.AsSpan().CopyTo(memory.Span(memoryBase, snapshot.Length));
            Vector4[] planes = item.GetProperty("planeBits").EnumerateArray().Select(p =>
            {
                float[] f = p.EnumerateArray().Select(v => BitConverter.UInt32BitsToSingle(v.GetUInt32())).ToArray();
                return new Vector4(f[0], f[1], f[2], f[3]);
            }).ToArray();
            byte[] models = Bytes(item.GetProperty("initialModels")), surfaces = Bytes(item.GetProperty("initialSurfaces"));
            T6DpvsStaticVisibility.MarkTree(memory, root.GetProperty("dpvs").GetUInt32(), root.GetProperty("tree").GetUInt32(), planes, models, surfaces);
            if (!models.SequenceEqual(Bytes(item.GetProperty("models"))) || !surfaces.SequenceEqual(Bytes(item.GetProperty("surfaces"))))
                throw new Exception($"Static DPVS original mismatch in case {item.GetProperty("index")} recursive={item.GetProperty("recursive")}");
            checks += 2;
            byte[] beforeModels = (byte[])models.Clone(), beforeSurfaces = (byte[])surfaces.Clone();
            bool rejected = false;
            try { T6DpvsStaticVisibility.MarkTree(memory, 0, 0, planes, models, surfaces, occluderCount: 1); }
            catch (NotSupportedException) { rejected = true; }
            if (!rejected || !models.SequenceEqual(beforeModels) || !surfaces.SequenceEqual(beforeSurfaces))
                throw new Exception("Missing camera occlusion must reject before visibility mutation");
            ++checks;
        }
        if (root.GetProperty("cellForPoint").GetString() != "0071bf00")
            throw new InvalidDataException("Point-cell oracle provenance mismatch");
        foreach (var item in root.GetProperty("pointCases").EnumerateArray())
        {
            byte[] snapshot = Convert.FromBase64String(item.GetProperty("memory").GetString()!);
            var memory = new XMemory();
            uint memoryBase = root.GetProperty("memoryBase").GetUInt32();
            memory.Map(memoryBase, (uint)snapshot.Length, "unchanged original point-cell input fixture");
            snapshot.AsSpan().CopyTo(memory.Span(memoryBase, snapshot.Length));
            float[] point = item.GetProperty("pointBits").EnumerateArray().Select(v => BitConverter.UInt32BitsToSingle(v.GetUInt32())).ToArray();
            int cell = T6DpvsStaticVisibility.CellForPoint(memory, root.GetProperty("pointWorld").GetUInt32(), new Vector3(point[0], point[1], point[2]));
            if (cell != item.GetProperty("cell").GetInt32()) throw new Exception("Original DPVS point-cell mismatch");
            ++checks;
        }
        if (args.Length >= 2) checks += DpvsOccluderChecks.Run(args[1]);
        if (args.Length == 3) checks += DpvsFrustumChecks.Run(args[2]);
        Console.WriteLine($"{checks} unchanged-original static DPVS and point-cell checks passed");
        return 0;
    }
}
