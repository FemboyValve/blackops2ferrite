using System.Diagnostics.CodeAnalysis;

namespace T6.Content.Gsc;

// ============================================================================
// Shared pieces of the GSC VM port (Docs/T6GscVmContract.md): the loud trap, Com_Error, the script critical sections,
// the script instances.
// ============================================================================

/// <summary>scriptInstance_t: 0 the server VM, 1 the client (cgame) VM.</summary>
internal enum ScriptInstance
{
    SCRIPTINSTANCE_SERVER = 0,
    SCRIPTINSTANCE_CLIENT = 1,
}

/// <summary>A loud trap: an untranscribed path, or a builtin address with no registered body. Never caught by the VM's
/// error handling: it is a port gap, not a script error.</summary>
internal sealed class GscTrapException(uint t6mpAddress, string what)
    : Exception($"GSC trap: {what} (t6mp {t6mpAddress:x8})")
{
    public readonly uint Address = t6mpAddress;
}

/// <summary>Com_Error raised by script code (retail: the engine's error longjmp to the frame handler).</summary>
internal sealed class GscComErrorException(int code, string text) : Exception($"Com_Error({code}): {text}")
{
    public readonly int Code = code;
    public readonly string Text = text;
}

internal static class GscSys
{
    /// <summary>errorParm_t ERR_FATAL / ERR_DROP.</summary>
    public const int ERR_FATAL = 0, ERR_DROP = 1;

    /// <summary>The critical section the script memory tree takes (t6mp Sys_EnterCriticalSection(0x1c) 00453100 /
    /// Sys_LeaveCriticalSection 00524a70 around every MT operation).</summary>
    public const int CRITSECT_SCRIPT_MEMORY_TREE = 0x1c;

    static readonly object[] s_criticalSections = CreateSections();

    static object[] CreateSections()
    {
        var sections = new object[0x40];
        for (int i = 0; i < sections.Length; ++i)
            sections[i] = new object();
        return sections;
    }

    public static void Sys_EnterCriticalSection(int cs) => Monitor.Enter(s_criticalSections[cs]);
    public static void Sys_LeaveCriticalSection(int cs) => Monitor.Exit(s_criticalSections[cs]);

    [DoesNotReturn]
    public static void Com_Error(int code, string text) => throw new GscComErrorException(code, text);

    [DoesNotReturn]
    public static void Trap(uint t6mpAddress, string what) => throw new GscTrapException(t6mpAddress, what);
}
