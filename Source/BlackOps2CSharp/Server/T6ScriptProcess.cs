using System.Runtime.CompilerServices;
using T6.Content.Gsc;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// The script system's process-wide owner (task B2). In retail the script string table (SL_Init, WinMain), the memory tree
// (MT_Init), the script memory, the canonical strings and the CLIENT script instance (Scr_Init of SCRIPTINSTANCE_CLIENT,
// CL_InitOnceForAllClients) belong to the process: the listen server and every cgame of it use the same objects, and a server
// game boots, shuts down its own instance (Scr_ShutdownSystem(inst, ...), G_ShutdownGame) and boots again without recreating
// them. The port's process analogue is the client host (as T6PhysWorld.ForHost), so the owner is one object per host.
//
// Reset semantics (unchanged by this move):
//   * G_ShutdownGame (t6mp 0056ddc0 -> Scr_ShutdownSystem(inst, !savepersist), Server/GShutdown.cs) shuts down the SERVER instance
//     only; the string table, the memory tree and the client instance stay (the cgame's own Scr_ShutdownSystem(clientInst) is
//     T6ClientScriptRuntime's). SL_ShutdownSystem belongs to the complete shutdown, which ends the process's game; the host
//     then disposes this object (ReleaseScriptMemory) and a host that starts a new game calls Boot again, which makes every
//     owned object new (what a new process would have). Nothing is reset by a map restart / level change here.
// ============================================================================

/// <summary>The cgame's view of the script process: the string list and the client instance.</summary>
internal sealed class T6ScriptProcess : IT6ClientScriptProcess
{
    static readonly ConditionalWeakTable<LuiCodHost, T6ScriptProcess> s_byHost = new();

    /// <summary>The process's script system (the client host is the port's process): created empty the first time anything asks;
    /// <see cref="Boot"/> runs SL_Init / Scr_Init of the client instance.</summary>
    public static T6ScriptProcess ForHost(LuiCodHost host) => s_byHost.GetValue(host, static _ => new T6ScriptProcess());

    /// <summary>The memory tree (gScrMemTreePub, t6mp MT_Init: process-wide).</summary>
    public GscMemoryTree mt { get; private set; } = null!;
    /// <summary>The script string table (SL_Init, WinMain: process-wide).</summary>
    public GscStringList sl { get; private set; } = null!;
    /// <summary>SCRIPTINSTANCE_CLIENT (Scr_Init in CL_InitOnceForAllClients).</summary>
    public GscInstance clientInst { get; private set; } = null!;
    /// <summary>The script memory (regions in the database's address space).</summary>
    public GscScriptMemory scriptMemory { get; private set; } = null!;
    GscCanonicalStrings canonical_ = null!;
    GscScrConst scrConst_ = null!;
    Func<bool> comSvRunning_ = static () => false;

    public bool Booted => sl != null;

    /// <summary>SL_Init + MT_Init + the script memory + the canonical strings + the client instance's Scr_InitVariables.
    /// Order is that of the retail boot (Com_Init: MT_Init / SL_Init, then the client instance, then the server's).</summary>
    public void Boot(XAssetDatabase database, string? standinRoot, Action<string> print, GscScrConst scrConst, Func<bool> comSvRunning)
    {
        mt = new GscMemoryTree();
        mt.MT_Init();
        sl = new GscStringList(mt);
        sl.SL_Init();
        scriptMemory = new GscScriptMemory(database, standinRoot) { Print = print };
        canonical_ = new GscCanonicalStrings();
        scrConst_ = scrConst;
        comSvRunning_ = comSvRunning;
        clientInst = CreateInstance(ScriptInstance.SCRIPTINSTANCE_CLIENT);
    }

    /// <summary>A script instance of this process (Scr_InitVariables 00515480 over the shared string list, memory and canonical strings).</summary>
    public GscInstance CreateInstance(ScriptInstance which)
    {
        var i = new GscInstance(which, sl);
        GscVariable.Scr_InitVariables(i);
        i.scriptMemory = scriptMemory;
        i.canonicalStrings = canonical_;
        i.scr_const = scrConst_;
        i.com_sv_running = comSvRunning_;
        return i;
    }

    /// <summary>Host-side teardown (not a retail routine): the script memory's regions leave the database's address space.</summary>
    public void ReleaseScriptMemory(GscScriptMemory? memory)
    {
        if (memory == null || !ReferenceEquals(memory, scriptMemory)) return;
        scriptMemory.Release();
        scriptMemory = null!;
    }
}
