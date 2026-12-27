using System.Numerics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// hud suite "world-fog-server" (Z-15): the fog the server drives, end to end.
//   1. Census: every fog builtin call site in the loaded map's compiled scripts (.gsc server, .csc client), resolved as
//      the linkers resolve them; each one reached must have a registered transcription.
//   2. Round trip: setworldfogactivebank (t6mp 0084ed70) -> "r <bank>" -> CG_DeployServerCommand 'r' (t6mp 005e94a0:
//      refdef.worldFogMode); setvolfog / setexpfog (00851bb0 / 008519f0, Scr_SetFog 00851830, G_SetFog 005149c0) ->
//      CS_FOG -> CG_ConfigStringModified -> CG_ParseFog (0060f460) -> rg.clientFogs, with its transition time.
//   3. Oracle: Tests/LaneHOracle/world_fog_transition_oracle.py runs the shipped t6mp R_InitModifierVolumes 00728f10,
//      R_UpdateWorldFrameFog 00728570, R_UpdateFrameFog 00726810 (and R_SetFog / R_SwitchFog 0074b580 / 0074b760) over a
//      synthetic world and bank / snap / teleport sequence; T6ViewWorldFog and T6ClientFog must give the same GfxFog bits
//      every frame (volume and modifier blends, bank switches mid-blend, worldFogSnapTransition, the 1024-unit snap, the
//      scripted lerp and its index-0 switch).
// ============================================================================
internal static class T6WorldFogServerTests
{
    // Server: setexpfog, setvolfog, setworldfogactivebank, getfogsettings. Client (CScr): setworldfogactivebank,
    // getworldfogscriptid, setclientvolumetricfog, switchtoservervolumetricfog, switchtoclientvolumetricfog,
    // setservervolumetricfogdensity, getservervolumetricfogdensity. setvolfogforclient / setwaterfog are link names with no
    // builtin in either table (a call to them would not link).
    static bool IsFogBuiltin(string name) => name.Contains("fog", StringComparison.OrdinalIgnoreCase);

    [HudSuite("world-fog-server")]
    static void Run(T6HudRig rig)
    {
        Census(rig);
        RoundTrip(rig);
        Oracle(rig);
    }

    static void Census(T6HudRig rig)
    {
        // The client builtins register when the first client-script runtime is built; the census asks for them directly.
        typeof(T6ClientScriptRuntime).GetMethod("RegisterBuiltins", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, null);
        var database = rig.Game.Database;
        var sites = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        int unported = 0, serverScripts = 0, clientScripts = 0;
        foreach (XAssetEntry entry in database.AssetsOfType(XAssetType.ScriptParseTree))
        {
            bool client = entry.Name.EndsWith(".csc", StringComparison.OrdinalIgnoreCase);
            if (!client && !entry.Name.EndsWith(".gsc", StringComparison.OrdinalIgnoreCase)) continue;
            int length = database.Memory.I32(entry.Header + L.ScriptParseTree.len);
            uint buffer = database.Memory.U32(entry.Header + L.ScriptParseTree.buffer);
            if (buffer == 0 || length <= 0) continue;
            GscObj obj = GscObj.Parse(database.Memory.Span(buffer, length).ToArray());
            if (client) ++clientScripts; else ++serverScripts;
            var exports = obj.Exports.OrderBy(export => export.Address).ToArray();
            foreach (GscImport import in obj.Imports)
            {
                if (import.Namespace.Length != 0 || !IsFogBuiltin(import.Name)) continue;
                if (import.Kind is not (GscImportKind.FunctionReference or GscImportKind.FunctionCall or GscImportKind.MethodCall))
                    continue;
                string name = import.Name;
                int type = 0, min = 0, max = 0;
                bool method = import.Kind == GscImportKind.MethodCall;
                uint handler = client
                    ? method ? GscBuiltins.CScr_GetMethod(ref name, ref type, ref min, ref max) : GscBuiltins.CScr_GetFunction(ref name, ref type, ref min, ref max)
                    : method ? GscBuiltins.Scr_GetMethod(ref name, ref type, ref min, ref max) : GscBuiltins.Scr_GetFunction(ref name, ref type, ref min, ref max);
                bool ported = handler != 0 && GscNatives.IsRegistered(handler, method);
                string key = $"{(client ? "csc" : "gsc")} {(method ? "M" : "F")} {import.Name} {handler:x8} {(import.IsDevCall ? "dev" : ported ? "ported" : "MISSING")}";
                if (!sites.TryGetValue(key, out var users)) sites[key] = users = [];
                foreach (uint address in import.Addresses)
                    users.Add(entry.Name + ":" + (exports.LastOrDefault(export => export.Address <= address).Name ?? "?"));
                if (!import.IsDevCall && !ported) ++unported;
            }
        }
        foreach (var (key, users) in sites)
            Console.WriteLine($"fog census: {key} sites={users.Count}: {string.Join(' ', users)}");
        Console.WriteLine($"fog census: {serverScripts} server scripts, {clientScripts} client scripts scanned");
        rig.Check(unported == 0, $"every fog builtin the loaded scripts call is transcribed ({unported} unported call imports)");

        // The loaded maps' fog volumes by bank mask (refdef.worldFogMode selects them; R_UpdateWorldFrameFog tests control & bank).
        foreach (var world in database.AssetsOfType(XAssetType.GfxWorld))
        {
            var map = T6ViewWorldFog.Capture(database.Memory, world.Header);
            var banks = Enumerable.Range(0, map.VolumeCount).GroupBy(i => map.VolumeAt(i).Control & 0xff)
                .OrderBy(group => group.Key).Select(group => $"0x{group.Key:x2}x{group.Count()}");
            Console.WriteLine($"fog census: {world.Name}: {map.VolumeCount} fog volumes, banks {string.Join(' ', banks)}; {map.ModifierVolumeCount} modifier volumes");
        }
    }

    static void RoundTrip(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        var transport = new LoopbackSnapshotTransport();
        g.Transport = transport;
        g.BG_InitClientFields();
        g.BG_FinalizeClientFieldRegistration();
        const int Slot = 9;
        rig.ConnectPlayer(Slot, 1);
        g.G_UpdateObjectiveToClients();
        g.G_UpdateHudElemsToClients();
        g.G_PopulateMatchState();
        g.SV_SendClientGameState(Slot);
        g.svs_clients[Slot].state = 5;
        g.svs_time = 100;
        g.SV_SendClientMessages();

        LuiCodEngine engine = rig.ClientEngine;
        var hud = new LuiCodCgameHudState(engine);
        var snapshot = new LuiCodSnapshot();
        var cg = new LuiCodCgame();
        var cgs = new LuiCodCgs();
        var (oldCg, oldCgs) = (engine.cgArray, engine.cgsArray);
        engine.cgArray = cg;
        engine.cgsArray = cgs;
        try
        {
            void Pump()
            {
                while (transport.TryReceive(Slot, out LoopbackSnapshotTransport.Message? message))
                    switch (message)
                    {
                        case LoopbackSnapshotTransport.Gamestate gs: hud.ReceiveGamestate(gs.Configstrings, gs.ServerCommandSequence); break;
                        case LoopbackSnapshotTransport.ServerCommand c: hud.ReceiveServerCommand(c.Text); break;
                        case LoopbackSnapshotTransport.Snapshot sn: hud.ReceiveSnapshot(CgameSnapshotFeed.Parse(sn.Value)); break;
                    }
            }
            Pump();
            rig.Check(hud.GetSnapshot(snapshot, cg, cgs), "the first snapshot arrives");
            rig.CheckEqual(cg.refdefWorldFogMode, (ushort)1, "the cgame starts on bank 1 (R_InitModifierVolumes' worldFogMode)");

            // setworldfogactivebank(2) on the player: the reliable "r 2".
            g.svs_clients[Slot].reliableCommands.Clear();
            rig.CheckResult(rig.CallMethod(0x0084ed70, new T6HudRig.EntityArg(Slot), 2), "none", "setworldfogactivebank(2)");
            rig.CheckEqual(string.Join("|", g.svs_clients[Slot].reliableCommands), "r 2", "the server queues r <bank> for the player");
            rig.CheckResult(rig.CallMethod(0x0084ed70, new T6HudRig.EntityArg(21), 2),
                "error:setworldfogactivebank() called on an invalid client entity.\n", "setworldfogactivebank on a non-client is a script error");
            rig.CheckEqual(string.Join("|", g.svs_clients[Slot].reliableCommands), "r 2", "the failed call sends nothing");
            // setvolfog(start, halfwayDist, halfwayHeight, baseHeight, r, g, b, transition seconds): CS_FOG.
            rig.CheckResult(rig.CallFn(0x00851bb0, 100f, 200f, 50f, 10f, 0.5f, 0.25f, 1f, 3f), "none", "setvolfog with 8 parameters");
            const string VolFog = "100 0.005 0.02 10 0.5 0.25 1 3000 1 0.5 0.5 0.5 1 0 0 0 0 1";
            rig.CheckEqual(g.SV_GetConfigstring(0xa), VolFog, "setvolfog's fog string (Scr_SetFog: %g x7, %.0f ms, %g x10)");
            g.svs_time += 1000;
            g.SV_SendClientMessages();
            Pump();
            rig.Check(hud.GetSnapshot(snapshot, cg, cgs), "the next snapshot arrives");
            rig.CheckEqual(cg.refdefWorldFogMode, (ushort)2, "CG_DeployServerCommand 'r' sets refdef.worldFogMode to the bank");
            rig.CheckEqual(engine.gameState.GetString(0xa), VolFog, "the client receives CS_FOG");
            float[] game = cg.Fog.GetSettings();
            float[] expected = [100f, 1f / 0.005f, 10f, 1f / 0.02f, 0.5f, 0.25f, 1f, 1f, 0.5f, 0.5f, 0.5f, 1f, 0f, 0f, 0f, 0f, 1f];
            rig.Check(game.Select(BitConverter.SingleToUInt32Bits).SequenceEqual(expected.Select(BitConverter.SingleToUInt32Bits)),
                $"CG_ParseFog stores the game fog (R_GetFogSettings: {string.Join(' ', game)})");
            // The transition: R_SwitchFog(1, cg.time, 3000) from a zero-density current fog snaps (duration 0); a second
            // fog then blends from the first over its own time.
            int start = cg.time;
            var first = cg.Fog.Update(start);
            rig.Check(first.Density == 0.005f && first.Start == 0 && first.Finish == 0,
                "the first scripted fog snaps (the current fog had no density)");
            rig.CheckResult(rig.CallFn(0x008519f0, 10f, 400f, 1f, 0.5f, 0f, 2f), "none", "setexpfog(10, 400, 1, .5, 0, 2)");
            const string ExpFog = "10 0.0025 0 0 1 0.5 0 2000 1 0.5 0.5 0.5 1 0 0 0 0 1";
            rig.CheckEqual(g.SV_GetConfigstring(0xa), ExpFog, "setexpfog's fog string");
            g.svs_time += 1000;
            g.SV_SendClientMessages();
            Pump();
            rig.Check(hud.GetSnapshot(snapshot, cg, cgs), "the snapshot after setexpfog arrives");
            int switched = cg.time;
            var half = cg.Fog.Update(switched + 1000);
            var done = cg.Fog.Update(switched + 2000);
            rig.Check(half.FogStart == 55f && done.FogStart == 10f && done.Density == 0.0025f,
                $"setexpfog's 2 s transition lerps linearly from the current fog (fogStart {half.FogStart} at 1 s, {done.FogStart} at 2 s)");
            // A bank change in the world fog: the same refdef owner selects the volumes of the new bank (oracle below).
            g.svs_clients[Slot].reliableCommands.Clear();
            rig.CallMethod(0x0084ed70, new T6HudRig.EntityArg(Slot), 0x1ff);
            rig.CheckEqual(string.Join("|", g.svs_clients[Slot].reliableCommands), "r 511", "the bank is sent as %i");
            g.svs_time += 1000;
            g.SV_SendClientMessages();
            Pump();
            hud.GetSnapshot(snapshot, cg, cgs);
            rig.CheckEqual(cg.refdefWorldFogMode, (ushort)0x1ff, "the client stores the 16-bit bank");
        }
        finally
        {
            engine.cgArray = oldCg;
            engine.cgsArray = oldCgs;
        }
    }

    static uint[] Bits(in T6ClientFog.Settings s) =>
    [
        unchecked((uint)s.Start), unchecked((uint)s.Finish),
        F(s.Color.X), F(s.Color.Y), F(s.Color.Z), F(s.Color.W), F(s.FogStart), F(s.Density), F(s.HeightDensity), F(s.BaseHeight),
        F(s.SunColor.X), F(s.SunColor.Y), F(s.SunColor.Z), F(s.SunColor.W), F(s.SunDirection.X), F(s.SunDirection.Y), F(s.SunDirection.Z),
        F(s.SunStartAngle), F(s.SunEndAngle), F(s.MaxDensity),
    ];

    static uint F(float value) => BitConverter.SingleToUInt32Bits(value);
    static float B(JsonElement e) => BitConverter.UInt32BitsToSingle(e.GetUInt32());
    static Vector3 V3(JsonElement e) => new(B(e[0]), B(e[1]), B(e[2]));
    static Vector4 V4(JsonElement e) => new(B(e[0]), B(e[1]), B(e[2]), B(e[3]));

    static T6ViewWorldFog.Fog Fog(JsonElement e)
    {
        float[] f = [.. e.EnumerateArray().Select(B)];
        return new(f[0], f[1], f[2], f[3], f[4], f[5], f[6], f[7], new(f[8], f[9], f[10]), f[11], new(f[12], f[13], f[14]), f[15]);
    }

    static void Oracle(T6HudRig rig)
    {
        string? file = null;
        // The test binary's directory or the working directory (a private build runs from the project directory).
        foreach (string start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
            for (string? d = start; d != null && file == null; d = Path.GetDirectoryName(d))
            {
                string p = Path.Combine(d, "Tests", "LaneHOracle", "Data", "world_fog_transition_client.json");
                if (File.Exists(p)) file = p;
            }
        using var data = JsonDocument.Parse(File.ReadAllText(file ?? throw new FileNotFoundException("world_fog_transition_client.json")));
        var root = data.RootElement;
        var fog = new T6ViewWorldFog(Fog(root.GetProperty("initFog")), B(root.GetProperty("initTransition")),
            [.. root.GetProperty("volumes").EnumerateArray().Select(v =>
                new T6ViewWorldFog.Volume(v.GetProperty("control").GetUInt32(), B(v.GetProperty("transition")), Fog(v.GetProperty("fog"))))],
            [.. root.GetProperty("volumePlanes").EnumerateArray().Select(V4)],
            [.. root.GetProperty("modifiers").EnumerateArray().Select(m => new T6ViewWorldFog.ModifierVolume(m.GetProperty("control").GetUInt32(),
                B(m.GetProperty("transition")), B(m.GetProperty("depth")), B(m.GetProperty("height")), V4(m.GetProperty("color"))))],
            [.. root.GetProperty("modifierPlanes").EnumerateArray().Select(V4)]);
        fog.Initialize(V3(root.GetProperty("initOrigin")));
        int frame = 0, matched = 0;
        foreach (var f in root.GetProperty("frames").EnumerateArray())
        {
            if (f.GetProperty("snap").GetInt32() != 0) fog.SnapTransition();
            var settings = fog.UpdateSettings(V3(f.GetProperty("view")), f.GetProperty("time").GetInt32(),
                (ushort)f.GetProperty("bank").GetInt32(), f.GetProperty("teleported").GetInt32() != 0);
            uint[] expected = [.. f.GetProperty("fog").EnumerateArray().Select(x => x.GetUInt32())];
            uint[] actual = Bits(settings);
            bool same = actual.SequenceEqual(expected) && fog.CurrentVolume == f.GetProperty("volume").GetInt32() &&
                fog.CurrentModifierVolume == f.GetProperty("modifier").GetInt32();
            if (same) ++matched;
            else
                rig.Check(false, $"world fog frame {frame} (t={f.GetProperty("time").GetInt32()} bank={f.GetProperty("bank").GetInt32()}): " +
                    $"volume {fog.CurrentVolume}/{f.GetProperty("volume").GetInt32()} modifier {fog.CurrentModifierVolume}/{f.GetProperty("modifier").GetInt32()} " +
                    $"port {string.Join(' ', actual.Select(b => b.ToString("x8")))} retail {string.Join(' ', expected.Select(b => b.ToString("x8")))}");
            ++frame;
        }
        rig.Check(frame > 0 && matched == frame,
            $"T6ViewWorldFog = retail R_UpdateWorldFrameFog + R_UpdateFrameFog bit for bit ({matched}/{frame} frames: bank switches, snap transition, modifiers, 1024-unit snap, teleport)");

        var client = new T6ClientFog();
        int events = 0, clientMatched = 0;
        foreach (var e in root.GetProperty("client").EnumerateArray())
        {
            if (e.TryGetProperty("frame", out var at))
            {
                ++events;
                uint[] expected = [.. e.GetProperty("fog").EnumerateArray().Select(x => x.GetUInt32())];
                uint[] actual = Bits(client.Update(at.GetInt32()));
                if (actual.SequenceEqual(expected)) ++clientMatched;
                else
                    rig.Check(false, $"scripted fog frame t={at.GetInt32()}: port {string.Join(' ', actual.Select(b => b.ToString("x8")))} " +
                        $"retail {string.Join(' ', expected.Select(b => b.ToString("x8")))}");
            }
            else
                client.Parse(Encoding.ASCII.GetBytes(e.GetProperty("fog").GetString()!), e.GetProperty("time").GetInt32());
        }
        rig.Check(events > 0 && clientMatched == events,
            $"T6ClientFog = retail R_SetFog / R_SwitchFog / R_UpdateFrameFog's scripted lerp bit for bit ({clientMatched}/{events} frames)");
    }
}
