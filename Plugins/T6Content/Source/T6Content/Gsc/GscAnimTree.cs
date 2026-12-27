using System.Text;
using static T6.Content.Gsc.GscSys;

namespace T6.Content.Gsc;

// ============================================================================
// cscr_animtree, the link-time half (Docs/T6GscVmContract.md lane C): #using_animtree makes the named tree the
// object's current one (Scr_UsingTree: gScrAnimPub.animTreeNames, the tree's "names" array, and its index in
// using_xanim_lookup), and every %anim reference is emitted under its name in that array (Scr_EmitAnimation): the
// array's entry holds a VAR_CODEPOS chain threaded through the bytecode sites (each site holds the previous head), which
// the precache (Scr_PrecacheAnimTrees -> Scr_LoadAnimTreeAtIndex) later walks to write the animation values.
// The precache needs the XAnim trees (XAnimCreateAnimsWithValues, Scr_CreateAllAnimTreeData): not transcribed, a loud
// trap.
//
// Transcribed from t6mp, which splits and lays these out differently from the dedicated reference: Scr_UsingTree
// 0059f870 (3 arguments: inst, filename, sourcePos), Scr_UsingTreeInternal 008f0c50 (register arguments ecx = inst,
// eax = user; calls GetObject / FindObject / GetVariable / GetArray where the server inlines them),
// Scr_EmitAnimation 005009e0, Scr_EmitAnimationInternal 008f04d0 (edi = inst, eax = names), Scr_BeginLoadAnimTrees
// 00514860, Scr_EndLoadAnimTrees 004ccc50, Scr_IsIdentifier 006a8340 (t6mp 00687900 per character).
// t6mp globals: gScrAnimPub 02c17cf8 (0x41c per instance: animtrees +0, animtree_node +4, animTreeNames +8,
// xanim_lookup[2][128] +0xc, xanim_num[2] +0x40c, animTreeIndex +0x414, animtree_loading +0x418), gScrAnimGlob
// 02c164e0 (0x40c per instance: start, pos, using_xanim_lookup[2][128] as u32 in t6mp (u16 in the server), bAnimCheck),
// the client emit counter 02c18538 (the reference's iFoo), com_sv_running 02562bc8 ("sv_running").
// ============================================================================

/// <summary>scrAnimPub_t (t6mp 0x41c).</summary>
internal sealed class scrAnimPub_t
{
    public uint animtrees;
    public uint animtree_node;
    public uint animTreeNames;
    /// <summary>scr_animtree_t xanim_lookup[2][128] (XAnim_s*; written by the precache).</summary>
    public readonly uint[][] xanim_lookup = [new uint[128], new uint[128]];
    public readonly uint[] xanim_num = new uint[2];
    public uint animTreeIndex;
    public bool animtree_loading;
}

/// <summary>scrAnimGlob_t (t6mp 0x40c).</summary>
internal sealed class scrAnimGlob_t
{
    public uint start;
    public uint pos;
    /// <summary>using_xanim_lookup[2][128]: the animtrees child (variable id) of each tree a user loaded, by index.</summary>
    public readonly uint[][] using_xanim_lookup = [new uint[128], new uint[128]];
    public int bAnimCheck;
}

/// <summary>Lane C's animtree globals of a script instance.</summary>
internal sealed partial class GscInstance
{
    public readonly scrAnimPub_t gScrAnimPub = new();
    public readonly scrAnimGlob_t gScrAnimGlob = new();

    /// <summary>Dvar_GetBool(com_sv_running) (t6mp 02562bc8): whether a server is running (the host's fact).</summary>
    public Func<bool>? com_sv_running;

    /// <summary>Demo_IsPlaying (t6mp 00510790: demo.state == DEMO_STATE_PLAYING). Null: the port has no demo playback,
    /// so no demo plays.</summary>
    public Func<bool>? Demo_IsPlaying;

    /// <summary>The client instance's Scr_EmitAnimationInternal counter (t6mp 02c18538; iFoo in the reference). One
    /// global in retail; only the client instance increments it.</summary>
    public static uint iFoo;
}

internal static class GscAnimTree
{
    // ===== t6mp 006a8340: Scr_IsIdentifier (server 0076f8c0) =====
    // Every character a letter, digit or '_' (t6mp 00687900 on the sign-extended char); the empty string is one.
    public static bool Scr_IsIdentifier(ReadOnlySpan<byte> token)
    {
        foreach (byte b in token)
        {
            int c = (sbyte)b;
            if (!((uint)(c - 'a') <= 0x19u || (uint)(c - 'A') <= 0x19u || (uint)(c - '0') <= 9u || c == '_'))
                return false;
        }
        return true;
    }

    // ===== t6mp 0059f870: Scr_UsingTree (server 0076ed80) =====
    // com_sv_running false: an identifier tree (else nothing) becomes current with user 0. Running: the client instance
    // likewise (user 0, gScrAnimPub[1]); the server instance refuses a non-identifier (CompileError(inst, sourcePos,
    // "bad anim tree name")) and takes user 1.
    public static void Scr_UsingTree(GscInstance inst, ReadOnlySpan<byte> filename, uint sourcePos)
    {
        var running = inst.com_sv_running ?? throw new GscTrapException(0x0059f870, "Scr_UsingTree: com_sv_running is not supplied by the host");
        if (!running())
        {
            if (!Scr_IsIdentifier(filename))
                return;
            inst.gScrAnimPub.animTreeNames = Scr_UsingTreeInternal(inst, filename, out inst.gScrAnimPub.animTreeIndex, 0);
            return;
        }
        if (inst.inst == ScriptInstance.SCRIPTINSTANCE_CLIENT)
        {
            if (!Scr_IsIdentifier(filename))
                return;
            inst.gScrAnimPub.animTreeNames = Scr_UsingTreeInternal(inst, filename, out inst.gScrAnimPub.animTreeIndex, 0);
            return;
        }
        if (!Scr_IsIdentifier(filename))
        {
            CompileError(inst, sourcePos, "bad anim tree name");
            return;
        }
        inst.gScrAnimPub.animTreeNames = Scr_UsingTreeInternal(inst, filename, out inst.gScrAnimPub.animTreeIndex, 1);
    }

    // ===== t6mp 008f0c50: Scr_UsingTreeInternal (server 0076e9f0) =====
    // A demo playing whose name is "multiplayer" (I_stricmp) and whose version is at most 9 uses "multiplayer_v1"
    // (t6mp has no zombies arm). The canonical file name's script string (Scr_CreateCanonicalFilename, type 7) names the
    // tree in gScrAnimPub.animtrees: a new one gets its object (GetObject) and the next index of the user
    // (++xanim_num[user], using_xanim_lookup[user][n] = its child); a known one its object (FindObject) and its index
    // (the first using_xanim_lookup[user][1..xanim_num] holding the child, else 0). Returns the tree's "names" array:
    // GetArray of its child 0 (GetVariable).
    static uint Scr_UsingTreeInternal(GscInstance inst, ReadOnlySpan<byte> filename, out uint index, int user)
    {
        if (inst.Demo_IsPlaying?.Invoke() == true && Encoding.Latin1.GetString(filename).Equals("multiplayer", StringComparison.OrdinalIgnoreCase))
            Trap(0x008f0c78, "Scr_UsingTreeInternal: Demo_GetVersion (demo playback) is not transcribed");
        byte[] name = new byte[filename.Length + 1];
        filename.CopyTo(name);
        uint nameId = inst.sl.Scr_CreateCanonicalFilename(name);
        uint id = GscVariable.FindVariable(inst, inst.gScrAnimPub.animtrees, nameId);
        uint tree;
        if (id == 0)
        {
            id = GscVariable.GetNewVariable(inst, inst.gScrAnimPub.animtrees, nameId);
            tree = GscVariable.GetObject(inst, id);
            uint n = ++inst.gScrAnimPub.xanim_num[user];
            inst.gScrAnimGlob.using_xanim_lookup[user][n] = id;
            index = n;
        }
        else
        {
            tree = inst.gScrVarGlob.childVariableValue[id].u;
            index = 0;
            for (uint i = 1; i <= inst.gScrAnimPub.xanim_num[user]; ++i)
            {
                if (inst.gScrAnimGlob.using_xanim_lookup[user][i] == id)
                {
                    index = i;
                    break;
                }
            }
        }
        uint names = GscVariable.GetArray(inst, GscVariable.GetVariable(inst, tree, 0));
        inst.sl.SL_RemoveRefToString(nameId);
        return names;
    }

    // ===== t6mp 005009e0: Scr_EmitAnimation (server: inlined in _GscObjLink) =====
    // No current tree: CompileError(inst, sourcePos, "#using_animtree was not specified"); else the emit into its names.
    public static void Scr_EmitAnimation(GscInstance inst, uint pos, uint animName, uint sourcePos)
    {
        if (inst.gScrAnimPub.animTreeNames == 0)
        {
            CompileError(inst, sourcePos, "#using_animtree was not specified");
            return;
        }
        Scr_EmitAnimationInternal(inst, pos, animName, inst.gScrAnimPub.animTreeNames);
    }

    // ===== t6mp 008f04d0: Scr_EmitAnimationInternal (server 0076d410) =====
    // The client instance counts the call (iFoo). A name not in the names array yet: a new child (GetNewVariable), the
    // site's dword cleared, the child's old value released and the child set to VAR_CODEPOS pos. A known name: the site
    // takes the child's value (the previous head of the chain) and the child points at the site.
    static void Scr_EmitAnimationInternal(GscInstance inst, uint pos, uint animName, uint names)
    {
        GscScriptMemory m = inst.scriptMemory ?? throw new GscTrapException(0x008f04d0, "Scr_EmitAnimationInternal: no zone address space");
        if (inst.inst == ScriptInstance.SCRIPTINSTANCE_CLIENT)
            ++GscInstance.iFoo;
        uint id = GscVariable.FindVariable(inst, names, animName);
        if (id == 0)
        {
            id = GscVariable.GetNewVariable(inst, names, animName);
            m.W32(pos, 0);
            ref ChildVariableValue child = ref inst.gScrVarGlob.childVariableValue[id];
            GscVariable.RemoveRefToValue(inst, child.type, child.u);
            child.u = pos;
            child.type = (byte)VarType.VAR_CODEPOS;
            return;
        }
        ref ChildVariableValue known = ref inst.gScrVarGlob.childVariableValue[id];
        m.W32(pos, known.u);
        known.u = pos;
    }

    // ===== t6mp 00514860: Scr_BeginLoadAnimTrees (server 0076fa60) =====
    // (Inlined again at the end of t6mp's Scr_BeginLoadScripts.) animtree_loading, xanim_num[user] = 0,
    // xanim_lookup[user][0] = 0, a new animtrees array, developer_statement = 0, animtree_node = 0.
    public static void Scr_BeginLoadAnimTrees(GscInstance inst, int user)
    {
        inst.gScrAnimPub.animtree_loading = true;
        inst.gScrAnimPub.xanim_num[user] = 0;
        inst.gScrAnimPub.xanim_lookup[user][0] = 0;
        uint animtrees = GscVariable.Scr_AllocArray(inst);
        inst.gScrCompilePub.developer_statement = 0;
        inst.gScrAnimPub.animtree_node = 0;
        inst.gScrAnimPub.animtrees = animtrees;
    }

    // ===== t6mp 004ccc50: Scr_EndLoadAnimTrees (server 0076fe50) =====
    // The animtrees array cleared and released (animtrees = 0), animtree_node released when set, SL_ShutdownSystem(2);
    // a program buffer without an end gets one (Hunk_UserAlloc(0)); animtree_loading = false.
    public static void Scr_EndLoadAnimTrees(GscInstance inst)
    {
        GscVariable.ClearObject(inst, inst.gScrAnimPub.animtrees);
        GscVariable.RemoveRefToObject(inst, inst.gScrAnimPub.animtrees);
        uint node = inst.gScrAnimPub.animtree_node;
        inst.gScrAnimPub.animtrees = 0;
        if (node != 0)
            GscVariable.RemoveRefToObject(inst, node);
        inst.sl.SL_ShutdownSystem(2);
        if (inst.gScrVarPub.programBuffer != 0 && inst.gScrVarPub.endScriptBuffer == 0)
            inst.gScrVarPub.endScriptBuffer = GscMain.Hunk_UserAlloc(inst, 0);
        inst.gScrAnimPub.animtree_loading = false;
    }

    // ===== t6mp ?: Scr_PrecacheAnimTrees (server 0076fdc0) =====
    // Loads each tree of the user (Scr_LoadAnimTreeAtIndex 1 .. xanim_num[user]); the server instance prints
    // "%i: " / " [%i]\n" around each. The tree load (XAnim) is not transcribed: a loud trap when there is a tree.
    public static void Scr_PrecacheAnimTrees(GscInstance inst, int user)
    {
        if (inst.gScrAnimPub.xanim_num[user] != 0)
            Trap(0x0076f2c0, "Scr_LoadAnimTreeAtIndex (XAnimCreateAnimsWithValues, Scr_CreateAllAnimTreeData) is not transcribed");
    }

    // ===== t6mp 005c58d0: CompileError (server cscr_parser) =====
    // Reached at link time only by a malformed #using_animtree record; the parser's error report (the source position
    // lookup, the developer / compile-time arms) is not transcribed: a loud trap with the message.
    static void CompileError(GscInstance inst, uint sourcePos, string message)
    {
        _ = inst;
        Trap(0x005c58d0, $"CompileError(sourcePos {sourcePos}): {message}");
    }
}
