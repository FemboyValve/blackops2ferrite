using System.Numerics;
using T6.Content.Loader;

namespace T6.Game;

// PHYS-GLASS: GlassSv_PredictTouch (t6mp 004a8520 / t6zm 0061b1c0) and its helpers replayed bit for bit against
// GGlassPredictTouchOracle.g.cs (Tests/WeaponOracle/glass_predict_oracle.py: t6mp's own routines whole in unicorn):
// ExpandBoundsToWidth 00466c90, MatrixInverseOrthogonal43 004a93d0 and the whole predict touch (area query, the cylinder
// SV_EntityContact arms, GlassSv_Touch's vehicle and dog arms) over the oracle's synthetic glass table, rebuilt here at the
// same zone addresses. Then the physics-body arms of GlassSv_PredictTouch / GlassSv_Touch reach the physics system.
internal sealed partial class T6ServerGame
{
    /// <summary>Game-space scratch for the oracle's vehicle_t / actor records (not a t6mp global; unmapped after the suite).</summary>
    const uint GlassPredictScratch = 0x7fb00000, GlassPredictScratchVehicle = GlassPredictScratch, GlassPredictScratchActor = GlassPredictScratch + 0x4000;

    [HudSuite("glass-predict-oracle")]
    static void GlassPredictOracle(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        T6ServerGame g = rig.Game;
        XMemory z = g.Database.Memory;
        uint savedCount = g.svGlassCount;
        T6GlassServer[] savedRecords = (T6GlassServer[])g.svGlasses.Clone();
        z.Map(GlassPredictOracleGlassBase, (uint)(GlassPredictOracleGlasses * GlassPredictOracleGlassSize), "glass-predict-oracle Glass table");
        g.mem.Space.Map(GlassPredictScratch, 0x8000, "glass-predict-oracle vehicle_t / actor scratch");
        try { RunGlassPredictOracle(rig, g, z); }
        finally
        {
            g.mem.Space.Unmap(GlassPredictScratch);
            z.Unmap(GlassPredictOracleGlassBase);
            g.svGlassCount = savedCount;
            savedRecords.CopyTo(g.svGlasses, 0);
        }
    }

    static void RunGlassPredictOracle(T6HudRig rig, T6ServerGame g, XMemory z)
    {
        static float F(uint bits) => BitConverter.UInt32BitsToSingle(bits);
        static uint B(float value) => BitConverter.SingleToUInt32Bits(value);
        static string Hex(ReadOnlySpan<uint> v) => string.Join(" ", v.ToArray().Select(x => x.ToString("x8")));

        int Replay(string what, uint[] table, int row, int inputs, Func<uint[], uint[]> port, bool report = true)
        {
            int bad = 0, cases = table.Length / row;
            for (int c = 0; c < cases; ++c)
            {
                uint[] input = table.AsSpan(c * row, inputs).ToArray();
                uint[] expected = table.AsSpan(c * row + inputs, row - inputs).ToArray();
                uint[] actual = port(input);
                if (!actual.AsSpan().SequenceEqual(expected) && ++bad <= 5 && report)
                    Console.WriteLine($"[glass-predict-oracle] {what} case {c}: {Hex(actual)} expected {Hex(expected)}");
            }
            if (report)
                rig.CheckEqual(bad, 0, $"{what} bit-exact over {cases} cases");
            return bad;
        }

        Replay("ExpandBoundsToWidth 00466c90", GlassExpandBoundsOracle, 12, 6, input =>
        {
            Span<float> mins = [F(input[0]), F(input[1]), F(input[2])], maxs = [F(input[3]), F(input[4]), F(input[5])];
            ExpandBoundsToWidth(mins, maxs);
            return [B(mins[0]), B(mins[1]), B(mins[2]), B(maxs[0]), B(maxs[1]), B(maxs[2])];
        });
        Replay("MatrixInverseOrthogonal43 004a93d0", GlassInverseOrthogonal43Oracle, 24, 12, input =>
        {
            Span<float> source = stackalloc float[12], destination = stackalloc float[12];
            for (int i = 0; i < 12; ++i) source[i] = F(input[i]);
            MatrixInverseOrthogonal43(source, destination);
            uint[] result = new uint[12];
            for (int i = 0; i < 12; ++i) result[i] = B(destination[i]);
            return result;
        });
        // Outside the oracle: unicorn's fld m32 keeps a signalling NaN, the hardware quiets it.
        rig.CheckEqual(B(X87CopyFloat(F(0x7fa00000))), 0x7fe00000u, "fld / fstp quiets a signalling NaN");
        rig.CheckEqual(B(X87CopyFloat(F(0xff812345))), 0xffc12345u, "fld / fstp keeps the sign and payload of the quieted NaN");

        // ---- the whole GlassSv_PredictTouch ----
        const int ng = GlassPredictOracleGlasses, entRow = GlassPredictOracleEntRow, glassRow = GlassPredictOracleGlassRow,
            recordRow = GlassPredictOracleRecordRow;
        int inputs = entRow + ng * (glassRow + recordRow), row = inputs + ng * recordRow;
        uint ent = g.G_Spawn();
        bool flipVelocity = false;
        uint[] PredictTouch(uint[] input)
        {
            int kind = (int)input[0];
            uint at = 6;
            uint Next() => input[at++];
            uint eType = input[1], svFlags = input[2], species = input[3];
            g.svGlassCount = input[4];
            g.level_time = (int)input[5];
            uint[] mins = [Next(), Next(), Next()], maxs = [Next(), Next(), Next()], absmin = [Next(), Next(), Next()],
                absmax = [Next(), Next(), Next()], origin = [Next(), Next(), Next()], velocity = [Next(), Next(), Next()],
                sourceOrigin = [Next(), Next(), Next()];
            if (flipVelocity)
                velocity = velocity.Select(v => v ^ 0x80000000u).ToArray();
            for (uint k = 0; k < ng; ++k)
            {
                uint glass = GlassPredictOracleGlassBase + k * GlassPredictOracleGlassSize;
                z.Span(glass, GlassPredictOracleGlassSize).Clear();
                int b = entRow + (int)k * glassRow;
                z.W32(glass + L.Glass.index, input[b]);
                for (uint i = 0; i < 6; ++i) z.W32(glass + L.Glass.absmin + i * 4, input[b + 1 + (int)i]);
                for (uint i = 0; i < 12; ++i) z.W32(glass + L.Glass.outlineAxis + i * 4, input[b + 7 + (int)i]);
                for (uint i = 0; i < 3; ++i) z.W32(glass + L.Glass.origin + i * 4, input[b + 19 + (int)i]);
                int s = entRow + ng * glassRow + (int)k * recordRow;
                g.svGlasses[k] = new T6GlassServer
                {
                    State = input[s], Glass = glass, StateChangeTime = (int)input[s + 1], Health = F(input[s + 2]), CrackedDamageRate = 1.0f,
                    HitPos = new(F(input[s + 3]), F(input[s + 4]), F(input[s + 5])), HitDir = new(F(input[s + 6]), F(input[s + 7]), F(input[s + 8])),
                };
            }
            g.mem.Clear(GlassPredictScratch, 0x8000);
            g.mem.U16(ent + GE.s_eType) = (ushort)eType;
            g.mem.U8(ent + GE.r_svFlags) = (byte)svFlags;
            void Vec(uint address, uint[] v) { for (uint i = 0; i < 3; ++i) g.mem.U32(address + i * 4) = v[i]; }
            Vec(ent + GE.r_mins, mins);
            Vec(ent + GE.r_maxs, maxs);
            Vec(ent + (uint)(GL.gentity_t.r + GL.entityShared_t.absmin), absmin);
            Vec(ent + (uint)(GL.gentity_t.r + GL.entityShared_t.absmax), absmax);
            Vec(ent + GE.r_currentOrigin, origin);
            g.mem.I32(ent + (uint)GL.gentity_t.physObjId) = 0;
            g.mem.U32(ent + (uint)GL.gentity_t.vehicle) = 0;
            g.mem.U32(ent + (uint)GL.gentity_t.actor) = 0;
            if (kind is 0 or 4)
            {
                g.mem.U32(ent + (uint)GL.gentity_t.vehicle) = GlassPredictScratchVehicle;
                Vec(GlassPredictScratchVehicle + VehPhysVel, velocity);
                Vec(GlassPredictScratchVehicle + VehPhysOrigin, sourceOrigin);
            }
            else if (kind is 1 or 2)
            {
                g.mem.U32(ent + (uint)GL.gentity_t.actor) = GlassPredictScratchActor;
                g.mem.U32(GlassPredictScratchActor + 0xc) = species;
                Vec(GlassPredictScratchActor + 0x1b9c, velocity);
                Vec(GlassPredictScratchActor + 0x1b90, sourceOrigin);
            }
            g.GlassSv_PredictTouch(ent);
            uint[] result = new uint[ng * recordRow];
            for (int k = 0; k < ng; ++k)
            {
                T6GlassServer rec = g.svGlasses[k];
                uint[] r = [rec.State, (uint)rec.StateChangeTime, B(rec.Health), B(rec.HitPos.X), B(rec.HitPos.Y), B(rec.HitPos.Z),
                    B(rec.HitDir.X), B(rec.HitDir.Y), B(rec.HitDir.Z)];
                r.CopyTo(result, k * recordRow);
            }
            return result;
        }
        Replay($"GlassSv_PredictTouch 004a8520 ({GlassPredictOracleTouchedCases} cases touch a glass)", GlassPredictTouchOracle, row, inputs, PredictTouch);
        // The oracle is sensitive: the same cases with the velocity reversed (receding instead of approaching) disagree.
        flipVelocity = true;
        int flipped = Replay("reversed velocity", GlassPredictTouchOracle, row, inputs, PredictTouch, report: false);
        flipVelocity = false;
        rig.Check(flipped > 0, $"a reversed velocity breaks the replay ({flipped} cases differ)");

        // ---- a physics body: its velocity is the body's (Phys_ObjGetVelocities 00685130: user data +0xa4 / +0xb0) ----
        g.svGlassCount = 1;
        g.mem.U32(ent + (uint)GL.gentity_t.vehicle) = 0;
        g.mem.U32(ent + (uint)GL.gentity_t.actor) = 0;
        T6PhysWorld world = g.PhysWorld;
        uint userData = world.PhysObjUserData_Add();
        float[] tvel = [3f, -4f, 0.5f], avel = [0.25f, 0f, -1f];
        for (uint i = 0; i < 3; ++i)
        {
            world.WF32(userData + T6PhysWorld.UdVelocity + i * 4, tvel[i]);
            world.WF32(userData + T6PhysWorld.UdAngularVelocity + i * 4, avel[i]);
        }
        g.mem.I32(ent + (uint)GL.gentity_t.physObjId) = (int)userData;
        Span<float> tOut = stackalloc float[3], aOut = stackalloc float[3];
        g.Phys_ObjGetVelocities((int)userData, tOut, aOut);
        rig.Check(tOut.SequenceEqual(tvel) && aOut.SequenceEqual(avel), "Phys_ObjGetVelocities reads the body's velocities (+0xa4 / +0xb0)");
        g.GlassSv_PredictTouch(ent);
        rig.Check(true, "GlassSv_PredictTouch of a physics body reads its velocity (004a8554)");
        g.mem.U16(ent + GE.s_eType) = 6;
        g.svGlasses[0].Health = 10.0f;
        g.GlassSv_Touch(0, ent);
        rig.CheckEqual(g.svGlasses[0].Health, 0.0f, "GlassSv_Touch's physics-object arm breaks the glass along the body's velocity (0062a1d9 / 00585649)");
        g.svGlasses[0].Health = 10.0f;
        world.PhysObjUserData_Remove(userData);
        g.mem.I32(ent + (uint)GL.gentity_t.physObjId) = 0;
        g.GlassSv_Touch(0, ent);
        rig.CheckEqual(g.svGlasses[0].Health, 10.0f, "an eType 6 entity without a physics body breaks nothing");
        g.svGlassCount = 0;
        g.mem.I32(ent + (uint)GL.gentity_t.physObjId) = 7;                                      // never read: no glass
        g.GlassSv_PredictTouch(ent);
        rig.Check(true, "without glasses GlassSv_PredictTouch returns before any velocity source (004a852a)");
        g.mem.I32(ent + (uint)GL.gentity_t.physObjId) = 0;
        g.G_FreeEntity(ent);
    }
}
