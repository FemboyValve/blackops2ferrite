using System.IO.Compression;
using System.Numerics;
using System.Reflection;
using System.Text.Json;

namespace T6.Game;

// Differential replay of BG_CanPlaceRiotshield_Box (t6mp 0063a700). The generator
// emulates only this routine and supplies reproducible handler traces and dvars.
public static class T6RiotshieldOracle
{
    sealed class Defs : IT6WeaponDefs
    {
        public T6WeaponVariantDef VariantValue = new() { WeapDef = new() { weapType = T6WeapType.WEAPTYPE_RIOTSHIELD, iFireDelay = 150, iFireTime = 500 }, iReloadTime = 750 };
        public T6WeaponVariantDef? VariantOrNull(uint w) => VariantValue;
        public T6WeaponAttachment? AttachmentOrNull(uint w, uint f) => null;
        public T6WeaponAttachment DefaultAttachment { get; } = new();
        public T6WeaponAttachmentUnique? AttachmentUniqueOrNull(uint w, int i) => null;
        public int SharedAmmoCap(int i) => 0;
        public bool HasGunModel(uint w, int i) => true;
        public string? XAnimName(uint w, int i) => null;
        public IT6AttachmentTable AttachmentTable => throw new NotSupportedException();
        public int LastParsedWeaponIndex => 1;
        public int PlayerAnimTypeSniper => 0;
        public int PlayerAnimTypeSniperRearclip => 0;
    }
    sealed class Host : IT6PmWeaponHost
    {
        public JsonElement Row;
        public List<object[]> Calls = [];
        public List<int[]> Anims = [];
        public int PlayerStandingViewHeight => Row.GetProperty("standing").GetInt32();
        public bool HostMigrationActive => false;
        public bool IsClientConsole => false;
        public IT6MantleAnims? MantleAnims => null;
        public void AnimScriptEvent(T6Pmove pm, T6Pml pml, int ev, int cont, int force) => Anims.Add([ev, cont, force]);
        public uint PlayerWeapon(T6Pmove pm) => pm.Ps.WeaponData;
        public T6Trace HandlerTrace(Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, int pass, uint mask)
        {
            JsonElement t = Row.GetProperty("traces")[Calls.Count];
            Calls.Add([start, mins, maxs, end, pass, mask]);
            return new T6Trace(t.GetProperty("fraction").GetSingle(), V(t.GetProperty("normal")), 0, t.GetProperty("type").GetInt32(),
                t.GetProperty("id").GetInt32(), t.GetProperty("all").GetInt32() != 0, t.GetProperty("solid").GetInt32() != 0, false)
            { HitType = t.GetProperty("type").GetInt32() };
        }
        public T6Trace TracePointWorld(Vector3 start, Vector3 end, uint mask) => throw new NotSupportedException();
        public void PlayerTrace(T6Pmove pm, T6GjkTraceResult result, Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, int pass, int mask) => throw new NotSupportedException();
        public T6PlantTrace PlantTrace(T6Pmove pm, Vector3 start, Vector3 end) => throw new NotSupportedException();
        public void CbufAddText(int local, string text) => throw new NotSupportedException();
        public void ComErrorDrop(string text) => throw new NotSupportedException();
    }
    static Vector3 V(JsonElement e) => new(e[0].GetSingle(), e[1].GetSingle(), e[2].GetSingle());
    public static int Run(string path)
    {
        using var file = File.OpenRead(path);
        using var zip = new GZipStream(file, CompressionMode.Decompress);
        using var document = JsonDocument.Parse(zip);
        int failures = 0, count = 0;
        void Check(bool ok, string text) { if (!ok) { ++failures; if (failures < 30) Console.WriteLine($"FAIL {count}: {text}"); } }
        void VectorCheck(Vector3 actual, Vector3 expected, string label)
        {
            // Output arithmetic is measured at float storage; the shared libm atan2
            // implementation may differ by a few ULP from the client CRT.
            Check(Vector3.Distance(actual, expected) <= 0.0005f, $"{label}: {actual} expected {expected}");
        }
        MethodInfo placement = typeof(T6PmWeapon).GetMethod("CanPlaceRiotshieldBox", BindingFlags.Instance | BindingFlags.NonPublic)!;
        MethodInfo start = typeof(T6PmWeapon).GetMethod("RiotshieldStart", BindingFlags.Instance | BindingFlags.NonPublic)!;
        foreach (JsonElement row in document.RootElement.GetProperty("placements").EnumerateArray())
        {
            ++count;
            var defs = new Defs();
            var host = new Host { Row = row };
            var dv = new T6WeaponDvars { RiotshieldDeployPitchMax = row.GetProperty("limits")[0].GetSingle(), RiotshieldDeployRollMax = row.GetProperty("limits")[1].GetSingle(), RiotshieldDeployZdiffMax = row.GetProperty("limits")[2].GetSingle() };
            var machine = new T6PmWeapon(defs, dv, host);
            var ps = new T6PlayerState { Origin = V(row.GetProperty("origin")), ViewanglesYaw = row.GetProperty("yaw").GetSingle(), ViewHeightCurrent = row.GetProperty("view").GetSingle(), Leanf = row.GetProperty("lean").GetSingle(), EFlags = row.GetProperty("eflags").GetUInt32(), ClientNum = 3, WeaponData = 1, Weaponstate = 0x1e };
            ps.HeldWeapons[0].Weapon = 1;
            var pm = new T6Pmove { Ps = ps };
            object?[] args = [pm, null, null];
            bool result = (bool)placement.Invoke(machine, args)!;
            Check(result == (row.GetProperty("result").GetInt32() != 0), "placement result");
            VectorCheck((Vector3)args[1]!, V(row.GetProperty("outOrigin")), "origin");
            VectorCheck((Vector3)args[2]!, V(row.GetProperty("outAngles")), "angles");
            JsonElement traces = row.GetProperty("calls");
            Check(host.Calls.Count == traces.GetArrayLength(), "trace count");
            for (int i = 0; i < Math.Min(host.Calls.Count, traces.GetArrayLength()); ++i)
            {
                for (int j = 0; j < 4; ++j) VectorCheck((Vector3)host.Calls[i][j], V(traces[i][j]), $"trace {i} arg {j}");
                Check((int)host.Calls[i][4] == traces[i][4].GetInt32() && (uint)host.Calls[i][5] == traces[i][5].GetUInt32(), "trace filtering");
            }
            // Held attack refreshes validity/model with a one-ms delay. Release
            // deploys only on success; invalid release lowers the shield.
            foreach (bool held in new[] { true, false })
            {
                host.Calls.Clear(); host.Anims.Clear();
                pm.Cmd.ButtonBits0 = held ? 0x80000000u : 0;
                pm.Oldcmd.ButtonBits0 = 0x80000000u;
                ps.Weaponstate = 0x1e; ps.WeapAnim = 0; ps.WeaponDelay = 0;
                start.Invoke(machine, [pm, new T6Pml()]);
                Check(((ps.WeapFlags & T6WeapFlag.PlacementBlocked) == 0) == result, "placement flag");
                Check(ps.HeldWeapons[0].Model == (held && !result ? 1 : 0), "preview model");
                if (held) Check(ps.WeaponDelay == 1 && ps.Weaponstate == 0x1e, "hold stays preparing");
                else if (result) Check(ps.Weaponstate == 0x1f && ps.WeaponTime == 500 && ps.WeaponDelay == 150 && host.Anims.Count == 1 && host.Anims[0].SequenceEqual(new[] { 2, 0, 1 }), "release deploys");
                else Check(ps.Weaponstate == 0x22 && ps.WeaponTime == 750 && ps.WeaponDelay == 0 && ps.WeapAnim == 0x411, "invalid release lowers");
            }
        }
        int stateCount = 0;
        foreach (JsonElement state in document.RootElement.GetProperty("states").EnumerateArray())
        {
            ++stateCount;
            bool place = state.GetProperty("place").GetBoolean();
            JsonElement row = document.RootElement.GetProperty("placements").EnumerateArray().First(r => (r.GetProperty("result").GetInt32() != 0) == place);
            var defs = new Defs(); defs.VariantValue.WeapDef!.weapType = state.GetProperty("kind").GetInt32();
            var host = new Host { Row = row };
            var dv = new T6WeaponDvars { RiotshieldDeployPitchMax = row.GetProperty("limits")[0].GetSingle(), RiotshieldDeployRollMax = row.GetProperty("limits")[1].GetSingle(), RiotshieldDeployZdiffMax = row.GetProperty("limits")[2].GetSingle() };
            var machine = new T6PmWeapon(defs, dv, host);
            var ps = new T6PlayerState { Origin = V(row.GetProperty("origin")), ViewanglesYaw = row.GetProperty("yaw").GetSingle(), ViewHeightCurrent = row.GetProperty("view").GetSingle(), Leanf = row.GetProperty("lean").GetSingle(), EFlags = row.GetProperty("eflags").GetUInt32(), ClientNum = 3, WeaponData = state.GetProperty("weapon").GetUInt32(), Weaponstate = 0x1e, PmType = state.GetProperty("pmtype").GetInt32() };
            ps.HeldWeapons[0].Weapon = ps.WeaponData;
            var pm = new T6Pmove { Ps = ps };
            pm.Cmd.ButtonBits0 = state.GetProperty("held").GetBoolean() ? 0x80000000u : 0;
            pm.Oldcmd.ButtonBits0 = state.GetProperty("old").GetBoolean() ? 0x80000000u : 0;
            start.Invoke(machine, [pm, new T6Pml()]);
            Check(ps.Weaponstate == state.GetProperty("state").GetInt32(), $"state case {stateCount}: state");
            Check(ps.WeaponTime == state.GetProperty("time").GetInt32() && ps.WeaponDelay == state.GetProperty("delay").GetInt32(), $"state case {stateCount}: timing");
            Check(ps.WeapAnim == state.GetProperty("anim").GetInt32() && ps.WeapFlags == state.GetProperty("flags").GetUInt32() && ps.HeldWeapons[0].Model == state.GetProperty("model").GetInt32(), $"state case {stateCount}: animation/flags/model");
            Check(ps.PredictableEventSequence == state.GetProperty("sequence").GetInt32() && ps.PredictableEvents[0] == state.GetProperty("event").GetInt32() && ps.PredictableEventParms[0] == state.GetProperty("parm").GetInt32(), $"state case {stateCount}: predictable event");
            JsonElement anims = state.GetProperty("anims");
            Check(host.Anims.Count == anims.GetArrayLength(), $"state case {stateCount}: animation event count");
            for (int i = 0; i < Math.Min(host.Anims.Count, anims.GetArrayLength()); ++i)
                Check(host.Anims[i].SequenceEqual(anims[i].EnumerateArray().Select(e => e.GetInt32())), $"state case {stateCount}: animation event");
        }
        int coneCount = 0;
        foreach (JsonElement cone in document.RootElement.GetProperty("cones").EnumerateArray())
        {
            ++coneCount;
            float degrees = BitConverter.UInt32BitsToSingle(cone[0].GetUInt32());
            uint expected = cone[1].GetUInt32();
            uint actual = BitConverter.SingleToUInt32Bits(T6ServerGame.BulletExplosionConeCos(degrees));
            Check(actual == expected, $"bullet cone {degrees}: {actual:x8} expected {expected:x8}");
        }
        Console.WriteLine($"riotshield oracle: {count} placement cases, {count * 2} hold/release checks, {stateCount} client state cases, {coneCount} bullet cone cases, {failures} failures");
        return failures == 0 ? 0 : 1;
    }
}

