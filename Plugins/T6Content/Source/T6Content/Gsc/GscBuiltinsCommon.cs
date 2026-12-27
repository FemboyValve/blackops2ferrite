namespace T6.Content.Gsc;

// ============================================================================
// Lane E (Docs/T6GscVmContract.md, "Builtin interface"): the builtins of common_functions / functions that need only
// the parameter API (lane D), the script strings (lane A) and the variables (lane B) — math, vectors, angles, strings,
// type tests, arrays. Each handler is registered under its t6mp address (GscBuiltins.g.cs) and verified against t6mp's
// own handler by T6ContentTests gsc-builtins (Tools/gsc_builtins_oracle.py). Entity / player / game builtins belong
// to the game lanes (G2 / G4).
// ============================================================================

internal static partial class GscBuiltinsCommon
{
    static readonly object s_gate = new();
    static bool s_registered;

    /// <summary>Registers every lane E builtin with <see cref="GscNatives"/> (once per process).</summary>
    public static void Register()
    {
        lock (s_gate)
        {
            if (s_registered)
                return;
            RegisterMath();
            RegisterVector();
            RegisterString();
            RegisterAngle();
            RegisterArray();
            RegisterMisc();
            RegisterDvar();
            RegisterSession();
            RegisterTable();
            RegisterClient();
            RegisterStub();
            s_registered = true;
        }
    }
}
