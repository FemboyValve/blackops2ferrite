using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// The seam through which the server game starts script threads: Scr_ExecThread(handle) for the level / gametype entry
// points and Scr_ExecEntThreadNum(entity, handle) for the player callbacks (CodeCallback_PlayerConnect / Disconnect,
// ...). The game uses the VM; a harness may substitute a runner (the flow rig runs without scripts).
// ============================================================================

internal interface IServerScriptRunner
{
    /// <summary>Scr_ExecThread(0, handle, 0) then Scr_FreeThread.</summary>
    void ExecThreadAndFree(T6ServerGame game, uint handle);

    /// <summary>Scr_ExecThread with arguments already pushed (actor type precache).</summary>
    void ExecThreadAndFree(T6ServerGame game, uint handle, uint paramcount)
    {
        if (paramcount == 0) ExecThreadAndFree(game, handle);
        else throw new InvalidOperationException("Script runner does not own argument-bearing global threads");
    }

    /// <summary>Scr_ExecEntThreadNum(entnum, 0, handle, 0) then RemoveRefToObject of the thread.</summary>
    void ExecEntThreadAndFree(T6ServerGame game, int entnum, uint handle);

    /// <summary>The same with <paramref name="paramcount"/> arguments already pushed (the damage / killed callbacks).</summary>
    void ExecEntThreadAndFree(T6ServerGame game, int entnum, uint handle, uint paramcount);
}

/// <summary>The retail behaviour: the GSC VM runs the thread.</summary>
internal sealed class VmServerScriptRunner : IServerScriptRunner
{
    public static readonly VmServerScriptRunner Instance = new();

    public void ExecThreadAndFree(T6ServerGame game, uint handle)
    {
        ushort thread = GscVm.Scr_ExecThread(game.inst, handle, 0);
        GscVm.Scr_FreeThread(game.inst, thread);
    }

    public void ExecThreadAndFree(T6ServerGame game, uint handle, uint paramcount)
    {
        ushort thread = GscVm.Scr_ExecThread(game.inst, handle, paramcount);
        GscVm.Scr_FreeThread(game.inst, thread);
    }

    public void ExecEntThreadAndFree(T6ServerGame game, int entnum, uint handle)
    {
        ushort thread = GscVm.Scr_ExecEntThreadNum(game.inst, entnum, 0, handle, 0, 0);
        GscVariable.RemoveRefToObject(game.inst, thread);
    }

    public void ExecEntThreadAndFree(T6ServerGame game, int entnum, uint handle, uint paramcount)
    {
        ushort thread = GscVm.Scr_ExecEntThreadNum(game.inst, entnum, 0, handle, paramcount, 0);
        GscVariable.RemoveRefToObject(game.inst, thread);
    }
}

/// <summary>TEST DOUBLE (the flow rig): no thread runs.</summary>
internal sealed class NoServerScriptRunner : IServerScriptRunner
{
    public void ExecThreadAndFree(T6ServerGame game, uint handle) { }
    public void ExecEntThreadAndFree(T6ServerGame game, int entnum, uint handle) { }

    /// <summary>No thread runs: the pushed arguments are dropped.</summary>
    public void ExecEntThreadAndFree(T6ServerGame game, int entnum, uint handle, uint paramcount)
    {
        scrVmPub_t vm = game.inst.gScrVmPub;
        for (uint i = 0; i < paramcount; ++i)
        {
            GscVariable.RemoveRefToValue(game.inst, game.inst.vmValues[vm.top].type, game.inst.vmValues[vm.top].u);
            --vm.top;
            --vm.inparamcount;
        }
    }
}
