using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

internal static class T6ClientFieldProtocolTests
{
    [HudSuite("clientfield-protocol")]
    static void Admission(T6HudRig rig)
    {
        foreach (var row in T6ClientFieldProtocolOracle.Versions)
        {
            var state = new T6ClientFieldProtocol(0, row.Highest, true, false);
            var api = new T6ClientScriptFieldRegistry.ClientApi(() => state);
            rig.CheckEqual(api.ServerVersionAllowsRegistration(row.Version), row.Allowed,
                $"paired unsigned registration cap {row.Highest:x8}/{row.Version:x8}");
        }
        foreach (var row in T6ClientFieldProtocolOracle.Hashes)
        {
            var state = new T6ClientFieldProtocol(row.Server, 1, row.Active, row.Demo);
            var api = new T6ClientScriptFieldRegistry.ClientApi(() => state);
            bool mismatch = false;
            try { api.CompareHashToGameState(row.Client); }
            catch (GscTrapException e)
            {
                mismatch = true;
                rig.Check(e.Message.Contains("EXE_CLIENT_FIELD_MISMATCH", StringComparison.Ordinal),
                    "actual mismatch drop retains error identity");
            }
            rig.CheckEqual(mismatch, row.Mismatch, "paired hash, demo and UI-active admission");
        }

        var protocol = new T6ClientFieldProtocol(0, 2, false, false);
        var instance = new GscInstance(ScriptInstance.SCRIPTINSTANCE_CLIENT, rig.Game.sl);
        var fields = new T6ClientScriptFieldRegistry(instance, () => protocol).Fields;
        rig.Check(fields.RegisterClientFieldInternal(ClientFieldSet.World, "admission_v", 3, 1,
            ClientFieldType.Int, 0, 0, 0) is null, "future field omitted by admitted version cap");
        var first = fields.RegisterClientFieldInternal(ClientFieldSet.World, "admission_v", 1, 1,
            ClientFieldType.Int, 0, 0, 0);
        rig.Check(first is not null, "supported client field admitted");
        rig.Check(fields.RegisterClientFieldInternal(ClientFieldSet.World, "admission_v", 1, 1,
            ClientFieldType.Int, 0, 0, 0) is null, "equal field version cannot replace registration");
        var replacement = fields.RegisterClientFieldInternal(ClientFieldSet.World, "admission_v", 2, 2,
            ClientFieldType.Int, 0, 0, 0);
        rig.Check(ReferenceEquals(first, replacement) && replacement!.version == 2 && replacement.numBits == 2,
            "higher supported client version replaces same field");
        fields.FinalizeRegistration();
        protocol = new(fields.FieldHash, fields.HighestVersionUsed, true, false);
        var matching = new T6ClientScriptFieldRegistry(instance, () => protocol);
        matching.Fields.RegisterClientFieldInternal(ClientFieldSet.World, "admission_v", 2, 2,
            ClientFieldType.Int, 0, 0, 0);
        matching.FinalizeRegistration();
        rig.CheckEqual(matching.Fields.FieldHash, protocol.Hash, "actual finalized client registry matches received layout");
        var differing = new T6ClientScriptFieldRegistry(instance, () => protocol);
        differing.Fields.RegisterClientFieldInternal(ClientFieldSet.World, "admission_v", 2, 3,
            ClientFieldType.Int, 0, 0, 0);
        bool dropped = false;
        try { differing.FinalizeRegistration(); }
        catch (GscTrapException) { dropped = true; }
        rig.Check(dropped, "actual registry bit-layout mismatch terminates client admission");

        var transport = new LoopbackSnapshotTransport();
        var configstrings = new[] { "retained" };
        var received = new T6ClientFieldLayout(protocol.Hash, protocol.HighestVersion);
        transport.SendGamestate(0, configstrings, 7, 9, received);
        configstrings[0] = "server reused scratch";
        bool observedDuringCallback = false;
        T6ClientDelivery? delivery = null;
        delivery = new(new T6UserCmdBuilder(), 0, () => null)
        {
            AcceptSnapshot = _ => throw new InvalidOperationException("No snapshot expected in this receipt test."),
            OnGamestate = (strings, sequence) =>
            {
                observedDuringCallback = delivery!.ClientFieldLayout == received;
                rig.CheckEqual(strings[0], "retained", "game-state owns configstrings before deferred admission");
                rig.CheckEqual(sequence, 7, "game-state preserves reliable-command sequence");
            }
        };
        delivery.Deliver(transport);
        rig.Check(observedDuringCallback, "layout published before game-state callback can boot CSC");
        rig.CheckEqual(delivery.MessageAcknowledgment, 9, "layout receipt retains packet acknowledgment");
        rig.CheckEqual(delivery.ClientFieldLayout, (T6ClientFieldLayout?)received, "immutable layout retained after queue consumption");
        delivery.Reset();
        rig.Check(delivery.ClientFieldLayout is null, "disconnect/restart clears prior layout authority");
        // No packet has been admitted on this connection; it must never inherit
        // another client's authority or gain an all-versions registration cap.
        var missing = new T6ClientDelivery(new T6UserCmdBuilder(), 0, () => null)
        {
            AcceptSnapshot = _ => throw new InvalidOperationException("No snapshot expected.")
        };
        rig.Check(missing.ClientFieldLayout is null, "unadmitted game-state layout remains explicitly unavailable");
        Console.WriteLine($"clientfield protocol replay: 37 paired cases, SHA256 {T6ClientFieldProtocolOracle.Sha256}");
    }
}
