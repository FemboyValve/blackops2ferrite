namespace T6.Game;
internal static class T6ActorGoalArrivalOracle
{
    internal sealed record Case(string Name, uint[] Origin, short Length, uint[] Final, bool Handle, bool At, bool Goal, bool RunTo, uint RunFlag);
    internal static readonly Case[] Cases =
    [
        new("inside", [0x00000000u,0x00000000u,0x00000000u], 0, [0x42c60000u,0x00000000u,0x00000000u], false, true, true, true, 0u),
        new("outside", [0x41300000u,0x00000000u,0x00000000u], 0, [0x00000000u,0x00000000u,0x00000000u], false, false, false, false, 7u),
        new("height", [0x00000000u,0x00000000u,0x41a80000u], 0, [0x00000000u,0x00000000u,0x00000000u], false, false, false, true, 0u),
        new("endpoint-out", [0x00000000u,0x00000000u,0x00000000u], 1, [0x41300000u,0x00000000u,0x00000000u], false, false, false, true, 0u),
        new("endpoint-in", [0x00000000u,0x00000000u,0x00000000u], 1, [0x41200000u,0x00000000u,0x41a00000u], false, true, true, true, 0u),
        new("negative-length", [0x00000000u,0x00000000u,0x00000000u], -1, [0x42c60000u,0x00000000u,0x00000000u], false, true, true, true, 0u),
        new("nan-cylinder", [0x7fc00000u,0x00000000u,0x00000000u], 0, [0x00000000u,0x00000000u,0x00000000u], false, true, true, false, 7u),
        new("entity-goal", [0x00000000u,0x00000000u,0x00000000u], 0, [0x00000000u,0x00000000u,0x00000000u], true, true, true, true, 0u),
        new("run-boundary", [0x40000000u,0x00000000u,0x42a00000u], 0, [0x00000000u,0x00000000u,0x00000000u], false, false, false, true, 0u),
        new("run-out", [0x40001062u,0x00000000u,0x00000000u], 0, [0x00000000u,0x00000000u,0x00000000u], false, true, true, false, 7u),
        new("run-nan-xy", [0x7fc00000u,0x00000000u,0x00000000u], 0, [0x00000000u,0x00000000u,0x00000000u], false, true, true, false, 7u),
        new("run-nan-z", [0x00000000u,0x00000000u,0x7fc00000u], 0, [0x00000000u,0x00000000u,0x00000000u], false, true, true, true, 0u),
    ];
}
