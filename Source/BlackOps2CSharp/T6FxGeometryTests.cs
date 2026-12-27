using System.Numerics;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("authored-fx-geometry")]
    static void CheckAuthoredFxGeometry(T6HudRig rig)
    {
        // Tests/LaneHOracle/fx_tail_line_client_oracle.py executes actual
        // client0080d330/0080d7f0 unchanged up to the common quad generator.
        uint[] basis = [0xbf3372f3, 0xbef6be0f, 0x3f069636, 0x3f19999a, 0, 0x3f4ccccd,
            0xbec564d9, 0x3f604fb0, 0x3e940ba3];
        foreach (byte type in new byte[] { 3, 4 })
        {
            foreach (var fixture in new (Vector3 Axis, Vector3 Camera, uint[] Center, uint[] Basis)[]
            {
                (new(.6f, 0, .8f), new(7, 11, 19), type == 3
                    ? [0xbeccccd0, 0x40400000, 0x3fe66666] : [0x408ccccd, 0x40400000, 0x41033333], basis),
                (Vector3.UnitX, new(10, 3, 5), type == 3
                    ? [0xc0000000, 0x40400000, 0x40a00000] : [0x40c00000, 0x40400000, 0x40a00000],
                    [0, 0, 0, 0x3f800000, 0, 0, 0, 0, 0]),
                (Vector3.Zero, new(7, 11, 19), [0x40000000, 0x40400000, 0x40a00000],
                    [0, 0, 0, 0, 0, 0, 0, 0, 0])
            })
            {
                var result = T6FxGeometry.VelocityAxes(type, new(2, 3, 5), fixture.Axis, 4, fixture.Camera);
                float[] actual = [result.Position.X, result.Position.Y, result.Position.Z,
                    result.Tangent.X, result.Tangent.Y, result.Tangent.Z,
                    result.Binormal.X, result.Binormal.Y, result.Binormal.Z,
                    result.Normal.X, result.Normal.Y, result.Normal.Z];
                uint[] expected = [.. fixture.Center, .. fixture.Basis];
                for (int lane = 0; lane < actual.Length; ++lane)
                    rig.Check(BitConverter.SingleToUInt32Bits(actual[lane]) == expected[lane],
                        $"actual tail/line basis type={type} axis={fixture.Axis} lane={lane}");
            }
        }
    }
}
