using System.Numerics;
using T6.Content.Loader;
using L = T6.Content.Loader.L;

namespace T6.Game;

// ============================================================================
// Dynamic shattered glass shard simulation & fracturing:
//   When a client glass piece transitions to state 2 (shattered) outside an
//   initial game-state parse, its 2D outline polygon is fractured into
//   triangulated shards bounded by GlassDef's minShardSize, maxShardSize,
//   maxShards, and shardLifeProbablility. Each shard launches ballistically
//   along hitDir + radial spread from hitPos with angular velocity, falls
//   under gravity (-800 in/s^2), fades out over its final 0.6s, and retires
//   when its lifetime expires or on glass reset / state revert.
// ============================================================================
internal sealed class T6ClientGlassShards
{
    internal const float Gravity = -800f;
    internal const float DefaultLifetime = 2.5f;
    internal const float FadeDuration = 0.6f;
    internal const int MaxShardsPerPane = 32;
    internal const int MaxActiveShards = 256;

    internal readonly record struct FracturedTriangle(Vector2 A, Vector2 B, Vector2 C)
    {
        internal float Area => 0.5f * MathF.Abs((B.X - A.X) * (C.Y - A.Y) - (C.X - A.X) * (B.Y - A.Y));
    }

    internal struct ActiveShard
    {
        public int GlassIndex;
        public uint MaterialHeader;
        public Vector3 Position;
        public Vector3 Velocity;
        public Quaternion Rotation;
        public Vector3 AngularVelocity;
        public Vector3 LocalV0;
        public Vector3 LocalV1;
        public Vector3 LocalV2;
        public Vector3 LocalNormal;
        public Vector2 Uv0;
        public Vector2 Uv1;
        public Vector2 Uv2;
        public float HalfThickness;
        public float BoundingRadius;
        public float Age;
        public float Lifetime;
    }

    readonly List<ActiveShard> active = [];
    uint rngState = 0x51a77e1du;

    internal int Count => active.Count;

    internal ReadOnlySpan<ActiveShard> ActiveShards => System.Runtime.InteropServices.CollectionsMarshal.AsSpan(active);

    internal void Clear() => active.Clear();

    internal void RemoveForGlass(int glassIndex)
    {
        for (int i = active.Count - 1; i >= 0; --i)
        {
            if (active[i].GlassIndex == glassIndex)
                active.RemoveAt(i);
        }
    }

    internal void OnGlassStateChanged(
        XMemory memory,
        int index,
        uint glass,
        uint newState,
        Vector3 hitPos,
        Vector3 hitDir,
        bool gameState)
    {
        uint state = newState & 0xfu;
        if (state != 2u)
        {
            RemoveForGlass(index);
            return;
        }
        if (gameState)
            return;
        SpawnFromGlass(memory, index, glass, hitPos, hitDir);
    }

    internal void SpawnFromGlass(XMemory memory, int glassIndex, uint glass, Vector3 hitPos, Vector3 hitDir)
    {
        if (glass == 0) return;
        int numVerts = memory.U8(glass + L.Glass.numOutlineVerts);
        if (numVerts < 3 || numVerts > 64) return;
        uint outlinePtr = memory.U32(glass + L.Glass.outline);
        if (outlinePtr == 0) return;

        uint materialHeader = ResolveShardMaterialHeader(memory, glass);
        if (materialHeader == 0) return;

        uint glassDef = memory.U32(glass + L.Glass.glassDef);
        float minShardSize = glassDef != 0 ? memory.F32(glassDef + L.GlassDef.minShardSize) : 4f;
        float maxShardSize = glassDef != 0 ? memory.F32(glassDef + L.GlassDef.maxShardSize) : 16f;
        float lifeProb = glassDef != 0 ? memory.F32(glassDef + L.GlassDef.shardLifeProbablility) : 1f;
        int maxShards = glassDef != 0 ? memory.I32(glassDef + L.GlassDef.maxShards) : 16;

        Vector3 axis0 = ReadVec3(memory, glass + L.Glass.outlineAxis);
        Vector3 axis1 = ReadVec3(memory, glass + L.Glass.outlineAxis + 12u);
        Vector3 axis2 = ReadVec3(memory, glass + L.Glass.outlineAxis + 24u);
        Vector3 outlineOrigin = ReadVec3(memory, glass + L.Glass.outlineOrigin);
        float uvScale = memory.F32(glass + L.Glass.uvScale);
        float thickness = memory.F32(glass + L.Glass.thickness);

        Span<Vector2> outline = stackalloc Vector2[numVerts];
        for (int i = 0; i < numVerts; ++i)
        {
            uint addr = outlinePtr + (uint)(i * 8);
            outline[i] = new Vector2(memory.F32(addr), memory.F32(addr + 4u));
        }

        SpawnFromOutline(
            glassIndex,
            materialHeader,
            outline,
            axis0,
            axis1,
            axis2,
            outlineOrigin,
            uvScale,
            thickness,
            minShardSize,
            maxShardSize,
            maxShards,
            lifeProb,
            hitPos,
            hitDir);
    }

    internal void SpawnFromOutline(
        int glassIndex,
        uint materialHeader,
        ReadOnlySpan<Vector2> outline,
        Vector3 axis0,
        Vector3 axis1,
        Vector3 axis2,
        Vector3 outlineOrigin,
        float uvScale,
        float thickness,
        float minShardSize,
        float maxShardSize,
        int maxShards,
        float shardLifeProbability,
        Vector3 hitPos,
        Vector3 hitDir)
    {
        if (outline.Length < 3 || materialHeader == 0) return;

        // Replace any previous shards from the same glass index.
        RemoveForGlass(glassIndex);

        int clampedMax = maxShards <= 0 ? 16 : Math.Clamp(maxShards, 1, MaxShardsPerPane);
        uint seed = rngState ^ (uint)(glassIndex * 0x9e3779b9) ^ (uint)BitConverter.SingleToInt32Bits(hitPos.X);
        if (seed == 0) seed = 0x6d2b79f5u;

        List<FracturedTriangle> tris = FractureOutline(outline, minShardSize, maxShardSize, clampedMax, seed);
        if (tris.Count == 0) return;

        float prob = float.IsFinite(shardLifeProbability) && shardLifeProbability > 0f
            ? Math.Clamp(shardLifeProbability, 0f, 1f)
            : 1f;

        Vector3 frontNormal = NormalizeOrDefault(axis2, Vector3.UnitZ);
        float hitDirLenSq = hitDir.LengthSquared();
        bool hasHitDir = hitDirLenSq > 1e-6f;
        Vector3 launchDir = hasHitDir ? hitDir / MathF.Sqrt(hitDirLenSq) : frontNormal;
        float halfThickness = MathF.Abs(thickness) * 0.5f;

        int spawnedForPane = 0;
        for (int i = 0; i < tris.Count; ++i)
        {
            // Apply survival probability, guaranteeing at least one shard on the final candidate.
            if (prob < 1f && NextFloat() > prob && (spawnedForPane > 0 || i + 1 < tris.Count))
                continue;

            var tri = tris[i];
            Vector2 centroid2D = (tri.A + tri.B + tri.C) * (1f / 3f);
            Vector2 l0 = tri.A - centroid2D;
            Vector2 l1 = tri.B - centroid2D;
            Vector2 l2 = tri.C - centroid2D;

            Vector3 worldPos = outlineOrigin + axis0 * centroid2D.X + axis1 * centroid2D.Y + axis2 * (thickness * 0.5f);
            Vector3 localV0 = axis0 * l0.X + axis1 * l0.Y;
            Vector3 localV1 = axis0 * l1.X + axis1 * l1.Y;
            Vector3 localV2 = axis0 * l2.X + axis1 * l2.Y;

            float radius = MathF.Sqrt(MathF.Max(
                localV0.LengthSquared(),
                MathF.Max(localV1.LengthSquared(), localV2.LengthSquared()))) + halfThickness;

            Vector3 radial = worldPos - hitPos;
            float radialLenSq = radial.LengthSquared();
            Vector3 radialDir = radialLenSq > 1e-4f
                ? radial / MathF.Sqrt(radialLenSq)
                : RandomUnitVector();

            float forwardSpeed = hasHitDir
                ? 140f + NextFloat() * 120f
                : 40f + NextFloat() * 60f;
            float radialSpeed = 40f + NextFloat() * 80f;
            float upwardPop = 20f + NextFloat() * 60f;

            Vector3 velocity = launchDir * forwardSpeed + radialDir * radialSpeed;
            velocity.Z += upwardPop;

            Vector3 angularAxis = RandomUnitVector();
            float angularSpeed = 4f + NextFloat() * 10f;

            if (active.Count >= MaxActiveShards)
                active.RemoveAt(0);

            active.Add(new ActiveShard
            {
                GlassIndex = glassIndex,
                MaterialHeader = materialHeader,
                Position = worldPos,
                Velocity = velocity,
                Rotation = Quaternion.Identity,
                AngularVelocity = angularAxis * angularSpeed,
                LocalV0 = localV0,
                LocalV1 = localV1,
                LocalV2 = localV2,
                LocalNormal = frontNormal,
                Uv0 = tri.A * uvScale,
                Uv1 = tri.B * uvScale,
                Uv2 = tri.C * uvScale,
                HalfThickness = halfThickness,
                BoundingRadius = radius,
                Age = 0f,
                Lifetime = DefaultLifetime,
            });
            ++spawnedForPane;
        }
    }

    internal void Update(float deltaTime)
    {
        if (deltaTime <= 0f || active.Count == 0) return;

        for (int i = active.Count - 1; i >= 0; --i)
        {
            ActiveShard s = active[i];
            s.Age += deltaTime;
            if (s.Age >= s.Lifetime)
            {
                active.RemoveAt(i);
                continue;
            }

            s.Velocity.Z += Gravity * deltaTime;
            s.Position += s.Velocity * deltaTime;

            float omega = s.AngularVelocity.Length();
            if (omega > 1e-5f)
            {
                Quaternion dq = Quaternion.CreateFromAxisAngle(s.AngularVelocity / omega, omega * deltaTime);
                s.Rotation = Quaternion.Normalize(dq * s.Rotation);
            }

            active[i] = s;
        }
    }

    internal static uint ComputeShardColor(float age, float lifetime)
    {
        float remaining = lifetime - age;
        float alpha = remaining >= FadeDuration ? 1f : Math.Clamp(remaining / FadeDuration, 0f, 1f);
        byte a = (byte)Math.Clamp((int)(alpha * 255f + 0.5f), 0, 255);
        return 0x00ffffffu | ((uint)a << 24);
    }

    internal int EmitVerts(
        ReadOnlySpan<Vector4> planes,
        Func<uint, (List<T6ClientGlassRenderer.GeneratedVertex> Vertices, List<uint> Indices)> getBatch)
    {
        int emittedVertices = 0;
        for (int i = 0; i < active.Count; ++i)
        {
            ActiveShard s = active[i];
            if (!planes.IsEmpty)
            {
                Vector3 extent = new(s.BoundingRadius);
                if (T6ClientGlassRenderer.IsBoxCulled(s.Position - extent, s.Position + extent, planes))
                    continue;
            }

            var (vertices, indices) = getBatch(s.MaterialHeader);
            uint color = ComputeShardColor(s.Age, s.Lifetime);

            Vector3 worldNormal = Vector3.Transform(s.LocalNormal, s.Rotation);
            Vector3 backNormal = -worldNormal;
            Vector3 halfOffset = worldNormal * s.HalfThickness;

            Vector3 p0 = s.Position + Vector3.Transform(s.LocalV0, s.Rotation);
            Vector3 p1 = s.Position + Vector3.Transform(s.LocalV1, s.Rotation);
            Vector3 p2 = s.Position + Vector3.Transform(s.LocalV2, s.Rotation);

            uint baseVertex = (uint)vertices.Count;
            // Front face
            vertices.Add(new T6ClientGlassRenderer.GeneratedVertex(p0 + halfOffset, color, s.Uv0, worldNormal));
            vertices.Add(new T6ClientGlassRenderer.GeneratedVertex(p1 + halfOffset, color, s.Uv1, worldNormal));
            vertices.Add(new T6ClientGlassRenderer.GeneratedVertex(p2 + halfOffset, color, s.Uv2, worldNormal));
            // Back face (reversed winding so tumbling shards are double-sided)
            vertices.Add(new T6ClientGlassRenderer.GeneratedVertex(p0 - halfOffset, color, s.Uv0, backNormal));
            vertices.Add(new T6ClientGlassRenderer.GeneratedVertex(p1 - halfOffset, color, s.Uv1, backNormal));
            vertices.Add(new T6ClientGlassRenderer.GeneratedVertex(p2 - halfOffset, color, s.Uv2, backNormal));

            indices.Add(baseVertex);
            indices.Add(baseVertex + 1u);
            indices.Add(baseVertex + 2u);
            indices.Add(baseVertex + 3u);
            indices.Add(baseVertex + 5u);
            indices.Add(baseVertex + 4u);

            emittedVertices += 6;
        }
        return emittedVertices;
    }

    internal static List<FracturedTriangle> FractureOutline(
        ReadOnlySpan<Vector2> outline,
        float minShardSize,
        float maxShardSize,
        int maxShards,
        uint seed = 0x12345678u)
    {
        var result = new List<FracturedTriangle>();
        if (outline.Length < 3 || maxShards <= 0) return result;

        int limit = Math.Clamp(maxShards, 1, MaxShardsPerPane);
        float minSize = float.IsFinite(minShardSize) && minShardSize > 0.5f ? minShardSize : 4f;
        float maxSize = float.IsFinite(maxShardSize) && maxShardSize > minSize
            ? maxShardSize
            : MathF.Max(minSize * 2.5f, 16f);

        byte[] baseIndices = T6ClientGlassRenderer.TriangulateOutline(outline);
        for (int t = 0; t + 2 < baseIndices.Length; t += 3)
        {
            var tri = new FracturedTriangle(outline[baseIndices[t]], outline[baseIndices[t + 1]], outline[baseIndices[t + 2]]);
            if (tri.Area > 1e-3f)
                result.Add(tri);
        }

        if (result.Count == 0) return result;

        // If the initial polygon triangulation already exceeds the shard cap, keep the largest triangles.
        if (result.Count > limit)
        {
            result.Sort((a, b) => b.Area.CompareTo(a.Area));
            result.RemoveRange(limit, result.Count - limit);
            return result;
        }

        uint state = seed == 0 ? 0x12345678u : seed;
        int minTarget = Math.Min(limit, 6);

        // Iteratively split the largest-edge triangle along its longest edge until all shards
        // fit within maxShardSize (and at least minTarget shards when size permits) or limit is reached.
        while (result.Count < limit)
        {
            int bestIdx = -1;
            float bestEdge = 0f;
            int bestLongestEdgeId = 0;

            for (int i = 0; i < result.Count; ++i)
            {
                var tri = result[i];
                float ab = Vector2.Distance(tri.A, tri.B);
                float bc = Vector2.Distance(tri.B, tri.C);
                float ca = Vector2.Distance(tri.C, tri.A);

                int edgeId = 0;
                float longest = ab;
                if (bc > longest) { longest = bc; edgeId = 1; }
                if (ca > longest) { longest = ca; edgeId = 2; }

                if (longest > bestEdge)
                {
                    bestEdge = longest;
                    bestIdx = i;
                    bestLongestEdgeId = edgeId;
                }
            }

            if (bestIdx < 0) break;
            if (bestEdge <= minSize * 1.5f) break;
            if (bestEdge <= maxSize && result.Count >= minTarget) break;

            // Deterministic xorshift32 for jagged, natural split ratio in [0.35, 0.65].
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            float splitT = 0.35f + (state & 0xFFFFu) * (0.30f / 65535f);

            var target = result[bestIdx];
            FracturedTriangle child0, child1;
            if (bestLongestEdgeId == 0)
            {
                Vector2 m = Vector2.Lerp(target.A, target.B, splitT);
                child0 = new FracturedTriangle(target.A, m, target.C);
                child1 = new FracturedTriangle(m, target.B, target.C);
            }
            else if (bestLongestEdgeId == 1)
            {
                Vector2 m = Vector2.Lerp(target.B, target.C, splitT);
                child0 = new FracturedTriangle(target.A, target.B, m);
                child1 = new FracturedTriangle(target.A, m, target.C);
            }
            else
            {
                Vector2 m = Vector2.Lerp(target.C, target.A, splitT);
                child0 = new FracturedTriangle(target.A, target.B, m);
                child1 = new FracturedTriangle(m, target.B, target.C);
            }

            if (child0.Area <= 1e-3f || child1.Area <= 1e-3f) break;

            result[bestIdx] = child0;
            result.Add(child1);
        }

        return result;
    }

    internal static uint ResolveShardMaterialHeader(XMemory memory, uint glass)
    {
        uint glassDef = memory.U32(glass + L.Glass.glassDef);
        if (glassDef == 0) return 0;
        uint mat = memory.U32(glassDef + L.GlassDef.shardMaterial);
        if (mat == 0)
            mat = memory.U32(glassDef + L.GlassDef.crackedMaterial);
        if (mat == 0)
            mat = memory.U32(glassDef + L.GlassDef.pristineMaterial);
        return mat;
    }

    float NextFloat()
    {
        uint x = rngState;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        rngState = x;
        return (x & 0x00FFFFFFu) * (1f / 16777216f);
    }

    Vector3 RandomUnitVector()
    {
        float z = NextFloat() * 2f - 1f;
        float phi = NextFloat() * MathF.Tau;
        float r = MathF.Sqrt(MathF.Max(0f, 1f - z * z));
        return new Vector3(r * MathF.Cos(phi), r * MathF.Sin(phi), z);
    }

    static Vector3 ReadVec3(XMemory memory, uint address) =>
        new(memory.F32(address), memory.F32(address + 4u), memory.F32(address + 8u));

    static Vector3 NormalizeOrDefault(Vector3 v, Vector3 fallback)
    {
        float lenSq = v.LengthSquared();
        return lenSq > 1e-12f ? v / MathF.Sqrt(lenSq) : fallback;
    }
}
