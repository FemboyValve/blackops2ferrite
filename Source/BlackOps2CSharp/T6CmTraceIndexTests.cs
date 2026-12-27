using System.Numerics;
using Ferrite.Managed;

namespace T6.Game;

internal static class T6CmTraceIndexTests
{
    // The broad phase of T6CmTrace (T6CmTraceIndex) against the walk over every primitive of the level: the same
    // traces both ways, compared bit for bit (fraction, normal, flags, contents, solid bits, walkable, source ids).
    [HudSuite("cm-trace-index")]
    static void IndexedTracesMatchTheFullWalk(T6HudRig rig)
    {
        CollisionQueryGeometry geometry = rig.Game.LevelCollision.Geometry;
        rig.Check(geometry.Brushes.Count + geometry.Triangles.Count >= 64, "the level's query geometry is large enough to be indexed");
        bool wasEnabled = T6CmTraceIndex.Enabled;
        try
        {
            T6CmTraceIndex.Enabled = true;
            rig.Check(T6CmTraceIndex.For(geometry) is not null, "the level's query geometry has an index");
            Vector3 low = new(float.MaxValue), high = new(float.MinValue);
            foreach (CollisionQueryBrush brush in geometry.Brushes)
            { low = Vector3.Min(low, brush.BoundsMin); high = Vector3.Max(high, brush.BoundsMax); }
            foreach (CollisionQueryTriangle triangle in geometry.Triangles)
            { low = Vector3.Min(low, Vector3.Min(triangle.A, Vector3.Min(triangle.B, triangle.C)));
              high = Vector3.Max(high, Vector3.Max(triangle.A, Vector3.Max(triangle.B, triangle.C))); }
            var random = new Random(0x7436);
            (Vector3 Mins, Vector3 Maxs)[] boxes =
            [
                (Vector3.Zero, Vector3.Zero),                       // a point (bullets, sight)
                (new(-15, -15, 0), new(15, 15, 70)),                // a standing player
                (new(-15, -15, 0), new(15, 15, 50)),                // crouched
                (new(-15, -15, 18), new(15, 15, 48)),               // the bot path prediction box
                (new(-4, -4, -4), new(4, 4, 4)),                    // a grenade
                (new(-28, -28, -46), new(28, 28, 10)),              // a flying path box
                (new(-6, -6, 0), new(6, 6, 30)),
            ];
            uint[] masks = [0x2806831, 0x2810011, 0x820011, 0x1, 0x20000, uint.MaxValue];
            float[] lengths = [0f, 0.5f, 18f, 60f, 256f, 1200f, 8000f];
            int clips = 0, positions = 0, hits = 0, solid = 0, mismatches = 0;
            string first = "";
            for (int n = 0; n < 16000; ++n)
            {
                // Starts near the geometry: on a primitive (so traces start in, on and just off surfaces) or anywhere.
                Vector3 start;
                int pick = random.Next(3);
                if (pick == 0 && geometry.Triangles.Count != 0)
                {
                    CollisionQueryTriangle t = geometry.Triangles[random.Next(geometry.Triangles.Count)];
                    float u = random.NextSingle(), v = random.NextSingle() * (1 - u);
                    start = t.A + (t.B - t.A) * u + (t.C - t.A) * v;
                }
                else if (pick == 1 && geometry.Brushes.Count != 0)
                {
                    CollisionQueryBrush b = geometry.Brushes[random.Next(geometry.Brushes.Count)];
                    start = new(Lerp(b.BoundsMin.X, b.BoundsMax.X), Lerp(b.BoundsMin.Y, b.BoundsMax.Y), Lerp(b.BoundsMin.Z, b.BoundsMax.Z));
                }
                else start = new(Lerp(low.X, high.X), Lerp(low.Y, high.Y), Lerp(low.Z, high.Z));
                start += new Vector3(random.NextSingle() - .5f, random.NextSingle() - .5f, random.NextSingle() - .5f) * (random.Next(3) == 0 ? 0f : 80f);
                float length = lengths[random.Next(lengths.Length)];
                Vector3 direction = new(random.NextSingle() - .5f, random.NextSingle() - .5f, (random.NextSingle() - .5f) * (random.Next(2) == 0 ? 1f : .1f));
                if (random.Next(8) == 0) direction = new(0, 0, -1);
                if (random.Next(16) == 0) direction = new(1, 0, 0);
                Vector3 end = direction == Vector3.Zero || length == 0f ? start : start + Vector3.Normalize(direction) * length;
                var (mins, maxs) = boxes[random.Next(boxes.Length)];
                uint mask = masks[random.Next(masks.Length)];

                T6CmTraceIndex.Enabled = false;
                T6CmTrace.Result wantClip = T6CmTrace.Clip(geometry, start, end, mins, maxs, mask);
                T6CmTrace.Result wantPosition = T6CmTrace.PositionTest(geometry, start, mins, maxs, mask);
                T6CmTraceIndex.Enabled = true;
                T6CmTrace.Result gotClip = T6CmTrace.Clip(geometry, start, end, mins, maxs, mask);
                T6CmTrace.Result gotPosition = T6CmTrace.PositionTest(geometry, start, mins, maxs, mask);
                ++clips; ++positions;
                if (wantClip.Fraction < 1f) ++hits;
                if (wantPosition.StartSolid) ++solid;
                if (!Same(wantClip, gotClip) || !Same(wantPosition, gotPosition))
                {
                    if (mismatches++ == 0) first = $"start {start} end {end} mins {mins} maxs {maxs} mask {mask:x}: clip {wantClip} / {gotClip}, position {wantPosition} / {gotPosition}";
                }
            }
            rig.CheckEqual(mismatches, 0, $"indexed traces equal the full walk bit for bit ({first})");
            rig.Check(hits >= 4000 && solid >= 800, $"the corpus exercises hits and solid starts ({hits} hits, {solid} solid of {clips})");
            // A non-finite trace takes the full walk on both sides.
            Vector3 bad = new(float.NaN, 0, 0);
            rig.Check(Same(T6CmTrace.Clip(geometry, bad, Vector3.Zero, Vector3.Zero, Vector3.Zero, uint.MaxValue),
                Walk(() => T6CmTrace.Clip(geometry, bad, Vector3.Zero, Vector3.Zero, Vector3.Zero, uint.MaxValue))),
                "a non-finite trace is the full walk's result");

            float Lerp(float a, float b) => a + (b - a) * random.NextSingle();
        }
        finally { T6CmTraceIndex.Enabled = wasEnabled; }

        static T6CmTrace.Result Walk(Func<T6CmTrace.Result> trace)
        {
            T6CmTraceIndex.Enabled = false;
            try { return trace(); }
            finally { T6CmTraceIndex.Enabled = true; }
        }
        static uint B(float value) => BitConverter.SingleToUInt32Bits(value);
        static bool Same(in T6CmTrace.Result a, in T6CmTrace.Result b) =>
            B(a.Fraction) == B(b.Fraction) && B(a.Normal.X) == B(b.Normal.X) && B(a.Normal.Y) == B(b.Normal.Y) &&
            B(a.Normal.Z) == B(b.Normal.Z) && a.SurfaceFlags == b.SurfaceFlags && a.Contents == b.Contents &&
            a.StartSolid == b.StartSolid && a.AllSolid == b.AllSolid && a.Walkable == b.Walkable &&
            a.SourceGroup == b.SourceGroup && a.SourcePrimitive == b.SourcePrimitive;
    }
}
