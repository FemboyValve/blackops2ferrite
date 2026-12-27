using System.Numerics;
using System.Text.Json;
using T6.Game;

/// <summary>Replays query.json.gz (probe_query.py): gjk_trace_aabb and sort_gi_list, bit for bit.</summary>
static class QueryDifferential
{
    static Vector3 V(JsonElement e) => new(BitConverter.UInt32BitsToSingle(e[0].GetUInt32()),
        BitConverter.UInt32BitsToSingle(e[1].GetUInt32()), BitConverter.UInt32BitsToSingle(e[2].GetUInt32()));

    internal static (int TraceAabb, int Sort) Run(string path)
    {
        var root = JsonDocument.Parse(Oracle.Read(path)).RootElement;
        int bad = 0, traces = 0, sorts = 0;
        foreach (var v in root.GetProperty("trace_aabb").EnumerateArray())
        {
            ++traces;
            bool hit = T6GjkQueryOutput.TraceAabb(V(v[0]), V(v[1]), V(v[2]), V(v[3]), out float t);
            bool expected = v[4].GetInt32() != 0;
            bool ok = hit == expected && (!hit || BitConverter.SingleToUInt32Bits(t) == v[5].GetUInt32());
            if (!ok && bad++ < 5)
                Console.WriteLine($"  trace_aabb {traces - 1}: {hit} {t:R}, retail {expected} " +
                    $"{BitConverter.UInt32BitsToSingle(v[5].GetUInt32()):R}");
        }
        foreach (var v in root.GetProperty("sort_gi_list").EnumerateArray())
        {
            ++sorts;
            var infos = v[0].EnumerateArray().Select(e => new T6GjkGeomInfo
            {
                Cg = null!,
                HitTime = BitConverter.UInt32BitsToSingle(e.GetUInt32()),
            }).ToList();
            var list = new List<T6GjkGeomInfo>(infos);
            T6GjkTrace.SortGiList(list, 0, list.Count);
            int[] order = [.. list.Select(info => infos.IndexOf(info))];
            if (!order.SequenceEqual(v[1].EnumerateArray().Select(e => e.GetInt32())) && bad++ < 5)
                Console.WriteLine($"  sort_gi_list {sorts - 1}: {string.Join(',', order)}");
        }
        if (bad != 0)
            throw new Exception($"{bad} of {traces + sorts} differ");
        return (traces, sorts);
    }
}
