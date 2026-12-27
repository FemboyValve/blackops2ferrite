using System.Numerics;
using T6.Content.Hks;

namespace T6.Content.LuiCod;

// The mutable CL_CreateCmd view angles, not the rendered/refdef or received PS
// angles. The game binds its actual command builder for the listen-session lifetime.
internal interface ILuiCodClientViewAngles
{
    Vector3 GetViewAngles(int localClientNum);
    void SetViewAngles(int localClientNum, Vector3 angles);
}

internal sealed partial class ClientKbuttons
{
    // Actual client007e75b0. Run after movement/look, before CL_FinishMove packs
    // command angles. The paired client42e800 is literally xor al,al;ret, and
    // has no recovered-server Gump transition branch.
    internal uint HandleSpectatorInput(uint buttons, LuiCodCgame cg, LuiCodEngine engine,
        ILuiCodClientViewAngles? viewAngles, int localClientNum)
    {
        if (localClientNum != 0)
            throw new HksTrapException(0x007e75b0, "spectator command local client is not admitted");
        uint flags = cg.predictedPlayerState.otherFlags;
        buttons &= 0x9ffbffff;
        bool toggle = Pressed(0x0e);
        if (toggle) ResetAngles();
        int controller = engine.clientGameStates[localClientNum].localClientNum == localClientNum
            ? engine.clientGameStates[localClientNum].controllerIndex : -1;
        bool Allowed() => engine.GametypeSettings.Com_GametypeSettings_GetSettingUInt(8) == 0;
        void Profile(bool value) => engine.GamerProfile.GamerProfile_SetInt_desc(0x41, controller, value ? 1 : 0);
        if ((flags & 0x10) != 0)
        {
            if (toggle && cg.renderingThirdPerson == 1)
            {
                SetThirdPerson(false);
                if (Pressed(0x0e)) buttons |= 0x80000000;
                kb_[0x0e].wasPressed = false;
                Profile(false);
            }
            else
            {
                if (Pressed(0x0e)) buttons |= 0x20000000;
                kb_[0x0e].wasPressed = false;
            }
        }
        else if ((flags & 2) == 0)
        {
            if (toggle && Allowed()) { SetThirdPerson(true); Profile(true); }
            if (Pressed(0x0e)) buttons |= 0x40000;
            kb_[0x0e].wasPressed = false;
        }
        else
        {
            if (toggle)
            {
                bool enabled = cg.renderingThirdPerson != 1 && Allowed();
                SetThirdPerson(enabled); Profile(enabled);
            }
            if (cg.inKillCam != 0) SetThirdPerson(false);
            else SetThirdPerson(Allowed() && engine.GamerProfile.GamerProfile_GetInt(0x41, controller) != 0);
            if (Pressed(0x0e)) buttons |= 0x80000000;
            kb_[0x0e].wasPressed = false;
        }
        if ((flags & 0x0a) == 0)
        {
            if (Pressed(0x10)) buttons |= 0x80000000;
            kb_[0x10].wasPressed = false;
            if (Pressed(0x0f)) buttons |= 0x80000000;
            kb_[0x0f].wasPressed = false;
        }
        else
        {
            if (Pressed(0x10) || Pressed(0x0f)) ResetAngles();
            if (Pressed(0x10)) buttons |= 0x40000000;
            kb_[0x10].wasPressed = false;
            if (Pressed(0x0f)) buttons |= 0x40000;
            kb_[0x0f].wasPressed = false;
            if (cg.renderingThirdPerson == 1)
            {
                var owner = RequireAngles();
                Vector3 angles = owner.GetViewAngles(localClientNum);
                // 005424c0 compares subtractions, including its unordered cases.
                float clamped = angles.X - 90f >= 0f ? 90f : angles.X;
                angles.X = -90f - angles.X >= 0f ? -90f : clamped;
                owner.SetViewAngles(localClientNum, angles);
            }
        }
        return buttons;

        bool Pressed(int index) => kb_[index].active || kb_[index].wasPressed;
        ILuiCodClientViewAngles RequireAngles() => viewAngles ??
            throw new HksTrapException(0x00645600, "spectator input requires the actual mutable client command-angle owner");
        void ResetAngles() => RequireAngles().SetViewAngles(localClientNum, Vector3.Zero);
        void SetThirdPerson(bool enabled)
        {
            // 0069c7e0 updates cg+4809c and the actual cg_fov dvar. The
            // rendering mode+480a0 belongs to CG_CalcViewValues, independently.
            cg.bThirdPerson = enabled;
            cg.renderingThirdPerson_desc = enabled ? (byte)1 : (byte)0;
            var dvars = Dvars.Current;
            bool thirdPerson = enabled || cg.predictedPlayerState.thirdPerson_desc != 0;
            var source = dvars.Dvar_FindVar(thirdPerson ? "cg_fov_default_thirdperson"u8 : "cg_fov_default"u8)
                ?? throw new HksTrapException(0x0069c7e0, "spectator default FOV dvar owner is unavailable");
            var target = dvars.Dvar_FindVar("cg_fov"u8)
                ?? throw new HksTrapException(0x0069c7e0, "spectator cg_fov dvar owner is unavailable");
            float fov = Dvars.Dvar_GetFloat(source);
            if (Dvars.Dvar_GetFloat(target) != fov)
                dvars.Dvar_SetFloatFromSource(target, fov, DvarSetSource.Internal);
        }
    }
}

internal sealed partial class LuiCodCgame
{
    // Actual renderingThirdPerson enum at+480a0; distinct from bThirdPerson+4809c.
    public int renderingThirdPerson;
}

internal sealed partial class LuiCodHost
{
    internal ILuiCodClientViewAngles? ClientViewAngles;

    internal void ProcessSpectatorCommand(int localClientNum, ref uint buttons0)
    {
        using var scope = Enter();
        var cg = Engine.cgArray;
        if (cg == null || !CgHasSnapshot) return;
        if (cg.predictedPlayerState.pm_type != 5 && (cg.predictedPlayerState.otherFlags & 2) == 0) return;
        buttons0 = kbuttons_.HandleSpectatorInput(buttons0, cg, Engine, ClientViewAngles, localClientNum);
    }
}
