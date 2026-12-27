using System.Runtime.CompilerServices;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// The cgame's process globals (task B3): the state of the cgame module that lives in the process, not in a game or a map.
// Today that is the CRT rand() seed the cgame's rand()-using builtins advance (holdrand, t6mp 00d631f8, t6zm 00d590d8).
// One object per host, as the process owners T6PhysWorld / T6ScriptProcess.
//
// Seeding (retail): G_InitGame stores randomSeed here (t6mp 006a2226 -> 004a0ac0), so only a process that runs the
// server game seeds it (the listen host). A remote client's G_InitGame never runs: its seed stays what the process
// started with (0, .data) until its own code seeds it.
// ============================================================================

internal sealed class T6CgameGlobals : IT6CgameRandom
{
    static readonly ConditionalWeakTable<LuiCodHost, T6CgameGlobals> s_byHost = new();

    public static T6CgameGlobals ForHost(LuiCodHost host) => s_byHost.GetValue(host, static _ => new T6CgameGlobals());

    uint holdrand_d631f8_;

    /// <summary>The CRT rand() seed (holdrand, t6mp 00d631f8).</summary>
    public ref uint holdrand_d631f8 => ref holdrand_d631f8_;
}
