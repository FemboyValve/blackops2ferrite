using System.Text;
using T6.Content.FerriteUi;
using T6.Content.Hks;
using T6.Content.LuiCod;

internal static class SpectatingClientChecks
{
    internal static int Run(T6Client client)
    {
        using var scope = client.Enter();
        var engine = client.ClientEngine;
        var cg = engine.cgArray!;
        var memory = client.Host.Memory;
        uint vm = T6.Content.Lui.Lui.LUI_luaVM;
        uint top = Hks.L_top(vm), savedBase = memory.U32(vm + HL.lua_State.@base);
        int predicted = cg.predictedPlayerState.clientNum, team = cg.clientinfo[17].team;
        bool valid = cg.parseClientSnapshotValid;
        var rows = cg.parseClientSnapshot;
        int checks = 0;
        void Check(bool ok, string text) { if (!ok) throw new InvalidOperationException("Spectating client: " + text); ++checks; }
        HksObject Get(HksObject table, string key)
        {
            Hks.L_push(vm, table); Hks.hks_getfield(vm, -1, Encoding.ASCII.GetBytes(key));
            var value = Hks.getobj(Hks.L_top(vm) - 8); Hks.L_settop(vm, Hks.L_top(vm) - 16); return value;
        }
        string Text(HksObject value)
        {
            Hks.L_push(vm, value); uint p = Hks.hks_tolstring(vm, Hks.L_top(vm) - 8, out _);
            var result = Encoding.ASCII.GetString(memory.CString(p)); Hks.L_settop(vm, Hks.L_top(vm) - 8); return result;
        }
        HksObject Invoke()
        {
            Hks.L_settop(vm, top); memory.W32(vm + HL.lua_State.@base, top);
            Check(HksNatives.Call(0x009794c0, vm) == 1, "registered native returns one table");
            return Hks.getobj(Hks.L_top(vm) - 8);
        }
        try
        {
            cg.predictedPlayerState.clientNum = 17; cg.clientinfo[17].team = 9;
            cg.parseClientSnapshotValid = true;
            cg.parseClientSnapshot = [new() { clientIndex = 17, name = "^1Spectator"u8.ToArray(), clanAbbrev = "^2TAG"u8.ToArray() }];
            var table = Invoke();
            Check(Hks.hks_tonumber_obj(vm, Get(table, "clientNum")) == 17 &&
                Hks.hks_tonumber_obj(vm, Get(table, "playerClientNum")) == 17 &&
                Hks.hks_tonumber_obj(vm, Get(table, "teamID")) == 9,
                "complete source identity/team schema reads predicted client and retained bgs team");
            Check(Text(Get(table, "name")) == "Spectator" && Text(Get(table, "clanTag")) == "[TAG]",
                "real current snapshot name and bracketed clan are cleaned");
            cg.parseClientSnapshot = [];
            table = Invoke();
            Check(Text(Get(table, "name")) == "" && Text(Get(table, "clanTag")) == "",
                "missing parsed client never substitutes retained configstring name");
            cg.parseClientSnapshotValid = false;
            table = Invoke();
            Check(Text(Get(table, "name")) == "", "invalid client snapshot publishes original empty name");
            foreach (int slot in new[] { -1, 18 })
            {
                cg.predictedPlayerState.clientNum = slot; table = Invoke();
                Check(Get(table, "clientNum").t == Hks.HKS_TNIL && Get(table, "name").t == Hks.HKS_TNIL &&
                    Get(table, "clanTag").t == Hks.HKS_TNIL && Get(table, "teamID").t == Hks.HKS_TNIL &&
                    Get(table, "playerClientNum").t == Hks.HKS_TNIL, "unsigned source bounds return empty table");
            }
            Check(Encoding.ASCII.GetString(LuiCodFunctions.CleanSpectatingText("^1^2A^9B\0suffix"u8.ToArray(), 38)) == "AB",
                "source color removal respects terminator");
            Check(LuiCodFunctions.CleanSpectatingText(Encoding.ASCII.GetBytes(new string('x', 36) + "^1Z"), 38).Length == 37,
                "source truncates before cleaning and preserves trailing isolated caret");
            // CL's latest parsed snapshot can advance before CG hydrates its first
            // queued snapshot. Name/clan ownership must not follow that older PS.
            var initialCg = new LuiCodCgame();
            var initialCgs = new LuiCodCgs();
            var feed = new LuiCodCgameHudState(engine);
            var first = new LuiCodSnapshotMessage { serverTime = 100 };
            first.ps.clientNum = 17;
            first.clients.Add(new() { clientIndex = 17, team = 3,
                name = "Older"u8.ToArray(), clanAbbrev = "OLD"u8.ToArray() });
            var latest = new LuiCodSnapshotMessage { serverTime = 150 };
            latest.ps.clientNum = 17;
            latest.clients.Add(new() { clientIndex = 17, team = 9,
                name = "^2Latest"u8.ToArray(), clanAbbrev = "^1NEW"u8.ToArray() });
            feed.ReceiveSnapshot(first);
            feed.ReceiveSnapshot(latest);
            var hydrated = new LuiCodSnapshot();
            Check(feed.HydrateInitialSnapshot(hydrated, initialCg, initialCgs) &&
                hydrated.serverTime == 100 && initialCg.clientinfo[17].team == 3,
                "first cgame hydration preserves the oldest queued snapshot and its bgs team");
            initialCg.predictedPlayerState.clientNum = 17;
            engine.cgArray = initialCg;
            table = Invoke();
            Check(Text(Get(table, "name")) == "Latest" && Text(Get(table, "clanTag")) == "[NEW]" &&
                Hks.hks_tonumber_obj(vm, Get(table, "teamID")) == 3,
                "spectator lookup uses latest parsed names while retained cgame team belongs to initial snapshot");
            latest.clients[0].name[2] = (byte)'X';
            latest.clients[0].clanAbbrev[2] = (byte)'X';
            table = Invoke();
            Check(Text(Get(table, "name")) == "Latest" && Text(Get(table, "clanTag")) == "[NEW]",
                "parsed-client mirror owns name and clan bytes independently of transport reuse");
            engine.cgArray = cg;

        }
        finally
        {
            engine.cgArray = cg;
            Hks.L_settop(vm, top); memory.W32(vm + HL.lua_State.@base, savedBase);
            cg.predictedPlayerState.clientNum = predicted; cg.clientinfo[17].team = team;
            cg.parseClientSnapshotValid = valid; cg.parseClientSnapshot = rows;
        }
        return checks;
    }
}
