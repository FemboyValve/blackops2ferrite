using System.Numerics;
using System.Text.Json;
using T6.Content;
using T6.Content.Loader;

internal static class DpvsFrustumChecks
{
    internal static int Run(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        JsonElement root = document.RootElement;
        if (root.GetProperty("sha256").GetString() != "293647b8c9adac63a54eb21f1add24ca5aee8c0219814409b6c84c4bf457e2ce" ||
            root.GetProperty("function").GetString() != "0071aca0" ||
            root.GetProperty("execution").GetString() != "whole-original-win32-hardware" ||
            !root.GetProperty("mappedCodeBytesUnchanged").GetBoolean() || root.GetProperty("romPage").GetString() != "00d1f000" ||
            root.GetProperty("hooks").GetArrayLength() != 0 || root.GetProperty("seams").GetArrayLength() != 0)
            throw new InvalidDataException("Original frustum oracle provenance mismatch");
        int checks = 0;
        static float[] Floats(JsonElement value) => value.EnumerateArray().Select(v => BitConverter.UInt32BitsToSingle(v.GetUInt32())).ToArray();
        static byte[] Bytes(JsonElement value) => value.EnumerateArray().Select(v => v.GetByte()).ToArray();
        foreach (JsonElement item in root.GetProperty("cases").EnumerateArray())
        {
            float[] matrix = Floats(item.GetProperty("matrixBits"));
            Vector4[] sides = item.GetProperty("sideBits").EnumerateArray().Select(p =>
            {
                float[] values = Floats(p);
                return new Vector4(values[0], values[1], values[2], values[3]);
            }).ToArray();
            byte[] output = Bytes(item.GetProperty("initial"));
            T6DpvsFrustum.Write(matrix, sides, output);
            if (!output.SequenceEqual(Bytes(item.GetProperty("after"))))
                throw new Exception($"Whole original frustum output mismatch case {item.GetProperty("index")}: {Convert.ToHexString(output)}");
            ++checks;
            Vector4[] planes = T6DpvsFrustum.Planes(matrix, sides);
            for (int i = 0; i < planes.Length; ++i)
            {
                Vector4 plane = planes[i];
                int offset = i * T6DpvsFrustum.PlaneSize;
                float[] actual = [plane.X, plane.Y, plane.Z, plane.W];
                for (int j = 0; j < 4; ++j)
                    if (BitConverter.SingleToInt32Bits(actual[j]) != BitConverter.ToInt32(output, offset + j * 4))
                        throw new Exception("Frustum vector output changed original coefficient bits");
                ++checks;
            }
            byte[] before = (byte[])output.Clone();
            bool rejected = false;
            try { T6DpvsFrustum.Write(matrix.AsSpan(0, 15), sides, output); }
            catch (ArgumentException) { rejected = true; }
            if (!rejected || !output.SequenceEqual(before)) throw new Exception("Invalid matrix mutated frustum output");
            ++checks;
        }
        if (root.GetProperty("cellFunction").GetString() != "0075f080") throw new InvalidDataException("Frustum cell composition provenance mismatch");
        foreach (JsonElement item in root.GetProperty("cellCases").EnumerateArray())
        {
            byte[] snapshot = Convert.FromBase64String(item.GetProperty("memory").GetString()!);
            var memory = new XMemory();
            uint memoryBase = root.GetProperty("memoryBase").GetUInt32();
            memory.Map(memoryBase, (uint)snapshot.Length, "unchanged original frustum/cell input fixture");
            snapshot.AsSpan().CopyTo(memory.Span(memoryBase, snapshot.Length));
            float[] matrix = Floats(item.GetProperty("matrixBits"));
            Vector4[] sides = item.GetProperty("sideBits").EnumerateArray().Select(p =>
            {
                float[] values = Floats(p);
                return new Vector4(values[0], values[1], values[2], values[3]);
            }).ToArray();
            byte[] models = new byte[4], surfaces = new byte[4];
            int result = T6DpvsStaticVisibility.MarkCellFromFrustum(memory, root.GetProperty("dpvs").GetUInt32(), root.GetProperty("cell").GetUInt32(),
                matrix, sides, models, surfaces, ReadOnlySpan<Vector4>.Empty);
            if (result != item.GetProperty("result").GetInt32() || !models.SequenceEqual(Bytes(item.GetProperty("models"))) || !surfaces.SequenceEqual(Bytes(item.GetProperty("surfaces"))))
                throw new Exception($"Whole original frustum/cell composition mismatch case {item.GetProperty("index")}");
            checks += 3;
        }
        Console.WriteLine($"{checks} whole original frustum producer checks passed");
        return checks;
    }
}
