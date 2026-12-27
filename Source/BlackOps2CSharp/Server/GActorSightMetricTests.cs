namespace T6.Game;
internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-actor-sight-metric")]
    static void ZombiesActorSightMetricRegression(T6HudRig rig)
    {
        rig.CheckEqual(BitConverter.SingleToUInt32Bits(Actor_SightMetric(BitConverter.UInt32BitsToSingle(0x3f800000u), 0)), 0x00000000u, "native fast inverse sqrt and wrapping age metric");
        rig.CheckEqual(BitConverter.SingleToUInt32Bits(Actor_SightMetric(BitConverter.UInt32BitsToSingle(0x3f800000u), 100)), 0x00000000u, "native fast inverse sqrt and wrapping age metric");
        rig.CheckEqual(BitConverter.SingleToUInt32Bits(Actor_SightMetric(BitConverter.UInt32BitsToSingle(0x3f800000u), 101)), 0x3f7f910fu, "native fast inverse sqrt and wrapping age metric");
        rig.CheckEqual(BitConverter.SingleToUInt32Bits(Actor_SightMetric(BitConverter.UInt32BitsToSingle(0x3f800000u), 3000)), 0x4534f174u, "native fast inverse sqrt and wrapping age metric");
        rig.CheckEqual(BitConverter.SingleToUInt32Bits(Actor_SightMetric(BitConverter.UInt32BitsToSingle(0x3f800000u), -2147483648)), 0x4eff910eu, "native fast inverse sqrt and wrapping age metric");
        rig.CheckEqual(BitConverter.SingleToUInt32Bits(Actor_SightMetric(BitConverter.UInt32BitsToSingle(0x42c80000u), 0)), 0x00000000u, "native fast inverse sqrt and wrapping age metric");
        rig.CheckEqual(BitConverter.SingleToUInt32Bits(Actor_SightMetric(BitConverter.UInt32BitsToSingle(0x42c80000u), 100)), 0x00000000u, "native fast inverse sqrt and wrapping age metric");
        rig.CheckEqual(BitConverter.SingleToUInt32Bits(Actor_SightMetric(BitConverter.UInt32BitsToSingle(0x42c80000u), 101)), 0x3dcc7b79u, "native fast inverse sqrt and wrapping age metric");
        rig.CheckEqual(BitConverter.SingleToUInt32Bits(Actor_SightMetric(BitConverter.UInt32BitsToSingle(0x42c80000u), 3000)), 0x4390c66bu, "native fast inverse sqrt and wrapping age metric");
        rig.CheckEqual(BitConverter.SingleToUInt32Bits(Actor_SightMetric(BitConverter.UInt32BitsToSingle(0x42c80000u), -2147483648)), 0x4d4c7b78u, "native fast inverse sqrt and wrapping age metric");
        rig.CheckEqual(BitConverter.SingleToUInt32Bits(Actor_SightMetric(BitConverter.UInt32BitsToSingle(0x48800000u), 0)), 0x00000000u, "native fast inverse sqrt and wrapping age metric");
        rig.CheckEqual(BitConverter.SingleToUInt32Bits(Actor_SightMetric(BitConverter.UInt32BitsToSingle(0x48800000u), 100)), 0x00000000u, "native fast inverse sqrt and wrapping age metric");
        rig.CheckEqual(BitConverter.SingleToUInt32Bits(Actor_SightMetric(BitConverter.UInt32BitsToSingle(0x48800000u), 101)), 0x3aff910fu, "native fast inverse sqrt and wrapping age metric");
        rig.CheckEqual(BitConverter.SingleToUInt32Bits(Actor_SightMetric(BitConverter.UInt32BitsToSingle(0x48800000u), 3000)), 0x40b4f174u, "native fast inverse sqrt and wrapping age metric");
        rig.CheckEqual(BitConverter.SingleToUInt32Bits(Actor_SightMetric(BitConverter.UInt32BitsToSingle(0x48800000u), -2147483648)), 0x4a7f910eu, "native fast inverse sqrt and wrapping age metric");
        rig.CheckEqual(BitConverter.SingleToUInt32Bits(Actor_SightMetric(BitConverter.UInt32BitsToSingle(0x48bebc20u), 0)), 0x00000000u, "native fast inverse sqrt and wrapping age metric");
        rig.CheckEqual(BitConverter.SingleToUInt32Bits(Actor_SightMetric(BitConverter.UInt32BitsToSingle(0x48bebc20u), 100)), 0x00000000u, "native fast inverse sqrt and wrapping age metric");
        rig.CheckEqual(BitConverter.SingleToUInt32Bits(Actor_SightMetric(BitConverter.UInt32BitsToSingle(0x48bebc20u), 101)), 0x3ad16e6du, "native fast inverse sqrt and wrapping age metric");
        rig.CheckEqual(BitConverter.SingleToUInt32Bits(Actor_SightMetric(BitConverter.UInt32BitsToSingle(0x48bebc20u), 3000)), 0x4094476fu, "native fast inverse sqrt and wrapping age metric");
        rig.CheckEqual(BitConverter.SingleToUInt32Bits(Actor_SightMetric(BitConverter.UInt32BitsToSingle(0x48bebc20u), -2147483648)), 0x4a516e6cu, "native fast inverse sqrt and wrapping age metric");
        rig.CheckEqual(BitConverter.SingleToUInt32Bits(Actor_SightMetric(BitConverter.UInt32BitsToSingle(0x7149f2cau), 0)), 0x00000000u, "native fast inverse sqrt and wrapping age metric");
        rig.CheckEqual(BitConverter.SingleToUInt32Bits(Actor_SightMetric(BitConverter.UInt32BitsToSingle(0x7149f2cau), 100)), 0x00000000u, "native fast inverse sqrt and wrapping age metric");
        rig.CheckEqual(BitConverter.SingleToUInt32Bits(Actor_SightMetric(BitConverter.UInt32BitsToSingle(0x7149f2cau), 101)), 0x26900fc9u, "native fast inverse sqrt and wrapping age metric");
        rig.CheckEqual(BitConverter.SingleToUInt32Bits(Actor_SightMetric(BitConverter.UInt32BitsToSingle(0x7149f2cau), 3000)), 0x2c4bfe5au, "native fast inverse sqrt and wrapping age metric");
        rig.CheckEqual(BitConverter.SingleToUInt32Bits(Actor_SightMetric(BitConverter.UInt32BitsToSingle(0x7149f2cau), -2147483648)), 0x36100fc8u, "native fast inverse sqrt and wrapping age metric");
        rig.CheckEqual(BitConverter.SingleToUInt32Bits(Actor_SightMetric(BitConverter.UInt32BitsToSingle(0x7f800000u), 0)), 0xffc00000u, "native fast inverse sqrt and wrapping age metric");
        rig.CheckEqual(BitConverter.SingleToUInt32Bits(Actor_SightMetric(BitConverter.UInt32BitsToSingle(0x7f800000u), 100)), 0xffc00000u, "native fast inverse sqrt and wrapping age metric");
        rig.CheckEqual(BitConverter.SingleToUInt32Bits(Actor_SightMetric(BitConverter.UInt32BitsToSingle(0x7f800000u), 101)), 0xff800000u, "native fast inverse sqrt and wrapping age metric");
        rig.CheckEqual(BitConverter.SingleToUInt32Bits(Actor_SightMetric(BitConverter.UInt32BitsToSingle(0x7f800000u), 3000)), 0xff800000u, "native fast inverse sqrt and wrapping age metric");
        rig.CheckEqual(BitConverter.SingleToUInt32Bits(Actor_SightMetric(BitConverter.UInt32BitsToSingle(0x7f800000u), -2147483648)), 0xff800000u, "native fast inverse sqrt and wrapping age metric");
    }
}