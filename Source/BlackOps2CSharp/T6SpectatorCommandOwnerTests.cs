using System.Numerics;
using T6.Content.LuiCod;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("spectator-command-owner")]
    static void SpectatorCommandOwner(T6HudRig rig)
    {
        var builder = new T6UserCmdBuilder();
        ILuiCodClientViewAngles owner = builder;
        owner.SetViewAngles(0, new(12, 30, 7));
        int calls = 0;
        builder.SpectatorCommandStage = (ref uint bits) =>
        {
            ++calls;
            rig.Check(owner.GetViewAngles(0) == new Vector3(17, 34, 7),
                "spectator stage observes accumulated device angles including roll");
            rig.Check((bits & T6ButtonBits.Jump) != 0,
                "spectator stage follows movement and jump command construction");
            bits = 0x40000;
            owner.SetViewAngles(0, Vector3.Zero);
        };
        T6InputSample input = new(1, 0, 5, 4, false, true, true, false, false, false, false);
        T6UserCmd command = builder.Build(input, 50, false);
        rig.Check(calls == 1 && command.ButtonBits0 == 0x40000,
            "post-command stage runs once and publishes its actual button word");
        rig.Check(command.AnglesPitch == 0 && command.AnglesYaw == 0 && command.AnglesRoll == 0,
            "CL_FinishMove packs spectator-reset command angles");
        builder.SpectatorCommandStage = null;
        owner.SetViewAngles(0, new(-10, 40, 9));
        command = builder.Build(default, 100, false);
        rig.Check(command.AnglesPitch == T6Angles.AngleToUserCmd(-10) &&
            command.AnglesYaw == T6Angles.AngleToUserCmd(40) &&
            command.AnglesRoll == T6Angles.AngleToUserCmd(9),
            "ordinary command retains all three client-owned angles without spectator stage");
        builder.SetViewAngles(1, 2);
        rig.Check(owner.GetViewAngles(0) == new Vector3(1, 2, 0),
            "spawn angle setter resets client roll");
    }
}
