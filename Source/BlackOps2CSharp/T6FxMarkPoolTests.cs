using System.Numerics;
using System.Text.Json;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("fx-mark-pool-client")]
    static void ClientMarkPool(T6HudRig rig)
    {
        string? fixture = null;
        for (string? dir = AppContext.BaseDirectory; dir != null; dir = Path.GetDirectoryName(dir))
        {
            string candidate = Path.Combine(dir, "Tests", "ViewOracle", "Data", "fx_mark_contexts_client.json");
            if (File.Exists(candidate)) { fixture = candidate; break; }
        }
        using var oracle = JsonDocument.Parse(File.ReadAllText(fixture ?? throw new FileNotFoundException("Run fx_mark_contexts_client_oracle.py.")));
        foreach (var row in oracle.RootElement.GetProperty("cases").EnumerateArray())
        {
            var a = Context(row.GetProperty("a")); var b = Context(row.GetProperty("b"));
            int result = T6FxMarkPool.Compare(a, b);
            rig.Check(result == row.GetProperty("comparison").GetInt32(), "unchanged client mark context total ordering");
            bool before = result != 0 ? result > 0 : row.GetProperty("indexA").GetInt32() < row.GetProperty("indexB").GetInt32();
            rig.Check(before == row.GetProperty("before").GetBoolean(), "unchanged client mark triangle predicate");
        }
        var pool = new T6FxMarkPool();
        T6FxMarkPool.Point[] vertices = [new(Vector3.Zero, Vector2.Zero, Vector3.UnitZ),
            new(Vector3.UnitX, Vector2.UnitX, Vector3.UnitZ), new(Vector3.UnitY, Vector2.UnitY, Vector3.UnitZ)];
        var world = new T6FxMarkPool.Context(0, 0, 0, 0, 0);
        ushort Add(T6FxMarkPool.Context context, int offset = 0) => pool.Allocate(1,
            [new(0, 1, 2, context)], vertices, new(offset, 0, 0), 1, Vector3.UnitX, 0xffc0b0a0, new(0, 0));
        for (int i = 0; i < 300; ++i) Add(world, i * 4);
        rig.Check(pool.ActiveCount == 256 && pool.AllocatedCount == 300 && pool.FreedCount == 44,
            "fixed 256 mark pool evicts old marks while preserving total allocation ownership");
        var newest = pool.Active().First(e => e.Value.Origin.X == 299 * 4);
        var geometry = pool.Geometry(newest.Value);
        rig.Check(geometry.Points.SequenceEqual(vertices) && geometry.Triangles[0].Context == world,
            "eviction preserves surviving grouped triangle, point, normal and lightmap geometry");
        pool.Reset();
        var body = world with { ModelTypeAndSurface = 0xc0, ModelIndex = 18, LightMap = 159 };
        var attached = body with { ModelTypeAndSurface = 0xc1, LightMap = 0 };
        Add(body); Add(attached);
        uint[] oldHidden = new uint[5], hidden = new uint[5]; hidden[4] = 1;
        pool.HideParts(18, oldHidden, hidden);
        rig.Check(pool.ActiveCount == 0, "fifth MSB hide word removes matching first-model bone and all attached-model marks");
        Add(body); pool.HideParts(18, hidden, hidden);
        rig.Check(pool.ActiveCount == 1, "unchanged hidden masks retain subsequently created marks");
        pool.DetachEntity(18);
        Add(body with { LightMap = 0 }); Add(body with { ModelTypeAndSurface = 0xc1 }); Add(body with { ModelTypeAndSurface = 0xc2 });
        pool.UpdateModels(18, [new(1, null), new(2, "tag_weapon"), new(3, "tag_weapon")], [new(1, null), new(3, "tag_weapon")]);
        rig.Check(pool.ActiveCount == 2 && pool.Active().Select(e => e.Value.Context.AttachedModel).Order().SequenceEqual(new[] { 0, 1 }),
            "removed DObj model retires its marks and shifts surviving later model indices");
        pool.UpdateModels(18, [new(1, null), new(3, "tag_weapon")], [new(1, null), new(3, "tag_changed")]);
        rig.Check(pool.ActiveCount == 1, "same model with a changed parent bone retires the attached marks");
        pool.Reset();
        var view = body with { ModelTypeAndSurface = 0xe0, ModelIndex = 0 };
        for (int i = 0; i < 7; ++i) rig.Check(pool.AdmitViewmodel(), "original viewmodel admission below seven");
        rig.Check(!pool.AdmitViewmodel(), "original eighth viewmodel admission rejected");
        Add(view); pool.ClearViewmodel();
        rig.Check(pool.ActiveCount == 0 && !pool.AdmitViewmodel(), "ClearViewmodelMarks preserves admission count");
        pool.DetachViewmodel(); rig.Check(pool.AdmitViewmodel(), "DetachAllViewmodel resets admission count");
        var faded = pool.Allocate(1, [new(0, 1, 2, world)], vertices, Vector3.Zero, 1, Vector3.UnitX, 0xff000000, new(100, 50));
        pool.BeginFrame(); rig.Check(pool.Visit(faded, 75), "mark remains admitted before its lifespan limit");
        pool.Visit(faded, 75);
        var value = pool.Active().Single(e => e.Handle == faded).Value;
        rig.Check(value.Age == 75 && pool.Alpha(value) == 127, "one source frame ages once across multiple publications and truncates faded alpha");
        pool.BeginFrame(); rig.Check(!pool.Visit(faded, 26), "expired mark excluded while retained for original LRU reclamation");
        pool.Reset();
        var maximumPoints = Enumerable.Range(0, 765).Select(i => new T6FxMarkPool.Point(new(i, i + 1, i + 2), Vector2.Zero, Vector3.UnitZ)).ToArray();
        var maximumTriangles = Enumerable.Range(0, 255).Select(i => new T6FxMarkPool.Triangle((ushort)(i * 3), (ushort)(i * 3 + 1), (ushort)(i * 3 + 2), world)).ToArray();
        for (int i = 0; i < 12; ++i) pool.Allocate(1, maximumTriangles, maximumPoints, Vector3.Zero, 1, Vector3.UnitX, uint.MaxValue, new(0, 0));
        rig.Check(pool.ActiveCount == 4 && pool.FreedCount == 8, "original 1536 point groups constrain large fragments and reclaim complete older marks");
        foreach (var e in pool.Active())
        {
            var copy = pool.Geometry(e.Value);
            rig.Check(copy.Triangles.SequenceEqual(maximumTriangles) && copy.Points.SequenceEqual(maximumPoints),
                "maximum-size fragment chains remain valid under point-pool pressure");
        }
        static T6FxMarkPool.Context Context(JsonElement values)
        { var v = values.EnumerateArray().Select(x => x.GetInt32()).ToArray(); return new((byte)v[0], (byte)v[1], (byte)v[2], (byte)v[3], (ushort)v[4]); }
    }
}
