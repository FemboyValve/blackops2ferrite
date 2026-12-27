using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using static T6.Game.T6FxEvaluation;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("authored-fx")]
    static void CheckAuthoredFx(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var g = rig.Game;
        g.G_SetupWeaponDef();
        var bytes = new byte[508 * 4];
        for (int i = 0; i < 508; ++i) BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4), T6FxRandom.Words[i]);
        rig.Check(Convert.ToHexString(SHA256.HashData(bytes)).Equals("190e7e36eae41a2dc5cde3c074fc8161f755f498b6310a548c8c04904f26f405", StringComparison.OrdinalIgnoreCase),
            "FX random table is byte-exact actual t6mp00c70b20, independently equal to server00acf318");
        // Independent Unicorn execution of actual t6mp00696620. No managed
        // evaluator, RNG or formulas were used to produce these six outputs.
        foreach (var f in new (int Seed, int Base, int Amplitude, ushort Wind, ushort Target, float Interp, int Expected)[]
        {
            (0, 100, 0, 0, 0, 0, 100), (23, 1000, 350, 0, 0, 0, 1216),
            (478, 400, 1200, 0, 0, 0, 1256), (113, 450, 100, 10, 900, .25f, 591),
            (479, -200, 65535, 1, 123, .8f, 916), (13, 17, -1, 0, 0, 0, 17)
        })
            rig.Check(Life(f.Seed, new(f.Base, f.Amplitude), f.Wind, f.Target, f.Interp) == f.Expected,
                $"actual client lifespan oracle seed={f.Seed}");
        // Actual t6mp0080dc40 native return xmm0, captured independently.
        foreach (var f in new (FloatRange In, FloatRange Out, Vector3 Position, uint Bits)[]
        {
            (new(0, 0), new(0, 0), new(3, 4, 12), 0x3f800000),
            (new(10, 20), new(0, 0), new(15, 0, 0), 0x3f400000),
            (new(0, 0), new(10, 20), new(15, 0, 0), 0x3e800000),
            (new(10, 20), new(10, 20), new(15, 0, 0), 0x3e800000),
            (new(10, 20), new(10, 20), new(5, 0, 0), 0),
            (new(10, 20), new(10, 20), new(50, 0, 0), 0)
        })
            rig.Check(BitConverter.SingleToUInt32Bits(DistanceFade(f.In, f.Out, Vector3.Zero, f.Position)) == f.Bits,
                $"actual client distance fade oracle position={f.Position}");
        // Actual client0080e640 SSE four-lane result, including rounding at
        // non-dyadic random/sample fractions. Reproduced by independent Unicorn.
        foreach (var f in new (uint B0, uint A0, uint B1, uint A1, float Random, float Time, uint[] Bits)[]
        {
            (0x04030201, 0x281e140a, 0x50463c32, 0x786e645a, 0, .25f, [0x41540000, 0x41840000, 0x419e0000, 0x41b80000]),
            (0x04030201, 0x281e140a, 0x50463c32, 0x786e645a, 1, .25f, [0x41f00000, 0x42200000, 0x42480000, 0x42700000]),
            (0xff102030, 0x11020304, 0xffaabbcc, 0x22334455, .3f, .75f, [0x4306eccd, 0x42ee9998, 0x42cf599a, 0x433b6ccc])
        })
        {
            Vector4 color = InterpolateColor(f.B0, f.A0, f.B1, f.A1, f.Random, f.Time);
            for (int lane = 0; lane < 4; ++lane)
                rig.Check(BitConverter.SingleToUInt32Bits(color[lane]) == f.Bits[lane], $"actual client color interpolation oracle lane={lane}");
        }
        VisualSample[] nativeColors =
        [
            new(new(0xff102030, 0, 0, Vector2.One, 1), new(0x11020304, 0, 0, Vector2.Zero, 0)),
            new(new(0xffaabbcc, 0, 0, Vector2.One, 1), new(0x22334455, 0, 0, Vector2.Zero, 0))
        ];
        // Full actual004c4730, including source CRT initialized SIMD globals,
        // calls actual0080e640 then actual byte packing; no mirrored packing.
        foreach (var f in new (int Seed, float Time, float Distance, float Occlusion, uint Expected)[]
        {
            (0, .25f, 1, 1, 0x6f1d2730), (23, .75f, .5f, .25f, 0x1d7c8c9d),
            (478, 0, 1, 1, 0x7f081018), (113, 1, 1, 1, 0x4c495a6b)
        })
            rig.Check(Evaluate(nativeColors, 1, 0x8000, f.Seed, f.Time, 1000, new(0, 0), f.Distance,
                f.Occlusion, new(1, 0)).Color == f.Expected, $"actual client packed base-color oracle seed={f.Seed}");
        var roots = new List<uint>();
        foreach (string name in new[] { "frag_grenade_mp", "mk48_mp", "mp7_mp", "hamr_mp" })
        {
            uint w = g.G_GetWeaponForFullName(name);
            var def = g.WeaponDefs.Def(w);
            roots.Add(def.viewFlashEffect); roots.Add(def.worldFlashEffect); roots.Add(def.projTrailEffect);
        }
        var graph = T6FxGraph.Capture(g.Database.Memory, roots.ToArray());
        rig.Check(graph.Effects.Count == 15, "actual Raid four-weapon graph capture has all15 unique authored effects");
        var types = graph.Effects.Values.SelectMany(e => e.Elements).GroupBy(e => e.Type).ToDictionary(e => e.Key, e => e.Count());
        foreach (var f in new (byte Type, int Count)[] { (0, 27), (3, 16), (4, 12), (5, 1), (8, 4), (12, 12) })
            rig.Check(types.GetValueOrDefault(f.Type) == f.Count, $"actual graph type={f.Type} count={f.Count}");
        var trail = graph.Effects.Values.Single(e => e.Name == "weapon/grenade/fx_trail_grenade").Elements.Single();
        rig.Check(trail.Trail is not null && trail.Trail.SplitDistance > 0 && trail.Trail.RepeatDistance > 0 &&
            trail.Trail.Vertices.Length > 0 && trail.Trail.Indices.Length > 0, "frag trail captures authored geometry, split spacing and repeat distance");
        foreach (var e in graph.Effects.Values.SelectMany(e => e.Elements).Where(e => e.Type != 12))
        {
            rig.Check(e.Visuals.Length == e.VisualIntervals + 1, "authored visual sample intervals include terminal endpoint");
            rig.Check(e.Velocities.Length == e.VelocityIntervals + 1, "authored velocity sample intervals include terminal endpoint");
        }
        rig.Check(DistanceFade(new(10, 20), new(0, 0), Vector3.Zero, new(20, 0, 0)) == .5f,
            "source fade-in range decreases over its authored distance interval");
        rig.Check(DistanceFade(new(0, 0), new(10, 20), Vector3.Zero, new(20, 0, 0)) == .5f,
            "source fade-out range increases over its authored distance interval");
        rig.Check(OcclusionFade(-1, .2f, .8f, 100, 100) == .2f && OcclusionFade(200, .2f, .8f, 100, 100) == .8f,
            "negative source time does not move occlusion and forward fade clamps to actual query target");
        var single = TexCoords(new(0, 255, 255, 255, 255, 255, 1), 0, 0, 100, 1);
        rig.Check(single == new TextureRect(0, 0, 1, 1), "one-entry atlas returns full texture before other-field decoding");
        var sequenced = TexCoords(new(2, 0, 0, 0, 2, 1, 8), 0, 6, 0, 100);
        rig.Check(sequenced == new TextureRect(.5f, .5f, .25f, .5f), "source sequenced atlas uses authored entry mask, columns and rows");
        // FX_GetSpriteTexCoords 00549570 has no count-0 refusal: count - 1 wraps, so the frame is unmasked.
        var empty = TexCoords(new(0, 0, 0, 0, 0, 0, 0), 0, 0, 0, 100);
        rig.Check(empty == new TextureRect(0, 0, 1, 1), "a count-0 atlas at frame 0 draws the full texture as retail does");
        var emptyGrid = TexCoords(new(0, 3, 0, 0, 2, 2, 0), 0, 0, 0, 100);
        rig.Check(emptyGrid == new TextureRect(.75f, 0, .25f, .25f), "a count-0 atlas keeps its authored index unmasked");
    }
}
