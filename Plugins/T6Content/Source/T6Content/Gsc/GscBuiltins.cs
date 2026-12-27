namespace T6.Content.Gsc;

// ============================================================================
// The GSC builtin lookups the linker's resolver asks (t6mp GscObjResolve 004c4bd0: script instance 0 -> Scr_GetFunction /
// Scr_GetMethod, instance 1 -> CScr_GetFunction / CScr_GetMethod), over the retail tables generated from t6mp
// (GscBuiltins.g.cs, Tools/generate_gsc_builtins.py). Each lookup is a linear strcmp over its table; a hit hands back the
// table's own name string, the argument bounds and, where the lookup reports it, the type (1: developer builtin, which
// the resolver refuses outside a /# #/ block). The handler is the retail t6mp address of the builtin's C function: the
// VM binds its C# transcription by that address (the HksNatives pattern), so an unported builtin is a loud trap naming
// the address, never a silent no-op.
// ============================================================================

/// <summary>BuiltinFunctionDef / BuiltinMethodDef (0x18): actionString, constId (its scr_const string), min_args,
/// max_args, actionFunc (t6mp address), type (1 = developer only).</summary>
internal readonly record struct GscBuiltinDef(string ActionString, uint ConstId, int MinArgs, int MaxArgs, uint ActionFunc,
    int Type);

internal static partial class GscBuiltins
{
    // The shipped t6zm listen-server/client tables use distinct constant-one handlers,
    // unlike t6mp's shared constant-zero platform handler. Select the product table
    // while linking; the handler itself does not query mutable session bits.
    public static uint Scr_GetFunction(GscInstance inst, ref string pName, ref int type, ref int minArgs, ref int maxArgs)
    {
        uint func = Scr_GetFunction(ref pName, ref type, ref minArgs, ref maxArgs);
        return SelectProductFunction(inst, pName, func, 0x0083bd30);
    }

    public static uint CScr_GetFunction(GscInstance inst, ref string pName, ref int type, ref int minArgs, ref int maxArgs)
    {
        uint func = CScr_GetFunction(ref pName, ref type, ref minArgs, ref maxArgs);
        return SelectProductFunction(inst, pName, func, 0x007c1060);
    }

    public static uint Scr_GetMethod(GscInstance inst, ref string pName, ref int type, ref int minArgs, ref int maxArgs)
    {
        uint func = Scr_GetMethod(ref pName, ref type, ref minArgs, ref maxArgs);
        if (func == 0 || ((inst.host?.sSessionModeState ?? 0) & 0x10u) == 0 || inst.inst != ScriptInstance.SCRIPTINSTANCE_SERVER)
            return func;
        // t6mp points these player methods at the shared empty stub 00909e90. The Zombies server has a real handler for
        // each (CoDMPServer 0058a7e0 / 0058a890 PlayerCmd_Enable/DisableAfterlife, 005ec490 / 005ec540
        // Scr_Set/ClearPlayerGravity). They have the same argument bounds, so only the handler key changes.
        return pName switch
        {
            "enableafterlife" => 0x0058a7e0,
            "disableafterlife" => 0x0058a890,
            "setplayergravity" => 0x005ec490,
            "clearplayergravity" => 0x005ec540,
            _ => func,
        };
    }

    static uint SelectProductFunction(GscInstance inst, string name, uint mpFunction, uint zombiesFunction)
    {
        if (mpFunction == 0 || ((inst.host?.sSessionModeState ?? 0) & 0x10u) == 0)
            return mpFunction;
        if (name == "sessionmodeiszombiesgame")
            return zombiesFunction;
        // These five ZM server rows have the same min/max/type as the generated
        // MP rows, but distinct handlers. Keep the MP shared 00855810 stub and
        // every client lookup intact. Shipped t6zm rows 00d44eb0..00d44f58.
        if (inst.inst != ScriptInstance.SCRIPTINSTANCE_SERVER)
            return mpFunction;
        return name switch
        {
            "recordnumzombierounds" => 0x00854280,
            "recordmatchsummaryzombieendgamedata" => 0x008543d0,
            "recordmatchinit" => 0x00854490,
            "recordzombieroundstart" => 0x00854430,
            "recordzombieroundend" => 0x00854460,
            _ => mpFunction,
        };
    }

    // The loop every lookup inlines (t6mp 00659130 ...): strcmp(*pName, table[i].actionString) over the whole table; on a
    // hit *pName = table[i].actionString and the entry is returned.
    static bool Find(GscBuiltinDef[] table, ref string pName, out GscBuiltinDef def)
    {
        foreach (GscBuiltinDef entry in table)
        {
            if (string.CompareOrdinal(pName, entry.ActionString) == 0)
            {
                pName = entry.ActionString;
                def = entry;
                return true;
            }
        }
        def = default;
        return false;
    }

    // Lookups that report type (the function tables, BuiltIn_GetCommonMethod, BuiltIn_GetMethod): *type = +0x14,
    // *min_args = +0x08, *max_args = +0x0c, return actionFunc (+0x10); a miss returns 0 and writes nothing.
    static uint Lookup(GscBuiltinDef[] table, ref string pName, ref int type, ref int minArgs, ref int maxArgs)
    {
        if (!Find(table, ref pName, out GscBuiltinDef def))
            return 0;
        type = def.Type;
        minArgs = def.MinArgs;
        maxArgs = def.MaxArgs;
        return def.ActionFunc;
    }

    // The per-class method lookups (Player / ScriptEnt / ScriptVehicle / HudElem / Helicopter / Actor_GetMethod) take no
    // type: *min_args = +0x08, *max_args = +0x0c, return actionFunc.
    static uint Lookup(GscBuiltinDef[] table, ref string pName, ref int minArgs, ref int maxArgs)
    {
        if (!Find(table, ref pName, out GscBuiltinDef def))
            return 0;
        minArgs = def.MinArgs;
        maxArgs = def.MaxArgs;
        return def.ActionFunc;
    }

    // ===== t6mp 00659130: Scr_GetFunction (server 005ebf50) =====
    // functions (00d4dcf8), then 005a5640 over common_functions (00c74de0) with the same arguments (0065918d).
    public static uint Scr_GetFunction(ref string pName, ref int type, ref int minArgs, ref int maxArgs)
    {
        uint func = Lookup(functions, ref pName, ref type, ref minArgs, ref maxArgs);
        return func != 0 ? func : Lookup(common_functions, ref pName, ref type, ref minArgs, ref maxArgs);
    }

    // ===== t6mp 0056b290: Scr_GetMethod (server 005ef430) =====
    // *type = 0 (0056b2a7), then the first hit of Player_GetMethod 0067a690, ScriptEnt_GetMethod 006d97a0,
    // ScriptVehicle_GetMethod 00665900, HudElem_GetMethod 006553c0, Helicopter_GetMethod 00618280, Actor_GetMethod
    // 00426630, BuiltIn_GetCommonMethod 00569650, BuiltIn_GetMethod 0085a6b0.
    public static uint Scr_GetMethod(ref string pName, ref int type, ref int minArgs, ref int maxArgs)
    {
        type = 0;
        uint func = Lookup(player_methods, ref pName, ref minArgs, ref maxArgs);
        if (func == 0)
            func = Lookup(scriptent_methods, ref pName, ref minArgs, ref maxArgs);
        if (func == 0)
            func = Lookup(scriptvehicle_methods, ref pName, ref minArgs, ref maxArgs);
        if (func == 0)
            func = Lookup(hudelem_methods, ref pName, ref minArgs, ref maxArgs);
        if (func == 0)
            func = Lookup(helicopter_methods, ref pName, ref minArgs, ref maxArgs);
        if (func == 0)
            func = Lookup(actor_methods, ref pName, ref minArgs, ref maxArgs);
        if (func == 0)
            func = Lookup(common_methods, ref pName, ref type, ref minArgs, ref maxArgs);
        if (func == 0)
            func = Lookup(builtin_methods, ref pName, ref type, ref minArgs, ref maxArgs);
        return func;
    }

    // ===== t6mp 005dd610: CScr_GetFunction (server 00482ac0) =====
    // client_functions (00d46168), then 006ff1b0 over client_project_functions (00d47968) (005dd66d).
    public static uint CScr_GetFunction(ref string pName, ref int type, ref int minArgs, ref int maxArgs)
    {
        uint func = Lookup(client_functions, ref pName, ref type, ref minArgs, ref maxArgs);
        return func != 0 ? func : Lookup(client_project_functions, ref pName, ref type, ref minArgs, ref maxArgs);
    }

    // ===== t6mp 00604cf0: CScr_GetMethod (server 0048b620) =====
    // client_methods (00c6cc78), then 00483a40 over client_project_methods (00c6dca0) (00604d4d).
    public static uint CScr_GetMethod(ref string pName, ref int type, ref int minArgs, ref int maxArgs)
    {
        uint func = Lookup(client_methods, ref pName, ref type, ref minArgs, ref maxArgs);
        return func != 0 ? func : Lookup(client_project_methods, ref pName, ref type, ref minArgs, ref maxArgs);
    }
}
