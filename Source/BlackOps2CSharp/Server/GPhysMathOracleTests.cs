using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Replays GPhysMathOracle.g.cs (Tests/WeaponOracle/phys_math_oracle.py: t6mp's own routines whole in unicorn) bit for bit:
    // AnglesToQuat 00560430, QuatToAxis 0058d740, UnitQuatToAngles 006ade50, Phys_CalcPreset 006e6990, and CM_ModelBounds
    // 00677210 / CM_ModelSurfaceFlags 0056c540 over the oracle's scratch clip map, rebuilt here at the same addresses.
    [HudSuite("phys-math-oracle")]
    static void PhysMathOracle(T6HudRig rig)
    {
        static float F(uint bits) => BitConverter.UInt32BitsToSingle(bits);
        static uint B(float value) => BitConverter.SingleToUInt32Bits(value);
        static string Hex(ReadOnlySpan<uint> v) => string.Join(" ", v.ToArray().Select(x => x.ToString("x8")));

        void Replay(string what, uint[] table, int row, int inputs, Func<uint[], uint[]> port)
        {
            int bad = 0, cases = table.Length / row;
            for (int c = 0; c < cases; ++c)
            {
                uint[] input = table.AsSpan(c * row, inputs).ToArray();
                uint[] expected = table.AsSpan(c * row + inputs, row - inputs).ToArray();
                uint[] actual = port(input);
                if (!actual.AsSpan().SequenceEqual(expected) && ++bad <= 5)
                    Console.WriteLine($"[phys-math-oracle] {what} {Hex(input)}: {Hex(actual)} expected {Hex(expected)}");
            }
            rig.CheckEqual(bad, 0, $"{what} bit-exact over {cases} cases");
        }

        Replay("AnglesToQuat 00560430", PhysMathAnglesToQuatOracle, 7, 3, input =>
        {
            Span<float> quat = stackalloc float[4];
            T6PhysMath.AnglesToQuat([F(input[0]), F(input[1]), F(input[2])], quat);
            return [B(quat[0]), B(quat[1]), B(quat[2]), B(quat[3])];
        });
        Replay("QuatToAxis 0058d740", PhysMathQuatToAxisOracle, 13, 4, input =>
        {
            Span<float> axis = stackalloc float[9];
            T6ServerDObjMath.QuatToAxis(new(F(input[0]), F(input[1]), F(input[2]), F(input[3])), axis);
            uint[] result = new uint[9];
            for (int i = 0; i < 9; ++i) result[i] = B(axis[i]);
            return result;
        });
        Replay("UnitQuatToAngles 006ade50", PhysMathUnitQuatToAnglesOracle, 7, 4, input =>
        {
            Span<float> angles = stackalloc float[3];
            T6PhysMath.UnitQuatToAngles([F(input[0]), F(input[1]), F(input[2]), F(input[3])], angles);
            return [B(angles[0]), B(angles[1]), B(angles[2])];
        });
        Replay("Phys_CalcPreset 006e6990", PhysMathCalcPresetOracle, 2 * PhysPreset.Dwords + 4, PhysPreset.Dwords + 4, input =>
        {
            var preset = PhysPreset.FromDwords(input.AsSpan(0, PhysPreset.Dwords));
            int at = PhysPreset.Dwords;
            T6PhysPreset.Phys_CalcPreset(ref preset, [F(input[at]), F(input[at + 1]), F(input[at + 2])], (int)input[at + 3]);
            return preset.ToDwords();
        });

        // The oracle's clip map: cm's header fields at the retail global's offsets, the four data blocks at their addresses.
        var z = new XMemory();
        z.Map(PhysMathOracleClipMap, (uint)L.clipMap_t.Size, "phys-math-oracle cm");
        uint[][] segments = [PhysMathOracleSegment0, PhysMathOracleSegment1, PhysMathOracleSegment2, PhysMathOracleSegment3];
        for (int s = 0; s < segments.Length; ++s)
        {
            uint start = PhysMathOracleSegmentStarts[s];
            z.Map(start, (uint)segments[s].Length * 4, $"phys-math-oracle segment {s}");
            for (int i = 0; i < segments[s].Length; ++i)
                z.W32(start + (uint)(i * 4), segments[s][i]);
        }
        z.W32(PhysMathOracleClipMap + (uint)L.clipMap_t.numSubModels, (uint)(PhysMathModelBoundsOracle.Length / 7));
        z.W32(PhysMathOracleClipMap + (uint)L.clipMap_t.cmodels, PhysMathOracleSegmentStarts[0]);
        z.W32(PhysMathOracleClipMap + (uint)L.clipMap_t.info + (uint)L.ClipInfo.leafbrushNodes, PhysMathOracleSegmentStarts[1]);
        z.W32(PhysMathOracleClipMap + (uint)L.clipMap_t.info + (uint)L.ClipInfo.brushes, PhysMathOracleSegmentStarts[3]);
        Replay("CM_ModelBounds 00677210", PhysMathModelBoundsOracle, 7, 1, input =>
        {
            Span<float> mins = stackalloc float[3], maxs = stackalloc float[3];
            T6PhysPreset.CM_ModelBounds(z, PhysMathOracleClipMap, input[0], mins, maxs, 0x00677215);
            return [B(mins[0]), B(mins[1]), B(mins[2]), B(maxs[0]), B(maxs[1]), B(maxs[2])];
        });
        Replay("CM_ModelSurfaceFlags 0056c540", PhysMathSurfaceFlagsOracle, 2, 1,
            input => [(uint)T6PhysPreset.CM_ModelSurfaceFlags(z, PhysMathOracleClipMap, input[0])]);

        // Outside the oracle: unicorn's fld m32 keeps a signalling NaN, the hardware quiets it (CM_ModelBounds' x87 copy).
        rig.CheckEqual(B(T6PhysPreset.X87CopyFloat(F(0x7fa00000))), 0x7fe00000u, "fld / fstp quiets a signalling NaN");
        rig.CheckEqual(B(T6PhysPreset.X87CopyFloat(F(0xff812345))), 0xffc12345u, "fld / fstp keeps the sign and payload of the quieted NaN");
        // A handle past the submodels is the thread's box model: CM_ModelBounds traps at its caller, CM_ModelSurfaceFlags is 0.
        uint trap = 0;
        try
        {
            Span<float> mins = stackalloc float[3], maxs = stackalloc float[3];
            T6PhysPreset.CM_ModelBounds(z, PhysMathOracleClipMap, 0xffffffffu, mins, maxs, 0x00838628);
        }
        catch (T6GameTrap t) { trap = t.Address; }
        rig.CheckEqual(trap, 0x00838628u, "CM_ModelBounds of the box-model handle traps at its caller");
    }
}
