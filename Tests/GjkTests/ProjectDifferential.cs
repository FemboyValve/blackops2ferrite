using System.Numerics;
using System.Text.Json;
using T6.Game;

/// <summary>Replays project.json (probe_project.py) through <see cref="T6GjkProject.Project"/>, bit for bit.</summary>
static class ProjectDifferential
{
    static float F(JsonElement e) => BitConverter.UInt32BitsToSingle(e.GetUInt32());
    static Vector3 V(JsonElement e) => new(F(e[0]), F(e[1]), F(e[2]));

    internal static int Run(string path)
    {
        var vectors = JsonDocument.Parse(Oracle.Read(path)).RootElement;
        int bad = 0, total = 0, pairs = 0, triples = 0;
        T6GjkSolver.Trace = m => { if (m == "project pair") ++pairs; else if (m == "project triple") ++triples; };
        foreach (var v in vectors.EnumerateArray())
        {
            ++total;
            var planes = new T6GeomPlaneArray();
            foreach (var p in v.GetProperty("planes").EnumerateArray())
            {
                T6GeomPlane plane = planes.Allocate()!;
                plane.Normal = V(p.GetProperty("n"));
                plane.Arm = V(p.GetProperty("arm"));
                plane.Dist = F(p.GetProperty("dist"));
                plane.Lambda = F(p.GetProperty("lambda"));
                plane.RightSide = F(p.GetProperty("rs"));
                plane.Enabled = p.GetProperty("enabled").GetInt32() != 0;
                plane.Walkable = p.GetProperty("walkable").GetInt32() != 0;
                plane.NoPushOut = p.GetProperty("npo").GetInt32() != 0;
            }
            Vector3 result = T6GjkProject.Project(V(v.GetProperty("start")), planes);
            var expected = v.GetProperty("result").EnumerateArray().Select(e => e.GetUInt32()).ToArray();
            uint[] actual = [BitConverter.SingleToUInt32Bits(result.X), BitConverter.SingleToUInt32Bits(result.Y),
                BitConverter.SingleToUInt32Bits(result.Z)];
            bool ok = actual.SequenceEqual(expected);
            var lambdas = v.GetProperty("lambdas").EnumerateArray().Select(e => e.GetUInt32()).ToArray();
            for (int i = 0; i < lambdas.Length; ++i)
                ok &= BitConverter.SingleToUInt32Bits(planes.Slots[i].Lambda) == lambdas[i];
            if (!ok && bad++ < 5)
                Console.WriteLine($"  vector {total - 1}: result {string.Join(",", actual.Select(a => a.ToString("x8")))} " +
                    $"retail {string.Join(",", expected.Select(a => a.ToString("x8")))}");
        }
        T6GjkSolver.Trace = null;
        Console.WriteLine($"  coverage: pair {pairs}, triple {triples}");
        if (bad != 0)
            throw new Exception($"{bad}/{total} differ");
        return total;
    }
}
