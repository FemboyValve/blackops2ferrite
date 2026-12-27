using System.Buffers.Binary;
using T6.Game;

// The device action must retain square axes: retail pmove supplies diagonal
// normalization. Run with --diagonal-input-content <Content> to check the cooked
// project action as well as the production command/scaling arithmetic.
static class DiagonalInputTests
{
    public static void Run(string? contentRoot = null)
    {
        if (contentRoot is not null)
        {
            byte[] data = File.ReadAllBytes(Path.Combine(contentRoot, "Input", "IA_Move.fasset"));
            if (data.Length != 64 || BinaryPrimitives.ReadUInt32LittleEndian(data) != 0x31534146 ||
                BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4)) != 2 || // FAS1 container version 2
                BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(8)) != 0x54321c13124cd752UL || // /game/input/ia_move asset id
                BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(20)) != 0x30414149 ||
                BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(24)) != 40 ||
                BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(40)) != 0x31414149 ||
                data[52] != 2 || data[53] != 3)
                throw new Exception("Cooked IA_Move must use per-axis Clamp; Normalize slows keyboard diagonals.");
        }

        var hooks = new LaneHTests.SliceHooks();
        float WishSpeed(float forward, float right, int expectedForward, int expectedRight)
        {
            var cmd = new T6UserCmdBuilder().Build(
                new(forward, right, 0, 0, false, false, false, false, false, false, false), 1050, false);
            if (cmd.Forwardmove != expectedForward || cmd.Rightmove != expectedRight)
                throw new Exception($"Input ({forward}, {right}) encoded as ({cmd.Forwardmove}, {cmd.Rightmove})");
            var pm = new T6Pmove { Cmd = cmd };
            pm.Ps.Speed = 190;
            pm.Ps.ViewHeightTarget = 60;
            pm.Ps.ViewHeightCurrent = 60;
            pm.Ps.WeaponData = 0;
            float commandLength = MathF.Sqrt(cmd.Forwardmove * cmd.Forwardmove + cmd.Rightmove * cmd.Rightmove);
            return commandLength * T6PmoveWalk.CmdScaleWalk(pm, cmd, hooks);
        }
        void Near(string label, float actual, float expected)
        {
            if (MathF.Abs(actual - expected) > 0.001f)
                throw new Exception($"{label}: expected {expected}, got {actual}");
        }

        float forwardSpeed = WishSpeed(1, 0, 127, 0);
        Near("W", forwardSpeed, 190);
        Near("W+A", WishSpeed(1, -1, 127, -127), forwardSpeed);
        Near("W+D", WishSpeed(1, 1, 127, 127), forwardSpeed);
        var dvars = new T6MovementDvars();
        float backSpeed = 190 * MathF.Max(dvars.PlayerBackSpeedScale, dvars.PlayerStrafeSpeedScale);
        Near("S+A", WishSpeed(-1, -1, -127, -127), backSpeed);
        Near("S+D", WishSpeed(-1, 1, -127, 127), backSpeed);
        Near("A", WishSpeed(0, -1, 0, -127), 190 * dvars.PlayerStrafeSpeedScale);
        Near("D", WishSpeed(0, 1, 0, 127), 190 * dvars.PlayerStrafeSpeedScale);
        Near("opposing keys cancel", WishSpeed(0, 0, 0, 0), 0);
        Near("partial analog diagonal", WishSpeed(0.5f, -0.5f, 63, -63), 190f * 63 / 127);
        Near("asymmetric analog", WishSpeed(0.25f, 0.5f, 31, 63),
            190 * MathF.Max(31, 63 * dvars.PlayerStrafeSpeedScale) / 127);
        float normalized = MathF.Sqrt(0.5f);
        Near("old unit-circle policy reproduces slowdown", WishSpeed(normalized, normalized, 89, 89),
            forwardSpeed * 89 / 127);
        Console.WriteLine($"Diagonal input: PASS; W/W+A/W+D={forwardSpeed:F3}, old Normalize={forwardSpeed * 89 / 127:F3}; analog preserved.");
    }
}
