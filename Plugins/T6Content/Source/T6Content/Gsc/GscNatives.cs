namespace T6.Content.Gsc;

// ============================================================================
// The builtin-call interface (Docs/T6GscVmContract.md, "Builtin interface"). The linker writes a builtin's handler
// into the bytecode as its t6mp address (GscBuiltinDef.ActionFunc, GscObjResolve 004c4bd0); the interpreter's builtin
// opcodes call the C# transcription registered for that address. An address with no registration is a loud trap
// naming it: an unported builtin never silently does nothing.
//
// Retail handlers are `void (*)(void)` (functions) and `void (*)(scr_entref_t)` (methods) that read their instance
// from the code (the server's common_functions pass SCRIPTINSTANCE_SERVER to every Scr_Get* / Scr_Add*); the port
// passes the GscInstance the call runs on, and a handler uses it exactly where retail names its instance.
// Several table entries share one handler in t6mp (e.g. 00909e90, the empty stub behind rpc / logstring / bbprint /
// the file builtins, and 0083dbc0 behind the platform tests that return false): one registration covers them all.
// ============================================================================

/// <summary>scr_entref_t (0x8): the entity a method is called on: entnum +0, classnum +2, client +4
/// (LocalClientNum_t, the client instance's local client).</summary>
internal readonly record struct scr_entref_t(ushort entnum, ushort classnum, int client);

/// <summary>A builtin function: retail <c>void (*)(void)</c>.</summary>
internal delegate void GscBuiltinFunction(GscInstance inst);

/// <summary>A builtin method: retail <c>void (*)(scr_entref_t)</c>.</summary>
internal delegate void GscBuiltinMethod(GscInstance inst, scr_entref_t entref);

internal static class GscNatives
{
    static readonly Dictionary<uint, GscBuiltinFunction> s_functions = new();
    static readonly Dictionary<uint, GscBuiltinMethod> s_methods = new();
    static readonly object s_gate = new();

    /// <summary>Registers the transcription of the builtin function whose t6mp handler is at
    /// <paramref name="t6mpAddress"/>. Registering an address twice is a port error.</summary>
    public static void Register(uint t6mpAddress, GscBuiltinFunction fn)
    {
        lock (s_gate)
        {
            if (!s_functions.TryAdd(t6mpAddress, fn))
                throw new InvalidOperationException($"GSC builtin function {t6mpAddress:x8} registered twice");
        }
    }

    /// <summary>Registers the transcription of the builtin method whose t6mp handler is at
    /// <paramref name="t6mpAddress"/>.</summary>
    public static void Register(uint t6mpAddress, GscBuiltinMethod fn)
    {
        lock (s_gate)
        {
            if (!s_methods.TryAdd(t6mpAddress, fn))
                throw new InvalidOperationException($"GSC builtin method {t6mpAddress:x8} registered twice");
        }
    }

    /// <summary>The function registered for a handler address; an unregistered one is a loud trap.</summary>
    public static GscBuiltinFunction Function(uint t6mpAddress)
    {
        lock (s_gate)
        {
            if (s_functions.TryGetValue(t6mpAddress, out GscBuiltinFunction? fn))
                return fn;
        }
        throw new GscTrapException(t6mpAddress, $"GSC builtin function {BuiltinName(t6mpAddress, method: false)} is not ported");
    }

    /// <summary>The method registered for a handler address; an unregistered one is a loud trap.</summary>
    public static GscBuiltinMethod Method(uint t6mpAddress)
    {
        lock (s_gate)
        {
            if (s_methods.TryGetValue(t6mpAddress, out GscBuiltinMethod? fn))
                return fn;
        }
        throw new GscTrapException(t6mpAddress, $"GSC builtin method {BuiltinName(t6mpAddress, method: true)} is not ported");
    }

    /// <summary>Whether a handler address has a registration (reports and coverage).</summary>
    public static bool IsRegistered(uint t6mpAddress, bool method)
    {
        lock (s_gate)
            return method ? s_methods.ContainsKey(t6mpAddress) : s_functions.ContainsKey(t6mpAddress);
    }

    /// <summary>The table names that use a handler address (for trap messages).</summary>
    public static string BuiltinName(uint t6mpAddress, bool method)
    {
        IEnumerable<GscBuiltinDef[]> tables = method
            ? [GscBuiltins.player_methods, GscBuiltins.scriptent_methods, GscBuiltins.scriptvehicle_methods,
               GscBuiltins.hudelem_methods, GscBuiltins.helicopter_methods, GscBuiltins.actor_methods,
               GscBuiltins.common_methods, GscBuiltins.builtin_methods, GscBuiltins.client_methods,
               GscBuiltins.client_project_methods]
            : [GscBuiltins.functions, GscBuiltins.common_functions, GscBuiltins.client_functions,
               GscBuiltins.client_project_functions];
        var names = tables.SelectMany(t => t).Where(d => d.ActionFunc == t6mpAddress).Select(d => d.ActionString)
            .Distinct().ToArray();
        return names.Length == 0 ? "(no table entry)" : string.Join(" / ", names);
    }
}
