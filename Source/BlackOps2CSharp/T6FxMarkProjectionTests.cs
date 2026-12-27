using System.Numerics;
using System.Text.Json;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("fx-mark-projection-client")]
    static void ReplayClientMarkProjection(T6HudRig rig)
    {
        string? fixture = null;
        for (string? dir = AppContext.BaseDirectory; dir != null; dir = Path.GetDirectoryName(dir))
        {
            string candidate = Path.Combine(dir, "Tests", "ViewOracle", "Data", "fx_mark_projection_client.json");
            if (File.Exists(candidate)) { fixture = candidate; break; }
        }
        using var oracle = JsonDocument.Parse(File.ReadAllText(fixture ?? throw new FileNotFoundException("Run fx_mark_projection_client_oracle.py.")));
        foreach (var row in oracle.RootElement.GetProperty("clipping").EnumerateArray())
        {
            var input = row.GetProperty("vertices").EnumerateArray().Select(v =>
            { var f = Floats(v); return new T6FxMarkProjection.ClipPoint(new(f[0], f[1], f[2]), new(f[3], f[4], f[5])); }).ToArray();
            var p = Floats(row.GetProperty("plane"));
            var output = new T6FxMarkProjection.ClipPoint[15];
            int count = T6FxMarkProjection.Clip(input, output, new(p[0], p[1], p[2], p[3]));
            rig.Check(count == row.GetProperty("count").GetInt32(), "unchanged original clipping winding count");
            uint[] expected = row.GetProperty("output").EnumerateArray().Select(x => x.GetUInt32()).ToArray();
            for (int i = 0; i < count; ++i)
            {
                var o = output[i]; float[] values = [o.Position.X, o.Position.Y, o.Position.Z, o.Weights.X, o.Weights.Y, o.Weights.Z];
                for (int lane = 0; lane < 6; ++lane)
                    rig.Check(BitConverter.SingleToUInt32Bits(values[lane]) == expected[i * 6 + lane], "complete client clipping position and barycentric bits");
            }
        }
        foreach (var row in oracle.RootElement.GetProperty("planes").EnumerateArray())
        {
            var center = Floats(row.GetProperty("origin")); var axes = row.GetProperty("axes").EnumerateArray().Select(Floats).ToArray();
            Vector3 V(float[] f) => new(f[0], f[1], f[2]);
            var planes = T6FxMarkProjection.Planes(V(center), V(axes[0]), V(axes[1]), V(axes[2]), row.GetProperty("radius").GetSingle());
            uint[] expected = row.GetProperty("output").EnumerateArray().Select(x => x.GetUInt32()).ToArray();
            rig.Check(planes.Length == row.GetProperty("count").GetInt32(), "original mark projection has six planes");
            for (int i = 0; i < planes.Length; ++i)
                for (int lane = 0; lane < 4; ++lane)
                    rig.Check(BitConverter.SingleToUInt32Bits(planes[i][lane]) == expected[i * 4 + lane], "unchanged original clip-plane component bits");
        }
        static float[] Floats(JsonElement values) => values.EnumerateArray().Select(x => x.GetSingle()).ToArray();
    }
}
