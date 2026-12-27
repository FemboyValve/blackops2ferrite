using System.Text;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

internal static class T6ClientGumpCommandTests
{
    // Runtime residency and native auto-reset events are explicitly external
    // seams here. The actual CSC wrappers, dvars, Cbuf and tokenizer execute.
    sealed class Boundary : IT6RuntimeGump
    {
        internal readonly List<(string Name, uint Slot, int Sync)> Loads = [];
        internal readonly List<int> Flushes = [];
        internal bool Loaded, Flushed;
        internal int LoadPolls, FlushPolls;
        public void Load(string name, uint slot, int sync) => Loads.Add((name, slot, sync));
        public void Flush(int slot) => Flushes.Add(slot);
        public bool ConsumeLoaded() { ++LoadPolls; bool b = Loaded; Loaded = false; return b; }
        public bool ConsumeFlushed() { ++FlushPolls; bool b = Flushed; Flushed = false; return b; }
    }

    [HudSuite("client-gump-commands")]
    static void Commands(T6HudRig rig)
    {
        var f = new T6ClientScriptEntityTests.Fixture(rig);
        var engine = rig.ClientEngine;
        var oldOwner = engine.RuntimeGump;
        var boundary = new Boundary();
        string Name(int slot) => Encoding.Latin1.GetString(engine.Dvars!.CurrentString(
            engine.Dvars.FindVar(Encoding.Latin1.GetBytes("gump_name" + slot))) ?? []).TrimEnd('\0');
        byte[][] saved = Enumerable.Range(0, 4).Select(slot => engine.Dvars!.CurrentString(
            engine.Dvars.FindVar(Encoding.Latin1.GetBytes("gump_name" + slot)))!.ToArray()).ToArray();
        try
        {
            engine.RuntimeGump = boundary;
            var priorHost = f.Instance.host;
            var priorCompletion = engine.GumpCompletionCheck;
            bool duplicateRejected = false;
            try { _ = new T6ClientScriptRuntime(f.Instance, rig.Game.ClientScriptEnvironment, f.World, _ => 0); }
            catch (InvalidOperationException e) { duplicateRejected = e.Message.Contains("Another client script world"); }
            rig.Check(duplicateRejected, "second runtime cannot take completion ownership");
            rig.Check(ReferenceEquals(f.Instance.host, priorHost), "duplicate rejection precedes VM host attachment");
            rig.Check(engine.GumpCompletionCheck == priorCompletion, "duplicate rejection preserves first completion owner");
            f.Fn(0x007cd870, "zm_transit_gump_town", 2);
            rig.CheckEqual(Name(2), "zm_transit_gump_town", "CSC publishes real requested-name dvar");
            rig.CheckEqual(boundary.Loads.Count, 0, "CSC queues command rather than directly loading a source zone");
            engine.Cmd.Cbuf_Execute(0, 0);
            rig.CheckEqual(boundary.Loads.Single(), ("zm_transit_gump_town", 2u, 0), "real Cbuf/tokenizer reaches CL_LoadGump with asynchronous request");
            foreach (var item in new[] { ("LoadGump area", 0u, 0), ("LoadGump area -3", 0u, -3),
                ("LoadGump area 1 -1", uint.MaxValue, 1), ("LoadGump area 0 3 ignored", 3u, 0),
                ("LoadGump area 12suffix 2", 2u, 12) })
            {
                engine.Cmd.Cbuf_ExecuteBuffer(0, 0, Encoding.Latin1.GetBytes(item.Item1));
                rig.CheckEqual(boundary.Loads.Last(), ("area", item.Item2, item.Item3), "CL_LoadGump preserves original argc/atoi/unsigned narrowing");
            }
            int count = boundary.Loads.Count;
            engine.Cmd.Cbuf_ExecuteBuffer(0, 0, "LoadGump"u8);
            f.Fn(0x007cd870, "", 99);
            rig.CheckEqual(boundary.Loads.Count, count, "empty load returns before slot validation or command queue");
            f.Fn(0x007cd9a0, 2);
            rig.CheckEqual(Name(2), "", "CSC flush clears requested dvar");
            rig.CheckEqual(boundary.Flushes.Single(), 2, "CSC flush calls live owner synchronously");
            bool overflow = false;
            try { f.World.QueueGumpLoad(Encoding.Latin1.GetBytes(new string('x', 1014)), 1); }
            catch (GscTrapException e) { overflow = e.Message.Contains("1024-byte"); }
            rig.Check(overflow, "original va overflow rejects after requested-name publication and before Cbuf");
            rig.Check(Name(1).StartsWith("xxxx"), "formatting failure preserves native dvar-before-format order");
            engine.Cmd.Cbuf_Execute(0, 0);
            rig.CheckEqual(boundary.Loads.Count, count, "overflowing format never reaches runtime load");
            engine.RuntimeGump = null;
            bool rejected = false;
            try { engine.Cmd.Cbuf_ExecuteBuffer(0, 0, "LoadGump real_area 0 0"u8); }
            catch (InvalidOperationException e) { rejected = e.Message.Contains("placed DynEnt"); }
            rig.Check(rejected, "absence of live publication rejects at actual command consumer");
            rig.CheckEqual(boundary.Loads.Count, count, "rejected command cannot publish resident data or completion");
            engine.RuntimeGump = boundary;
            f.Reset();
            uint timeArray = f.Instance.gScrVarPub.timeArrayId;
            try
            {
                f.Instance.gScrVarPub.timeArrayId = 0;
                boundary.Loaded = boundary.Flushed = true;
                rig.TaskFrame();
                rig.Check(!boundary.Loaded && !boundary.Flushed, "unready VM still consumes both auto-reset events");
                f.Instance.gScrVarPub.timeArrayId = timeArray;
                rig.TaskFrame();
                rig.CheckEqual(boundary.LoadPolls, 2, "discarded loaded event is not replayed when VM becomes ready");
                rig.CheckEqual(boundary.FlushPolls, 2, "discarded flushed event is not replayed when VM becomes ready");
                f.Instance.gScrVarPub.error_message = "error";
                boundary.Loaded = boundary.Flushed = true;
                rig.TaskFrame();
                rig.Check(!boundary.Loaded && !boundary.Flushed, "errored VM consumes both events without notifying");
            }
            finally { f.Instance.gScrVarPub.timeArrayId = timeArray; f.Instance.gScrVarPub.error_message = null; }
            var vm = f.Instance.gScrVmPub;
            var oldListener = vm.notifyListeners[0];
            var notifies = new List<(string Name, uint Owner, int Type, uint Value)>();
            try
            {
                vm.notifyListeners[0] = (owner, name) =>
                {
                    var value = f.Instance.vmValues[vm.top];
                    notifies.Add((Encoding.Latin1.GetString(f.Instance.sl.SL_ConvertToString(name)), owner, value.type, value.u));
                };
                int beforeTop = vm.top;
                boundary.Loaded = boundary.Flushed = true;
                rig.TaskFrame();
                rig.CheckEqual(notifies.Count, 2, "ready CLIENT VM receives both actual level notifications");
                rig.CheckEqual(notifies[0], ("gump_loaded", f.Instance.gScrVarPub.levelId, (int)VarType.VAR_INTEGER, 1u),
                    "loaded notification delivers integer1 to actual CLIENT level");
                rig.CheckEqual(notifies[1], ("gump_flushed", f.Instance.gScrVarPub.levelId, (int)VarType.VAR_INTEGER, 1u),
                    "flushed notification follows loaded and carries integer1");
                rig.CheckEqual(vm.top, beforeTop, "actual notify consumes its parameter stack");
                rig.TaskFrame();
                rig.CheckEqual(notifies.Count, 2, "ready VM never receives consumed events twice");
            }
            finally { vm.notifyListeners[0] = oldListener; }
            rig.Check(engine.GumpCompletionCheck != null, "client runtime owns common-frame completion binding");
        }
        finally
        {
            engine.RuntimeGump = oldOwner;
            for (int slot = 0; slot < 4; ++slot)
                engine.Dvars!.SetString(engine.Dvars.FindVar(Encoding.Latin1.GetBytes("gump_name" + slot)), saved[slot]);
            f.Dispose();
        }
        rig.Check(engine.GumpCompletionCheck == null, "one runtime retirement removes its own common-frame binding");
        var nextWorld = new T6ClientScriptWorld(rig.Game, engine, () => {}, () => new(0, 0, false, false), () => 0);
        using (var next = new T6ClientScriptRuntime(rig.Game.clientInst, rig.Game.ClientScriptEnvironment, nextWorld, _ => 0))
            rig.Check(engine.GumpCompletionCheck?.Target == nextWorld, "retired engine binds a fresh world's completion owner");
        rig.Check(engine.GumpCompletionCheck == null, "fresh runtime retirement clears only its new binding");
    }
}
