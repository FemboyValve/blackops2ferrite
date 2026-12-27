using System.Globalization;
using System.Text;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

internal static class T6ClientGumpBuiltins
{
    internal static void Register()
    {
        // Canonical MP registration keys; actual contracts authenticated against
        // ZM007ccdf0/007ccf20, not MP addresses interpreted as ZM bodies.
        GscNatives.Register(0x007cd870, (GscBuiltinFunction)(instance =>
        {
            byte[] name = GscVm.Scr_GetString(instance, 0).ToArray();
            if (name.Length == 0 || name[0] == 0) return;
            int slot = GscVm.Scr_GetInt(instance, 1);
            World(instance, 0x007ccdf0).QueueGumpLoad(name, slot);
        }));
        GscNatives.Register(0x007cd9a0, (GscBuiltinFunction)(instance =>
        {
            int slot = GscVm.Scr_GetInt(instance, 0);
            World(instance, 0x007ccf20).FlushGump(slot);
        }));
        // ===== t6zm 007cd000 (canonical MP key 007cda80): CSC precacheanimstatedef(aiType, animtree, name) =====
        // With com_sv_running set (a listen client) the builtin returns before reading its arguments: the server's
        // precacheanimstatedef (t6zm 00857060) owns BG_AnimStateDef_Precache and CG_Init skips BG_AnimStateDef_Load.
        // A client without a local server (BG_AnimStateDef_Precache into the client's definitions) is not ported.
        GscNatives.Register(0x007cda80, (GscBuiltinFunction)(instance =>
        {
            var dvars = instance.host?.Dvars ?? throw new GscTrapException(0x007cd000, "precacheanimstatedef has no client dvar owner");
            if (Dvars.Dvar_GetBool(dvars.Dvar_FindVar("sv_running"))) return;
            // No local server: BG_AnimStateDef_Precache into the client's own definitions (the remote client's content shell).
            // The animtree argument is an index of the client instance's user-0 trees; the shell's tree is found by name.
            int aiType = GscVm.Scr_GetInt(instance, 0);
            // The #animtree value is the tree's index (LoadAnimationTrees); the lookup tables are torn down after the load, so the
            // world kept each index's name.
            uint tree = unchecked((uint)GscVm.Scr_GetInt(instance, 1));
            uint defName = GscVm.Scr_GetConstString(instance, 2);
            var world = World(instance, 0x007cd000);
            string treeName = world.ClientAnimTreeName(tree)
                ?? throw new GscTrapException(0x007cd000, $"precacheanimstatedef: bad anim tree {tree}");
            world.Game.ClientPrecacheActorAnimStateDef(aiType, treeName,
                Encoding.Latin1.GetString(instance.sl.SL_ConvertToString(defName)));
        }));
    }

    static T6ClientScriptWorld World(GscInstance instance, uint address) =>
        (instance.host as T6ClientScriptHost)?.Runtime.World as T6ClientScriptWorld ??
        throw new GscTrapException(address, "GUMP builtin has no received client script world");
}

internal sealed partial class T6ClientScriptWorld
{
    internal void PreflightGumpCompletion()
    {
        if (engine.GumpCompletionCheck != null)
            throw new InvalidOperationException("Another client script world owns GUMP completion");
    }
    internal void BindGumpCompletion()
    {
        PreflightGumpCompletion();
        engine.GumpCompletionCheck = CheckGumpCompletion;
    }
    internal void UnbindGumpCompletion()
    {
        if (engine.GumpCompletionCheck == CheckGumpCompletion) engine.GumpCompletionCheck = null;
    }
    void SetGumpName(int slot, ReadOnlySpan<byte> name)
    {
        // Explicit managed address boundary: native accesses a four-pointer
        // array unchecked; an invalid script slot must not corrupt its neighbour.
        if ((uint)slot >= 4) throw new GscTrapException(0x007ccdf0, "GUMP requested-name index exceeds four-slot storage");
        var dvars = engine.Dvars ?? throw new GscTrapException(0x007ccdf0, "GUMP has no client dvar owner");
        uint dvar = dvars.FindVar(Encoding.Latin1.GetBytes("gump_name" + slot.ToString(CultureInfo.InvariantCulture)));
        if (dvar == 0) throw new GscTrapException(0x007ccdf0, "GUMP requested-name dvar is not registered");
        dvars.SetString(dvar, name);
    }

    internal void QueueGumpLoad(ReadOnlySpan<byte> name, int slot)
    {
        RequireGameplayPhase();
        int zero = name.IndexOf((byte)0);
        if (zero >= 0) name = name[..zero];
        if (name.IsEmpty) return;
        SetGumpName(slot, name);
        string command = "loadGump " + Encoding.Latin1.GetString(name) + " 0 " +
            unchecked((uint)slot).ToString(CultureInfo.InvariantCulture) + "\n";
        // ZM0052ba40 va: four1024-byte TLS buffers, terminating byte1023;
        // formatting overflow raises ERR_DROP before Cbuf_AddText.
        if (command.Length >= 0x400)
            throw new GscTrapException(0x0052ba95, "GUMP command exceeds the original1024-byte va buffer");
        engine.Cmd.Cbuf_AddText(0, Encoding.Latin1.GetBytes(command));
    }

    internal void FlushGump(int slot)
    {
        RequireGameplayPhase();
        SetGumpName(slot, []);
        (engine.RuntimeGump ?? throw new GscTrapException(0x0062ca90,
            "GUMP flush requires live database and placed DynEnt retirement ownership")).Flush(slot);
    }

    // ZM0056fdc0 Com_CheckSyncFrame: consume each auto-reset event BEFORE
    // checking script readiness; discarded events are not replayed later.
    // Both notifies carry integer1, independent of localClientNum0.
    internal void CheckGumpCompletion()
    {
        if (engine.RuntimeGump is not { } owner) return;
        if (owner.ConsumeLoaded() && Ready()) Notify("gump_loaded"u8);
        if (owner.ConsumeFlushed() && Ready()) Notify("gump_flushed"u8);
        bool Ready() => game.clientInst.gScrVarPub.timeArrayId != 0 &&
            game.clientInst.gScrVarPub.error_message == null;
        void Notify(ReadOnlySpan<byte> name)
        {
            GscVm.Scr_AddInt(game.clientInst, 1);
            GscVm.CScr_NotifyLevel(game.clientInst, 0, name);
        }
    }
}
