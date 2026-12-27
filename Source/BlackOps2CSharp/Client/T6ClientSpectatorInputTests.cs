using System.Numerics;
using System.Reflection;
using T6.Content.Hks;
using T6.Content.LuiCod;

namespace T6.Game;

internal static class T6ClientSpectatorInputTests
{
    [HudSuite("client-spectator-input")]
    static void SpectatorInput(T6HudRig rig)
    {
        var host = (LuiCodHost)typeof(T6HudRig).GetField("host_", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(rig)!;
        var engine = rig.ClientEngine;
        var priorCg = engine.cgArray;
        int priorFlags = engine.clientUIActiveFlags;
        var priorAngles = host.ClientViewAngles;
        var profile = (byte[])engine.GamerProfile.exeSettings.Clone();
        var commonProfile = (byte[])engine.GamerProfile.commonSettings.Clone();
        var builder = new T6UserCmdBuilder();
        var angles = (ILuiCodClientViewAngles)builder;
        using var scope = host.Enter();
        var fov = host.Dvars.Dvar_FindVar("cg_fov"u8)!;
        float priorFov = Dvars.Dvar_GetFloat(fov);
        try
        {
            host.ClientViewAngles = angles;
            engine.clientUIActiveFlags |= 32;
            foreach (var item in new[]
            {
                (Flags: 0u, Binding: 35, Expected: 0x80000000u),
                (Flags: 0u, Binding: 37, Expected: 0x80000000u),
                (Flags: 2u, Binding: 35, Expected: 0x40000u),
                (Flags: 2u, Binding: 37, Expected: 0x40000000u),
                (Flags: 8u, Binding: 35, Expected: 0x40000u),
                (Flags: 8u, Binding: 37, Expected: 0x40000000u),
                (Flags: 0x10u, Binding: 39, Expected: 0x20000000u),
            })
            {
                host.ResetClientInput();
                var cg = new LuiCodCgame();
                cg.predictedPlayerState.pm_type = 5;
                cg.predictedPlayerState.otherFlags = item.Flags;
                cg.nextSnap = new LuiCodSnapshot();
                cg.nextSnap.ps.CopyFrom(cg.predictedPlayerState);
                engine.cgArray = cg;
                uint baseline = host.TakeCommandInput(0).Word0;
                rig.Check((baseline & ~4u) == 0,
                    "unpressed real host baseline contains only the source-owned command-menu bit");
                host.CL_ExecBinding(0, item.Binding, 200, 1);
                host.CL_ExecBinding(0, item.Binding + 1, 200, 0);
                var input = host.TakeCommandInput(0);
                rig.Check(input.Word0 == baseline,
                    "ordinary CmdButtons preserves real menu baseline and leaves spectator pulse for its later owner");
                uint buttons = input.Word0;
                host.ProcessSpectatorCommand(0, ref buttons);
                rig.Check(buttons == (baseline | item.Expected),
                    $"paired spectator flags{item.Flags:x}/binding{item.Binding} remap preserves the source menu bit");
                buttons = 0;
                host.ProcessSpectatorCommand(0, ref buttons);
                rig.Check(buttons == 0, "actual post-command owner consumes tap once");
            }
            var following = new LuiCodCgame { inKillCam = 1 };
            following.predictedPlayerState.pm_type = 5;
            following.predictedPlayerState.otherFlags = 2;
            following.nextSnap = new LuiCodSnapshot();
            following.nextSnap.ps.CopyFrom(following.predictedPlayerState);
            engine.cgArray = following;
            uint cleared = 0x60040000;
            host.ProcessSpectatorCommand(0, ref cleared);
            rig.Check(cleared == 0, "source spectator mask clears ordinary melee/lean-left/breath rows before remapping");
            rig.Check(!following.bThirdPerson && following.renderingThirdPerson_desc == 0 &&
                Dvars.Dvar_GetFloat(fov) == Dvars.Dvar_GetFloat(host.Dvars.Dvar_FindVar("cg_fov_default"u8)!),
                "real killcam branch disables third-person and publishes authored first-person FOV");
            following.renderingThirdPerson = 1;
            angles.SetViewAngles(0, new(100, 27, -4));
            host.ProcessSpectatorCommand(0, ref cleared);
            rig.Check(angles.GetViewAngles(0) == new Vector3(90, 27, -4), "actual command-angle owner clamps only third-person pitch");
            following.renderingThirdPerson = 0;
            host.CL_ExecBinding(0, 35, 200, 1);
            host.CL_ExecBinding(0, 36, 200, 0);
            host.ClientViewAngles = null;
            bool rejected = false;
            try { host.ProcessSpectatorCommand(0, ref cleared); }
            catch (HksTrapException) { rejected = true; }
            rig.Check(rejected, "source view reset refuses a missing mutable command-angle owner");
            host.ClientViewAngles = angles;
            host.ProcessSpectatorCommand(0, ref cleared);
            rig.Check(angles.GetViewAngles(0) == Vector3.Zero && cleared == 0x40000,
                "failed owner admission retains pulse for real retry and resets pitch/yaw/roll");
        }
        finally
        {
            host.ResetClientInput();
            host.ClientViewAngles = priorAngles;
            engine.cgArray = priorCg;
            engine.clientUIActiveFlags = priorFlags;
            profile.CopyTo(engine.GamerProfile.exeSettings, 0);
            commonProfile.CopyTo(engine.GamerProfile.commonSettings, 0);
            host.Dvars.Dvar_SetFloatFromSource(fov, priorFov, DvarSetSource.Internal);
        }
    }
}
