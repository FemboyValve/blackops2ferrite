using T6.Content.LuiCod;
using T6.Content.Loader;
namespace T6.Game;
internal sealed partial class T6ServerGame
{
    // Unchanged original CPU fixtures: implementation-actor/oracle.json.
    // Explicit x87 precision53/nearest-even domain; fixture data is not gameplay.
    [HudSuite("zombies-actor-scoring")]
    static void ZombiesActorScoringRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.TestInitializeSentientPool(); game.G_InitActors();
        float F(uint v) => BitConverter.Int32BitsToSingle(unchecked((int)v));
        var curves = new (uint Near, uint NearAccuracy, uint Far, uint FarAccuracy, uint Distance, ulong Expected)[]
        {
            (1145569280u, 1056964608u, 1157234688u, 1036831949u, 0u, 4612811918334230528ul),
            (1145569280u, 1056964608u, 1157234688u, 1036831949u, 1145569280u, 4612811918334230528ul),
            (1145569280u, 1056964608u, 1157234688u, 1036831949u, 1145569281u, 4612811917998686208ul),
            (1145569280u, 1056964608u, 1157234688u, 1036831949u, 1151090688u, 4610560118386327552ul),
            (1145569280u, 1056964608u, 1157234688u, 1036831949u, 1157234688u, 4602678819239755776ul),
            (1145569280u, 1056964608u, 1157234688u, 1036831949u, 2139095040u, 4602678819239755776ul),
            (1145569280u, 1056964608u, 1157234688u, 1036831949u, 2143289344u, 9221120237041090560ul),
            (1145569280u, 1036831949u, 1157234688u, 1056964608u, 0u, 4602678819239755776ul),
            (1145569280u, 1036831949u, 1157234688u, 1056964608u, 1145569280u, 4602678819239755776ul),
            (1145569280u, 1036831949u, 1157234688u, 1056964608u, 1145569281u, 4602678820246388736ul),
            (1145569280u, 1036831949u, 1157234688u, 1056964608u, 1151090688u, 4608308318706860032ul),
            (1145569280u, 1036831949u, 1157234688u, 1056964608u, 1157234688u, 4612811918334230528ul),
            (1145569280u, 1036831949u, 1157234688u, 1056964608u, 2139095040u, 4612811918334230528ul),
            (1145569280u, 1036831949u, 1157234688u, 1056964608u, 2143289344u, 9221120237041090560ul),
            (1145569280u, 1036831949u, 1145569280u, 1045220557u, 0u, 4602678819239755776ul),
            (1145569280u, 1036831949u, 1145569280u, 1045220557u, 1145569280u, 4602678819239755776ul),
            (1145569280u, 1036831949u, 1145569280u, 1045220557u, 1145569281u, 4607182418867126272ul),
            (1145569280u, 1036831949u, 1145569280u, 1045220557u, 1151090688u, 4607182418867126272ul),
            (1145569280u, 1036831949u, 1145569280u, 1045220557u, 1157234688u, 4607182418867126272ul),
            (1145569280u, 1036831949u, 1145569280u, 1045220557u, 2139095040u, 4607182418867126272ul),
            (1145569280u, 1036831949u, 1145569280u, 1045220557u, 2143289344u, 9221120237041090560ul),
            (1145569280u, 1045220557u, 1157234688u, 1045220557u, 0u, 4607182418867126272ul),
            (1145569280u, 1045220557u, 1157234688u, 1045220557u, 1145569280u, 4607182418867126272ul),
            (1145569280u, 1045220557u, 1157234688u, 1045220557u, 1145569281u, 4607182418867126272ul),
            (1145569280u, 1045220557u, 1157234688u, 1045220557u, 1151090688u, 4607182418867126272ul),
            (1145569280u, 1045220557u, 1157234688u, 1045220557u, 1157234688u, 4607182418867126272ul),
            (1145569280u, 1045220557u, 1157234688u, 1045220557u, 2139095040u, 4607182418867126272ul),
            (1145569280u, 1045220557u, 1157234688u, 1045220557u, 2143289344u, 4607182418867126272ul),
        };
        foreach (var c in curves)
        {
            double actual = Sentient_ScarinessCurve(F(c.Distance), F(c.Near), F(c.NearAccuracy), F(c.Far), F(c.FarAccuracy));
            double expected = BitConverter.Int64BitsToDouble(unchecked((long)c.Expected));
            rig.Check(double.IsNaN(expected) ? double.IsNaN(actual) : BitConverter.DoubleToInt64Bits(actual) == unchecked((long)c.Expected),
                "original scariness retains near/far/equal/unordered predicates and final x87 multiply");
        }
        string[] names = ["ai_playerNearRange", "ai_playerNearAccuracy", "ai_playerFarRange", "ai_playerFarAccuracy"];
        float[] defaults = [800f, .5f, 2000f, .1f];
        for (int i = 0; i < names.Length; ++i)
            if (game.Dvar(names[i]) == null) game.Dvars.Dvar_RegisterFloat(System.Text.Encoding.UTF8.GetBytes(names[i]), defaults[i], 0f, float.MaxValue, 0, "");
        float[] saved = names.Select(game.DvarFloat).ToArray();
        var intervalDvar = game.Dvar("ai_threatUpdateInterval") ?? game.Dvars.Dvar_RegisterInt("ai_threatUpdateInterval"u8, 500, int.MinValue, int.MaxValue, 0, "");
        var maxDvar = game.Dvar("ai_maxAttackerCount") ?? game.Dvars.Dvar_RegisterInt("ai_maxAttackerCount"u8, 2, 0, int.MaxValue, 0, "");
        int oldInterval = game.DvarInt("ai_threatUpdateInterval"), oldMaximum = game.DvarInt("ai_maxAttackerCount");
        try
        {
            for (int i = 0; i < names.Length; ++i) game.Dvars.Dvar_SetFloatFromSource(game.Dvar(names[i])!, defaults[i], DvarSetSource.Internal);
            game.Dvars.Dvar_SetIntFromSource(maxDvar, 2, DvarSetSource.Internal);
            uint entity = game.G_Spawn(), other = game.G_Spawn();
            uint actor = game.Actor_Alloc(), own = game.Sentient_Alloc(entity), enemy = game.Sentient_Alloc(other);
            game.mem.U32(actor + 4) = entity; game.mem.U32(actor + 8) = own;
            game.mem.I32(actor + 0xc) = 2;
            game.mem.U32(other + GE.client) = T6GameMemory.Client(0);
            game.mem.I32(other + GE.maxHealth) = 100;
            game.mem.U8(own + 0x70) = game.mem.U8(enemy + 0x70) = 1;
            uint info = game.Actor_SentientInfo(actor, enemy);
            var cadence = new (int Old, int Now, int Interval, bool Fault, int After)[]
            {
                (0, 0, 500, false, 500),
                (500, 10000, 500, false, 10500),
                (-501, -1, 500, false, 499),
                (2147483600, 10, 500, false, 304),
                (-2147483648, 0, 1, false, 1),
                (-5, -1, 2, false, 1),
                (0, 0, 0, true, 0),
                (1, 0, 0, false, 1),
                (-2147483648, 0, -1, false, 2147483647),
            };
            foreach (var c in cadence)
            {
                if (c.Interval < 0) continue; // outside the real registered dvar domain; original CPU receipt only
                game.mem.I32(actor + 0xa68) = c.Old; game.level_time = c.Now;
                game.Dvars.Dvar_SetIntFromSource(intervalDvar, c.Interval, DvarSetSource.Internal);
                bool fault = false;
                try { game.Actor_ScheduleThreatUpdate(actor); }
                catch (DivideByZeroException) { fault = true; }
                catch (OverflowException) { fault = true; }
                rig.CheckEqual(fault, c.Fault, "original IDIV cadence faults are retained");
                rig.CheckEqual(game.mem.I32(actor + 0xa68), c.After, "original cadence wrapping and partial-store order");
            }
            var scores = new (uint Distance, bool Current, bool Seen, int Age, int Health, bool Cover, int Expected)[]
            {
                (0u, false, true, 0, 100, false, 5700),
                (0u, false, false, 10001, 100, false, 4700),
                (0u, false, false, 9999, 100, true, 5200),
                (0u, true, true, 0, 79, false, 6850),
                (0u, true, false, 9999, 100, false, 5300),
                (0u, true, false, 10000, 100, false, 5100),
                (1132462080u, false, true, 0, 100, false, 4728),
                (1132462080u, false, false, 10001, 100, false, 3728),
                (1132462080u, false, false, 9999, 100, true, 4228),
                (1132462080u, true, true, 0, 79, false, 5878),
                (1132462080u, true, false, 9999, 100, false, 4328),
                (1132462080u, true, false, 10000, 100, false, 4128),
                (1132462081u, false, true, 0, 100, false, 4728),
                (1132462081u, false, false, 10001, 100, false, 3728),
                (1132462081u, false, false, 9999, 100, true, 1228),
                (1132462081u, true, true, 0, 79, false, 5878),
                (1132462081u, true, false, 9999, 100, false, 4328),
                (1132462081u, true, false, 10000, 100, false, 4128),
                (1145569280u, false, true, 0, 100, false, 3012),
                (1145569280u, false, false, 10001, 100, false, 2012),
                (1145569280u, false, false, 9999, 100, true, -488),
                (1145569280u, true, true, 0, 79, false, 4162),
                (1145569280u, true, false, 9999, 100, false, 2612),
                (1145569280u, true, false, 10000, 100, false, 2412),
                (1148846080u, false, true, 0, 100, false, 2500),
                (1148846080u, false, false, 10001, 100, false, 1500),
                (1148846080u, false, false, 9999, 100, true, -1000),
                (1148846080u, true, true, 0, 79, false, 3650),
                (1148846080u, true, false, 9999, 100, false, 2100),
                (1148846080u, true, false, 10000, 100, false, 1900),
                (1159475200u, false, true, 0, 100, false, 700),
                (1159475200u, false, false, 10001, 100, false, -300),
                (1159475200u, false, false, 9999, 100, true, -2800),
                (1159475200u, true, true, 0, 79, false, 1850),
                (1159475200u, true, false, 9999, 100, false, 300),
                (1159475200u, true, false, 10000, 100, false, 100),
                (1159479296u, false, true, 0, 100, false, 700),
                (1159479296u, false, false, 10001, 100, false, -300),
                (1159479296u, false, false, 9999, 100, true, -2800),
                (1159479296u, true, true, 0, 79, false, 1850),
                (1159479296u, true, false, 9999, 100, false, 300),
                (1159479296u, true, false, 10000, 100, false, 100),
                (1161527296u, false, true, 0, 100, false, 700),
                (1161527296u, false, false, 10001, 100, false, -300),
                (1161527296u, false, false, 9999, 100, true, -2800),
                (1161527296u, true, true, 0, 79, false, 1850),
                (1161527296u, true, false, 9999, 100, false, 300),
                (1161527296u, true, false, 10000, 100, false, 100),
                (2143289344u, false, true, 0, 100, false, -2147483448),
                (2143289344u, false, false, 10001, 100, false, 2147483348),
                (2143289344u, false, false, 9999, 100, true, 2147483348),
                (2143289344u, true, true, 0, 79, false, -2147482298),
                (2143289344u, true, false, 9999, 100, false, 2147483448),
                (2143289344u, true, false, 10000, 100, false, -2147483548),
            };
            foreach (var c in scores)
            {
                game.level_time = 20000;
                game.mem.U8(info) = (byte)(c.Seen ? 1 : 0); game.mem.I32(info + 0x10) = 20000 - c.Age;
                game.mem.I32(enemy + 0x30) = 2; game.mem.I32(other + GE.health) = c.Health;
                game.mem.U8(actor + 0x9c4) = (byte)(c.Cover ? 1 : 0);
                game.EntHandle_SetEnt(own + 0x3c, c.Current ? other : 0);
                rig.CheckEqual(game.Actor_GetEnemyThreat(actor, enemy, F(c.Distance)), c.Expected,
                    "whole original scorer with real handles, Dvars, memory and cached-null nearest-node provenance");
            }
            game.EntHandle_SetEnt(own + 0x3c, 0);
            game.mem.U8(info) = 1; game.mem.I32(other + GE.health) = 100;
            game.mem.U8(actor + 0x9c4) = 0;
            game.mem.I32(own + 0x10) = 2; game.mem.I32(enemy + 0x10) = 1;
            uint cell = ThreatBiasAddress + 0x20 + (1 * 16 + 2) * 4;
            game.mem.I32(cell) = 123; game.mem.I32(ThreatBiasAddress + 0x20 + (2 * 16 + 1) * 4) = 456;
            rig.CheckEqual(game.Actor_GetEnemyThreat(actor, enemy, 3000f), 823, "actual scorer consumes asymmetric candidate-row bias");
            game.mem.I32(cell) = int.MinValue;
            byte[] before = game.mem.Bytes(actor, ActorSize).ToArray();
            rig.CheckEqual(game.Actor_GetEnemyThreat(actor, enemy, 3000f), int.MinValue, "ignore sentinel rejects before scoring consumers");
            rig.Check(game.mem.Bytes(actor, ActorSize).SequenceEqual(before), "rejected scoring leaves actor ownership unchanged");
            game.mem.I32(own + 0x10) = game.mem.I32(enemy + 0x10) = 0;
            game.ZombiesThreatCoverComposition(rig, actor, own, enemy, entity, other, info);
            game.mem.U8(own + 0x70) = 0; game.mem.U32(own + 0x64) = 0;
            game.mem.U32(own + 0x6c) = 0;
            before = game.mem.Bytes(actor, ActorSize).ToArray();
            int savedNodeCount = game.PathNodesInUse;
            try
            {
                game.PathNodesInUse = game.Database.Memory.I32(game.GameWorldMpPath() + (uint)L.PathData.nodeCount);
                _ = game.Actor_GetEnemyThreat(actor, enemy, 1000f);
                uint refreshed = game.mem.U32(own + 0x6c);
                if (refreshed != 0) game.Actor_ValidateThreatNode(refreshed);
                rig.Check(game.mem.U8(own + 0x70) == 1 &&
                    game.mem.Bytes(actor, ActorSize).SequenceEqual(before),
                    "scoring consumes actual map nearest refresh without mutating actor ownership");
            }
            finally { game.PathNodesInUse = savedNodeCount; }
            game.mem.Bytes(ThreatBiasAddress, 0x424).Fill(0x77);
            game.G_InitSentients();
            rig.Check(game.mem.Bytes(ThreatBiasAddress, 0x420).IndexOfAnyExcept((byte)0) == -1,
                "actual sentient initialization clears all sixteen names and all256 signed biases");
            rig.CheckEqual(game.mem.I32(ThreatBiasAddress + 0x420), 1, "actual initialization reserves group0");
        }
        finally
        {
            for (int i = 0; i < names.Length; ++i) game.Dvars.Dvar_SetFloatFromSource(game.Dvar(names[i])!, saved[i], DvarSetSource.Internal);
            game.Dvars.Dvar_SetIntFromSource(intervalDvar, oldInterval, DvarSetSource.Internal);
            game.Dvars.Dvar_SetIntFromSource(maxDvar, oldMaximum, DvarSetSource.Internal);
        }
    }

    void ZombiesThreatCoverComposition(T6HudRig rig, uint actor, uint own, uint enemy, uint entity, uint other, uint info)
    {
        // Controlled fixture edits to the actual map's node/cache owners, restored
        // explicitly (rig isolation snapshots game memory, not the source zone).
        var zone = Database.Memory;
        int savedCount = PathNodesInUse;
        int authoredCount = zone.I32(GameWorldMpPath() + (uint)L.PathData.nodeCount);
        uint nodes = PathNodes, next = nodes + (uint)L.pathnode_t.Size;
        if (authoredCount < 2) throw new InvalidOperationException("scoring fixture requires a real authored map with two nodes");
        uint cache = zone.U32(GameWorldMpPath() + (uint)L.PathData.pathVis);
        if (cache == 0) throw new InvalidOperationException("scoring fixture requires an authored map visibility cache");
        byte[] savedNodes = zone.Span(nodes, L.pathnode_t.Size * 2).ToArray();
        byte savedCache = zone.U8(cache);
        try
        {
            PathNodesInUse = authoredCount; // standard path-owner fixture binding; the HUD rig omits map entity spawn
            zone.Span(nodes, L.pathnode_t.Size * 2).Clear();
            zone.W32(next + 0x18, unchecked((uint)BitConverter.SingleToInt32Bits(1000f)));
            WriteVec(entity + GE.r_currentOrigin, [0f, 0f, 0f]); WriteVec(other + GE.r_currentOrigin, [1000f, 0f, 0f]);
            WriteVec(enemy + 0x74, [1000f, 0f, 0f]);
            mem.U32(own + 0x64) = nodes; mem.U32(own + 0x6c) = nodes; mem.U32(enemy + 0x6c) = next;
            mem.U8(own + 0x70) = mem.U8(enemy + 0x70) = 1; mem.U8(info) = 1;
            var cases = new (bool Visible, int Type, uint X, uint Y, int Safe, int Score)[]
            {
                (false, 0, 0u, 0u, 1, 2500),
                (false, 2, 1065353216u, 0u, 1, 2500),
                (true, 0, 1065353216u, 0u, 0, 3500),
                (true, 2, 1065353216u, 0u, 1, 2500),
                (true, 2, 3212836864u, 0u, 0, 3500),
                (true, 2, 1056964608u, 0u, 0, 3500),
                (true, 2, 2143289344u, 0u, 0, 3500),
            };
            foreach (var c in cases)
            {
                zone.Span(cache, 1)[0] = (byte)((savedCache & ~2) | (c.Visible ? 2 : 0));
                zone.W32(nodes, unchecked((uint)c.Type));
                zone.W32(nodes + 0x28, c.X);
                zone.W32(nodes + 0x2c, c.Y);
                rig.CheckEqual(Actor_ThreatNodeSafeFrom(nodes, next), c.Safe != 0, "unchanged original safe-from cache and cover-facing owner");
                rig.CheckEqual(Actor_GetEnemyThreat(actor, enemy, 1000f), c.Score,
                    "whole scorer consumes actual node-array/visibility-cache owners for visible, nonvisible and unordered facing fixtures");
            }
        }
        finally { savedNodes.CopyTo(zone.Span(nodes, savedNodes.Length)); zone.Span(cache, 1)[0] = savedCache; PathNodesInUse = savedCount; }
    }
}
