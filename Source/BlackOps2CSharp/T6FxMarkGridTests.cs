using System.Numerics;
using System.Text.Json;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("fx-mark-grid-client")]
    static void ReplayClientMarkGrid(T6HudRig rig)
    {
        string? fixture = null;
        for (string? dir = AppContext.BaseDirectory; dir != null; dir = Path.GetDirectoryName(dir))
        {
            string candidate = Path.Combine(dir, "Tests", "ViewOracle", "Data", "fx_mark_grid_client.json");
            if (File.Exists(candidate)) { fixture = candidate; break; }
        }
        using var oracle = JsonDocument.Parse(File.ReadAllText(fixture ?? throw new FileNotFoundException("Run fx_mark_grid_client_oracle.py.")));
        var grid = new T6FxMarkGrid();
        foreach (var row in oracle.RootElement.GetProperty("cases").EnumerateArray())
        {
            float[] f = row.GetProperty("position").EnumerateArray().Select(x => x.GetSingle()).ToArray();
            Vector3 position = new(f[0], f[1], f[2]);
            var cell = T6FxMarkGrid.FromPosition(position);
            int[] expected = row.GetProperty("cell").EnumerateArray().Select(x => x.GetInt32()).ToArray();
            rig.Check(cell == new T6FxMarkGrid.Cell((short)expected[0], (short)expected[1], (short)expected[2]), "complete retail cell conversion including signed floor and short wrap");
            rig.Check(T6FxMarkGrid.Hash(cell) == row.GetProperty("hash").GetInt32(), "retail packed signed cell hash");
            grid.Reset();
            rig.Check(grid.TooManyMarks(position) == row.GetProperty("absent").GetBoolean(), "complete retail empty bucket admission");
            int[] collision = row.GetProperty("collision").EnumerateArray().Select(x => x.GetInt32()).ToArray();
            Vector3 collisionPosition = new((collision[0] + .25f) * 20, (collision[1] + .25f) * 20, (collision[2] + .25f) * 20);
            for (int i = 0; i < 31; ++i) grid.Add(collisionPosition);
            for (int i = 0; i < row.GetProperty("count").GetInt32(); ++i) grid.Add(position);
            rig.Check(grid.TooManyMarks(position) == row.GetProperty("occupied").GetBoolean(), "complete retail linked collision bucket admission threshold");
        }

        var pool = new T6FxMarkPool();
        T6FxMarkPool.Point[] vertices = [new(Vector3.Zero, Vector2.Zero, Vector3.UnitZ), new(Vector3.UnitX, Vector2.Zero, Vector3.UnitZ), new(Vector3.UnitY, Vector2.Zero, Vector3.UnitZ)];
        var world = new T6FxMarkPool.Context(0, 0, 0, 0, 0);
        ushort Add(T6FxMarkPool.Context context, T6FxMarkPool.Fade fade = default) => pool.Allocate(1,
            [new(0, 1, 2, context)], vertices, new(-1, 0, 0), 1, Vector3.UnitX, uint.MaxValue, fade);
        for (int i = 0; i < 4; ++i) Add(world);
        for (int i = 0; i < 4; ++i) Add(world with { ModelTypeAndSurface = 0x40, ModelIndex = 2 });
        rig.Check(!pool.UpdateGrid(500) && pool.GridUsedEntries == 0, "grid does not update at exactly 500 milliseconds");
        rig.Check(pool.UpdateGrid(1) && pool.TooManyMarksInVicinity(new(-1, 0, 0)), "world and static marks jointly reach the original eight-mark admission threshold");
        rig.Check(pool.TimeSinceGridUpdate == 1 && pool.GridUsedEntries == 1, "grid subtracts one period and groups matching cells");
        pool.Reset();
        for (int i = 0; i < 8; ++i) Add(world with { ModelTypeAndSurface = 0xc0, ModelIndex = 12 });
        Add(world with { ModelTypeAndSurface = 0xe0 });
        pool.UpdateGrid(501);
        rig.Check(pool.GridUsedEntries == 0 && !pool.TooManyMarksInVicinity(new(-1, 0, 0)), "DObj and viewmodel marks are absent from density admission");
        pool.Reset();
        ushort expiredWorld = Add(world, new(100, 50));
        ushort expiredStatic = Add(world with { ModelTypeAndSurface = 0x40, ModelIndex = 2 }, new(100, 50));
        ushort expiredBody = Add(world with { ModelTypeAndSurface = 0xc0, ModelIndex = 12 }, new(100, 50));
        ushort boundary = Add(world, new(101, 50));
        pool.BeginFrame();
        foreach (ushort h in new[] { expiredWorld, expiredStatic, expiredBody, boundary }) pool.Visit(h, 101);
        pool.UpdateGrid(1501);
        rig.Check(pool.ActiveCount == 2 && pool.FreedCount == 2 && pool.GridUsedEntries == 1, "periodic cleanup frees expired world and static marks while retaining age-limit equality and DObj lifecycle ownership");
        rig.Check(pool.TimeSinceGridUpdate == 1001, "a long grid interval subtracts only once");
        pool.UpdateGrid(0);
        rig.Check(pool.TimeSinceGridUpdate == 501 && pool.FreedCount == 2, "next update consumes one retained interval without freeing marks twice");
        pool.Reset();
        rig.Check(pool.TimeSinceGridUpdate == 0 && pool.GridUsedEntries == 0, "map reset clears admission hash and its timer");
    }
}
