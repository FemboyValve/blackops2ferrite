using System.Numerics;
using System.Text.Json;
using T6.Content;
using T6.Content.Loader;

internal static class DpvsOccluderChecks
{
    internal static int Run(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = document.RootElement;
        if (root.GetProperty("sha256").GetString() != "293647b8c9adac63a54eb21f1add24ca5aee8c0219814409b6c84c4bf457e2ce" ||
            root.GetProperty("function").GetString() != "0075ec10" || root.GetProperty("test").GetString() != "0075e540" ||
            root.GetProperty("partial").GetString() != "0075e730" || root.GetProperty("initializer").GetString() != "00b4b5a0" ||
            !root.GetProperty("initializedMask").EnumerateArray().Select(v => v.GetUInt32()).SequenceEqual(new uint[] { uint.MaxValue, uint.MaxValue, uint.MaxValue, 0 }) ||
            root.GetProperty("hooks").GetArrayLength() != 0 || root.GetProperty("seams").GetArrayLength() != 0)
            throw new InvalidDataException("Occluder original provenance mismatch");
        int checks = 0;
        foreach (var item in root.GetProperty("partialCases").EnumerateArray())
        {
            float[] bounds = item.GetProperty("bounds").EnumerateArray().Select(v => v.GetSingle()).ToArray();
            Vector3 mins = new(bounds[0], bounds[1], bounds[2]), maxs = new(bounds[3], bounds[4], bounds[5]);
            Vector4[] planes = Planes(item.GetProperty("planeBits"));
            if (T6DpvsOccluders.Test(mins, maxs, planes) != item.GetProperty("test").GetBoolean())
                throw new Exception($"Original occluder test mismatch {item.GetProperty("index")}");
            int count = planes.Length / 5;
            bool kept = T6DpvsOccluders.Filter(mins, maxs, planes, ref count);
            if (kept != item.GetProperty("kept").GetBoolean() || count != item.GetProperty("count").GetInt32() ||
                !Bits(planes).SequenceEqual(item.GetProperty("after").EnumerateArray().Select(v => v.GetUInt32())))
                throw new Exception($"Original partial occluder filter mismatch {item.GetProperty("index")}");
            checks += 4;
        }
        foreach (var item in root.GetProperty("cases").EnumerateArray())
        {
            byte[] snapshot = Convert.FromBase64String(item.GetProperty("memory").GetString()!);
            var memory = new XMemory();
            uint memoryBase = root.GetProperty("memoryBase").GetUInt32();
            memory.Map(memoryBase, (uint)snapshot.Length, "unchanged original occluder traversal input fixture");
            snapshot.CopyTo(memory.Span(memoryBase, snapshot.Length));
            Vector4[] planes = item.GetProperty("planeBits").EnumerateArray().Select(p => Planes(p)[0]).ToArray();
            Vector4[] occluders = Planes(item.GetProperty("occluderBits"));
            byte[] models = Bytes(item.GetProperty("initialModels")), surfaces = Bytes(item.GetProperty("initialSurfaces"));
            T6DpvsStaticVisibility.MarkTree(memory, root.GetProperty("dpvs").GetUInt32(), root.GetProperty("tree").GetUInt32(), planes, models, surfaces, occluders);
            if (!models.SequenceEqual(Bytes(item.GetProperty("models"))) || !surfaces.SequenceEqual(Bytes(item.GetProperty("surfaces"))) ||
                !Bits(occluders).SequenceEqual(item.GetProperty("after").EnumerateArray().Select(v => v.GetUInt32())))
                throw new Exception($"Original occluder traversal mismatch {item.GetProperty("index")}");
            checks += 3;
        }
        if (root.GetProperty("cellFunction").GetString() != "0075f080")
            throw new InvalidDataException("Original cell owner provenance mismatch");
        foreach (var item in root.GetProperty("cellCases").EnumerateArray())
        {
            byte[] snapshot = Convert.FromBase64String(item.GetProperty("memory").GetString()!);
            var memory = new XMemory();
            uint memoryBase = root.GetProperty("memoryBase").GetUInt32();
            memory.Map(memoryBase, (uint)snapshot.Length, "unchanged original first-root cell input fixture");
            snapshot.CopyTo(memory.Span(memoryBase, snapshot.Length));
            Vector4[] planes = item.GetProperty("planeBits").EnumerateArray().Select(p => Planes(p)[0]).ToArray();
            byte[] models = Bytes(item.GetProperty("initialModels")), surfaces = Bytes(item.GetProperty("initialSurfaces"));
            int result = T6DpvsStaticVisibility.MarkCell(memory, root.GetProperty("dpvs").GetUInt32(), root.GetProperty("cell").GetUInt32(),
                planes, models, surfaces, Planes(item.GetProperty("occluderBits")));
            if (result != item.GetProperty("result").GetInt32() || !models.SequenceEqual(Bytes(item.GetProperty("models"))) ||
                !surfaces.SequenceEqual(Bytes(item.GetProperty("surfaces"))))
                throw new Exception($"Original first-root cell owner mismatch {item.GetProperty("index")}");
            checks += 3;
        }
        return checks;
    }

    static byte[] Bytes(JsonElement item) => item.EnumerateArray().Select(v => v.GetByte()).ToArray();
    static Vector4[] Planes(JsonElement item)
    {
        float[] values = item.EnumerateArray().Select(v => BitConverter.UInt32BitsToSingle(v.GetUInt32())).ToArray();
        return Enumerable.Range(0, values.Length / 4).Select(i => new Vector4(values[i * 4], values[i * 4 + 1], values[i * 4 + 2], values[i * 4 + 3])).ToArray();
    }
    static IEnumerable<uint> Bits(IEnumerable<Vector4> planes) => planes.SelectMany(p => new[]
    {
        BitConverter.SingleToUInt32Bits(p.X), BitConverter.SingleToUInt32Bits(p.Y),
        BitConverter.SingleToUInt32Bits(p.Z), BitConverter.SingleToUInt32Bits(p.W)
    });
}
