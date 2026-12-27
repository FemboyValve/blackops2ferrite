using System.Globalization;
using System.Text;

namespace T6.Game;

// ============================================================================
// NOT RETAIL. DIAGNOSTIC: makes an existing script mover a moving platform, for the client mover probe (Z-10c,
// Tests/Flow/zm_town_predict_mover.txt): a predicted player standing on a platform that the server moves must be carried
// by the client's Pmove (handler 0, Client/T6ClientMovers.cs) exactly as by the server's (zero prediction corrections).
// Zombies Survival Town has no carrying mover of its own; the command does what a level script would do with the retail
// builtins: setmovingplatformenabled(1) (t6mp 00843070: s.lerp.eFlags2 bit 31) and moveto(origin + delta, seconds)
// (t6mp 006792a0: ScriptMover_SetupMove of the pos trajectory, no accel / decel).
//
// The command takes over an entity of the level; it does not keep the level's own scripts away from it. Pick one that no
// level script moves at the time (`list` prints the script brush models). Town's lab_secret_hatch (entity 446), for
// example, is a local electric door that the power-on slides 256 units (not solid while it moves), which carries it away
// from under the player: take it only after it opened (Status/F-MOVERFALL.md).
//
// Reachable only through the client command below, and only while the environment variable is "1": the listen server
// asks MoverPlatformClientCommand ahead of ClientCommand (T6LocalClientLink.CL_AddReliableCommand). Otherwise the command goes to
// ClientCommand like any unknown command, which ignores it.
//     set T6_DIAG_MOVERPLATFORM=1                                         (before launch)
//     cmd t6diag_moverplatform <targetname | #entity> <dx> <dy> <dz> <seconds> (a flow: `cmd cmd t6diag_moverplatform ...`)
//     cmd t6diag_moverplatform status                                     (the local player's ground / mover, and the
//                                                                          last platform's pose, trajectory, link, record)
//     cmd t6diag_moverplatform list                                       (every script_brushmodel in use)
// ============================================================================

internal sealed partial class T6ServerGame
{
    // The console and the process output (a headless flow's log shows the latter only).
    void Print(string text)
    {
        Com_Printf(0, text);
        Console.Write(text);
    }

    /// <summary>NOT RETAIL: the environment variable that enables <see cref="MoverPlatformCommand"/> ("1").</summary>
    internal const string MoverPlatformSwitch = "T6_DIAG_MOVERPLATFORM";

    /// <summary>NOT RETAIL: the diagnostic client command.</summary>
    internal const string MoverPlatformCommand = "t6diag_moverplatform";

    /// <summary>
    /// NOT RETAIL. True when <paramref name="args"/> is the diagnostic platform command and the switch is on: the command is
    /// consumed (run, or refused with a print). False for every other command and whenever the switch is off.
    /// </summary>
    string MoverPlatformName(ushort name) => name == 0 ? "" : Encoding.Latin1.GetString(sl.SL_ConvertToString(name));

    /// <summary>NOT RETAIL: the entity the last platform command moved (-1: none), for the status line.</summary>
    int moverPlatformEntity_ = -1;

    // NOT RETAIL: the status line's platform half: the player state's times, origin and vertical speed against the
    // platform's pose, trajectory, link (absmin / absmax, contents) and newest mover_info record.
    string MoverPlatformStatus(uint ps, uint mover)
    {
        const int absmin = GL.gentity_t.r + GL.entityShared_t.absmin, absmax = GL.gentity_t.r + GL.entityShared_t.absmax;
        MoverInfo? info = SvGetMoverInfo(mover);
        string record = info is null ? "none" : string.Create(CultureInfo.InvariantCulture,
            $"t {info.Times[info.LastRecord]} z {info.Origins[info.LastRecord * 3 + 2]:F2}");
        return string.Create(CultureInfo.InvariantCulture,
            $"NOT RETAIL {MoverPlatformCommand}: level.time {level_time} ps.commandTime {mem.I32(ps + GL.playerState_s.commandTime)} ps.origin {mem.F32(ps + GL.playerState_s.origin):F2} {mem.F32(ps + GL.playerState_s.origin + 4):F2} {mem.F32(ps + GL.playerState_s.origin + 8):F2} vz {mem.F32(ps + GL.playerState_s.velocity + 8):F2} pm_flags 0x{mem.U32(ps + GL.playerState_s.pm_flags):x}; ")
            + string.Create(CultureInfo.InvariantCulture,
            $"platform {mem.I32(mover + GE.s_number)} origin {mem.F32(mover + GE.r_currentOrigin):F2} {mem.F32(mover + GE.r_currentOrigin + 4):F2} {mem.F32(mover + GE.r_currentOrigin + 8):F2} trBase z {mem.F32(mover + GE.s_pos + GL.trajectory_t.trBase + 8):F2} trType {mem.U8(mover + EntityPos)} ")
            + string.Create(CultureInfo.InvariantCulture,
            $"absmin {mem.F32(mover + absmin):F1} {mem.F32(mover + absmin + 4):F1} {mem.F32(mover + absmin + 8):F1} absmax {mem.F32(mover + absmax):F1} {mem.F32(mover + absmax + 4):F1} {mem.F32(mover + absmax + 8):F1} linked {mem.U8(mover + GE.r_linked)} contents 0x{mem.I32(mover + GE.r_contents):x} record {record}\n");
    }

    internal bool MoverPlatformClientCommand(int clientNum, string[] args)
    {
        if (args.Length < 1 || !string.Equals(args[0], MoverPlatformCommand, StringComparison.OrdinalIgnoreCase))
            return false;
        if (Environment.GetEnvironmentVariable(MoverPlatformSwitch) != "1")
            return false;
        if (args.Length == 2 && string.Equals(args[1], "status", StringComparison.OrdinalIgnoreCase))
        {
            uint client = T6GameMemory.Client(clientNum);
            uint ent = T6GameMemory.Ent(clientNum);
            Print(string.Create(CultureInfo.InvariantCulture,
                $"NOT RETAIL {MoverPlatformCommand}: client {clientNum} ground {mem.I32(client + GL.playerState_s.groundEntityNum)} mover {mem.I32(client + GL.playerState_s.moverEntityNum)} origin {mem.F32(ent + GE.r_currentOrigin):F2} {mem.F32(ent + GE.r_currentOrigin + 4):F2} {mem.F32(ent + GE.r_currentOrigin + 8):F2}; carrying movers {SvMoversCount} listed, {SvMoverInfoCount} recorded\n"));
            if (moverPlatformEntity_ >= 0)
                Print(MoverPlatformStatus(client, T6GameMemory.Ent(moverPlatformEntity_)));
            return true;
        }
        if (args.Length == 2 && string.Equals(args[1], "list", StringComparison.OrdinalIgnoreCase))
        {
            // Every script_brushmodel in use: number, targetname, script_noteworthy, target, origin, contents.
            for (int i = 0; i < level_num_entities; ++i)
            {
                uint ent = T6GameMemory.Ent(i);
                if (mem.U8(ent + GE.r_inuse) == 0 || mem.U16(ent + GE.classname) != scr_const["script_brushmodel"]) continue;
                Print(string.Create(CultureInfo.InvariantCulture,
                    $"NOT RETAIL {MoverPlatformCommand}: #{i} targetname '{MoverPlatformName(mem.U16(ent + GE.targetname))}' script_noteworthy '{MoverPlatformName(mem.U16(ent + GE.script_noteworthy))}' target '{MoverPlatformName(mem.U16(ent + GE.target))}' origin {mem.F32(ent + GE.r_currentOrigin):F1} {mem.F32(ent + GE.r_currentOrigin + 4):F1} {mem.F32(ent + GE.r_currentOrigin + 8):F1} contents 0x{mem.I32(ent + GE.r_contents):x} mins {mem.F32(ent + GE.r_mins):F1} {mem.F32(ent + GE.r_mins + 4):F1} {mem.F32(ent + GE.r_mins + 8):F1} maxs {mem.F32(ent + GE.r_maxs):F1} {mem.F32(ent + GE.r_maxs + 4):F1} {mem.F32(ent + GE.r_maxs + 8):F1}\n"));
            }
            return true;
        }
        var values = new float[4];
        bool parsed = args.Length == 6;
        for (int i = 0; parsed && i < 4; ++i)
            parsed = float.TryParse(args[i + 2], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]) && float.IsFinite(values[i]);
        if (!parsed || values[3] <= 0)
        {
            Print($"NOT RETAIL {MoverPlatformCommand}: usage: {MoverPlatformCommand} <targetname> <dx> <dy> <dz> <seconds> | status | list\n");
            return true;
        }
        uint mover = 0;
        int number = -1;
        // "#<number>": the entity of that number; else the first entity with that targetname.
        if (args[1].StartsWith('#') && int.TryParse(args[1].AsSpan(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int byNumber) &&
            (uint)byNumber < (uint)level_num_entities && mem.U8(T6GameMemory.Ent(byNumber) + GE.r_inuse) != 0)
        {
            mover = T6GameMemory.Ent(byNumber);
            number = byNumber;
        }
        for (int i = 0; i < level_num_entities && mover == 0; ++i)
        {
            uint ent = T6GameMemory.Ent(i);
            ushort targetname = mem.U16(ent + GE.targetname);
            if (mem.U8(ent + GE.r_inuse) == 0 || targetname == 0) continue;
            if (string.Equals(Encoding.Latin1.GetString(sl.SL_ConvertToString(targetname)), args[1], StringComparison.OrdinalIgnoreCase))
            {
                mover = ent;
                number = i;
            }
        }
        ushort classname = mover == 0 ? (ushort)0 : mem.U16(mover + GE.classname);
        if (mover == 0 || classname != scr_const["script_brushmodel"] && classname != scr_const["script_model"])
        {
            Print($"NOT RETAIL {MoverPlatformCommand}: no script_brushmodel / script_model has the targetname '{args[1]}'\n");
            return true;
        }
        moverPlatformEntity_ = number;
        // setmovingplatformenabled(1) (t6mp 00843070).
        mem.U32(mover + (uint)(GE.s_lerp + GL.LerpEntityState.eFlags2)) |= 0x80000000;
        // moveto(origin + delta, seconds) (t6mp 006792a0): ScriptEntCmdGetCommandTimes' total (seconds, no accel / decel).
        float[] current = ReadVec(mover + GE.r_currentOrigin);
        float[] target = [current[0] + values[0], current[1] + values[1], current[2] + values[2]];
        mem.U32(mover + GE.flags) &= 0x7fffffff;
        ScriptMover_SetupMove(mover + EntityPos, target, values[3], 0f, 0f, ReadVec(mover + GE.r_currentOrigin), mover + MoverPositionsPos);
        SV_LinkEntity(mover);
        Print(string.Create(CultureInfo.InvariantCulture,
            $"NOT RETAIL {MoverPlatformCommand}: entity {number} '{args[1]}' carries, moving from {current[0]:F1} {current[1]:F1} {current[2]:F1} to {target[0]:F1} {target[1]:F1} {target[2]:F1} over {values[3]} s (eType {mem.I16(mover + GE.s_eType)}, pos trType {mem.U8(mover + EntityPos)})\n"));
        return true;
    }
}
