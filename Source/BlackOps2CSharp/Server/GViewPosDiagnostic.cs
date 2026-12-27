using System.Globalization;

namespace T6.Game;

// ============================================================================
// NOT RETAIL. DIAGNOSTIC: puts the local player at a fixed pose, for the graphics evidence harness (Tools/gfx, Tests/Flow/
// gfx_town_poses.txt, Docs/T6GraphicsPortPlan.md M0): the same frame at the same place on every run and every backend.
//
// The shipped t6mp / t6zm have no setviewpos (the client keeps only CG_Viewpos_f 004255a0, which prints the view origin and
// angles); the developer command's effect is the game's own TeleportPlayer (server 005a62e0, ported in GTurretPlayer.cs):
// ps.origin = origin + (0, 0, 1), the teleport bit, SetClientViewAngle, the entity state and r.currentOrigin follow. The
// origin is the player's (the feet); the eye is ps.viewHeightCurrent above it once the player stands on the ground.
//
// Reachable only through the client command below, and only while the environment variable is "1": the listen server
// asks ViewPosClientCommand ahead of ClientCommand (T6LocalClientLink.CL_AddReliableCommand). Otherwise the command goes to
// ClientCommand like any unknown command, which ignores it.
//     set T6_DIAG_SETVIEWPOS=1                                  (before launch)
//     cmd t6diag_setviewpos <x> <y> <z> <pitch> <yaw>           (console; a flow: `cmd cmd t6diag_setviewpos ...`)
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>NOT RETAIL: the environment variable that enables <see cref="ViewPosCommand"/> ("1").</summary>
    internal const string ViewPosSwitch = "T6_DIAG_SETVIEWPOS";

    /// <summary>NOT RETAIL: the diagnostic client command.</summary>
    internal const string ViewPosCommand = "t6diag_setviewpos";

    /// <summary>
    /// NOT RETAIL. True when <paramref name="args"/> is the diagnostic teleport and the switch is on: the command is consumed
    /// (run, or refused with a print). False for every other command and whenever the switch is off.
    /// </summary>
    internal bool ViewPosClientCommand(int clientNum, string[] args)
    {
        if (args.Length < 1 || !string.Equals(args[0], ViewPosCommand, StringComparison.OrdinalIgnoreCase))
            return false;
        if (Environment.GetEnvironmentVariable(ViewPosSwitch) != "1")
            return false;
        var values = new float[5];
        bool parsed = args.Length == 6;
        for (int i = 0; parsed && i < 5; ++i)
            parsed = float.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]) && float.IsFinite(values[i]);
        if (!parsed)
        {
            Com_Printf(0, $"NOT RETAIL {ViewPosCommand}: usage: {ViewPosCommand} <x> <y> <z> <pitch> <yaw>\n");
            return true;
        }
        string? refused = SetViewPosDiagnostic(clientNum, values[0], values[1], values[2], values[3], values[4]);
        Com_Printf(0, refused is null
            ? string.Create(CultureInfo.InvariantCulture, $"NOT RETAIL {ViewPosCommand}: client {clientNum} at {values[0]} {values[1]} {values[2]} pitch {values[3]} yaw {values[4]}; {DescribeViewPosFog(clientNum)}\n")
            : $"NOT RETAIL {ViewPosCommand}: {refused}\n");
        return true;
    }

    /// <summary>
    /// NOT RETAIL. TeleportPlayer (server 005a62e0) of a connected, playing client to the origin facing (pitch, yaw, 0).
    /// Null when the player moved; else why it did not.
    /// </summary>
    internal string? SetViewPosDiagnostic(int clientNum, float x, float y, float z, float pitch, float yaw)
    {
        if ((uint)clientNum >= (uint)level_maxclients)
            return $"client {clientNum} is not a client slot";
        uint ent = T6GameMemory.Ent(clientNum);
        uint client = mem.U32(ent + GE.client);
        if (mem.U8(ent + GE.r_inuse) == 0 || client == 0 || mem.I32(client + GC.sess_connected) != 2)
            return $"client {clientNum} is not connected";
        // The pm_types below 2 are the playing ones (normal, normal-linked); a spectator, a dead or an intermission player
        // is not moved (its view is not the player's own).
        int pmType = mem.I32(client + GL.playerState_s.pm_type);
        if (pmType >= 2)
            return $"client {clientNum} is not playing (pm_type {pmType})";
        if (mem.U32(ent + (uint)GL.gentity_t.tagInfo) != 0)
            return $"client {clientNum} is linked to an entity";
        TeleportPlayer(ent, [x, y, z], [pitch, yaw, 0f]);
        return null;
    }

    /// <summary>
    /// NOT RETAIL. Evidence for the pose: the bank-1 world fog volume (refdef.newWorldFogVolumeId, -1 = initWorldFog) a view
    /// at the player's standing eye (origin + ps.viewHeightCurrent) selects, by the client's own R_UpdateWorldFrameFog port.
    /// </summary>
    internal string DescribeViewPosFog(int clientNum)
    {
        uint client = mem.U32(T6GameMemory.Ent(clientNum) + GE.client);
        if (client == 0)
            return "no client";
        var eye = new System.Numerics.Vector3(mem.F32(client + GL.playerState_s.origin), mem.F32(client + GL.playerState_s.origin + 4),
            mem.F32(client + GL.playerState_s.origin + 8) + mem.F32(client + GL.playerState_s.viewHeightCurrent));
        var world = Database.AssetsOfType(T6.Content.Loader.XAssetType.GfxWorld).FirstOrDefault();
        if (world == null)
            return "no GfxWorld";
        var fog = T6ViewWorldFog.Capture(Database.Memory, world.Header);
        fog.Initialize(eye);
        fog.Update(eye, 0, T6ViewWorldFog.DefaultBank, playerTeleported: true);
        return string.Create(CultureInfo.InvariantCulture,
            $"eye {eye.X:F1} {eye.Y:F1} {eye.Z:F1} world fog volume {fog.CurrentVolume}/{fog.VolumeCount} (bank {T6ViewWorldFog.DefaultBank})");
    }
}
