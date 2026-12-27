using System.Numerics;
using System.Text.Json;
using T6.Content;

internal static class DpvsCameraCommand
{
    internal static int Run(string[] args)
    {
        if (args.Length is < 1 or > 2) { Console.Error.WriteLine("dpvs-camera <camera-whole-original-oracle.json> [world-dispatch-original-oracle.json]"); return 2; }
        using var document = JsonDocument.Parse(File.ReadAllBytes(args[0]));
        var root = document.RootElement;
        if (root.GetProperty("sha256").GetString() != "293647b8c9adac63a54eb21f1add24ca5aee8c0219814409b6c84c4bf457e2ce" ||
            root.GetProperty("execution").GetString() != "whole-original-unicorn-finite-inputs" ||
            !root.GetProperty("functions").EnumerateArray().Select(v => v.GetString()).SequenceEqual(new[] { "0050ea60", "00528970", "004bcc60" }) ||
            root.GetProperty("hooks").GetArrayLength() != 0 || root.GetProperty("seams").GetArrayLength() != 0)
            throw new InvalidDataException("Original camera oracle provenance mismatch");
        static float[] Floats(JsonElement value) => value.EnumerateArray().Select(v => BitConverter.UInt32BitsToSingle(v.GetUInt32())).ToArray();
        static Vector3 Vec(float[] a, int i) => new(a[i], a[i + 1], a[i + 2]);
        int checks = 0;
        void Equal(float[] actual, JsonElement expected, string name, JsonElement item)
        {
            if (!actual.Select(BitConverter.SingleToUInt32Bits).SequenceEqual(expected.EnumerateArray().Select(v => v.GetUInt32())))
                throw new Exception($"Original camera {name} mismatch in case {item.GetProperty("index")}");
            ++checks;
        }
        foreach (var item in root.GetProperty("cases").EnumerateArray())
        {
            float[] origin = Floats(item.GetProperty("originBits")), axis = Floats(item.GetProperty("axisBits"));
            Vector3[] axes = [Vec(axis, 0), Vec(axis, 3), Vec(axis, 6)];
            float[] inputs = Floats(item.GetProperty("projectionInputs")), view = new float[16], projection = new float[16];
            T6DpvsCamera.View(Vec(origin, 0), axes, view); Equal(view, item.GetProperty("viewBits"), "view", item);
            T6DpvsCamera.Projection(inputs[0], inputs[1], inputs[2], projection); Equal(projection, item.GetProperty("projectionBits"), "projection", item);
            float[] product = T6DpvsCamera.ViewProjection(Vec(origin, 0), axes, inputs[0], inputs[1], inputs[2]);
            Equal(product, item.GetProperty("productBits"), "composed product", item);
            // The composition feeds the actual frustum owner, retaining the original matrix storage.
            Vector4[] sides = [new(1, 0, 0, 1), new(-1, 0, 0, 1), new(0, 1, 0, 1), new(0, -1, 0, 1)];
            byte[] frustum = Enumerable.Repeat((byte)0x5a, 80).ToArray();
            T6DpvsFrustum.Write(product, sides, frustum);
            if (!frustum.SequenceEqual(item.GetProperty("frustumBytes").EnumerateArray().Select(v => v.GetByte())))
                throw new Exception($"Whole original camera/frustum composition mismatch in case {item.GetProperty("index")}");
            ++checks;
        }
        foreach (var item in root.GetProperty("productCases").EnumerateArray())
        {
            float[] left = Floats(item.GetProperty("leftBits")), right = Floats(item.GetProperty("rightBits"));
            float[] output = item.GetProperty("alias").GetInt32() switch { 1 => left, 2 => right, _ => new float[16] };
            T6DpvsCamera.Multiply44(left, right, output); Equal(output, item.GetProperty("afterBits"), "alias product", item);
        }
        float[] invalidOutput = Enumerable.Repeat(17f, 16).ToArray();
        bool rejected = false;
        try { T6DpvsCamera.View(Vector3.Zero, new Vector3[2], invalidOutput); }
        catch (ArgumentException) { rejected = true; }
        if (!rejected || invalidOutput.Any(f => f != 17)) throw new Exception("Invalid camera axes mutated output");
        ++checks;
        if (args.Length == 2)
        {
            using var dispatchDocument = JsonDocument.Parse(File.ReadAllBytes(args[1]));
            var dispatch = dispatchDocument.RootElement;
            if (dispatch.GetProperty("sha256").GetString() != "293647b8c9adac63a54eb21f1add24ca5aee8c0219814409b6c84c4bf457e2ce" ||
                dispatch.GetProperty("execution").GetString() != "whole-original-unicorn" ||
                !dispatch.GetProperty("functions").EnumerateArray().Select(v => v.GetString()).SequenceEqual(new[] { "007227b0", "005468c0", "0071fc10", "0071fba0" }) ||
                dispatch.GetProperty("hooks").GetArrayLength() != 0 || dispatch.GetProperty("seams").GetArrayLength() != 0)
                throw new InvalidDataException("Original outside/single-cell dispatch provenance mismatch");
            foreach (var item in dispatch.GetProperty("cases").EnumerateArray())
            {
                int[] selected = T6DpvsStaticVisibility.SourceCameraSubmittedCells(item.GetProperty("cameraIndex").GetInt32(), item.GetProperty("cellCount").GetInt32());
                if (!selected.SequenceEqual(item.GetProperty("submittedCells").EnumerateArray().Select(v => v.GetInt32())))
                    throw new Exception($"Original world dispatch mismatch: {item}");
                ++checks;
            }
        }
        Console.WriteLine($"{checks} original camera checks passed; no scene/portal/render publication claimed");
        return 0;
    }
}
