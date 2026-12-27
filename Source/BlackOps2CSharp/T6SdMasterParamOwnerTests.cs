using System.Text.Json;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("authored-sound-master-owner")]
    static void CheckMasterParameterOwner(T6HudRig rig) => T6SdMasterParamOwner.CheckEvidence(rig);
}

internal sealed partial class T6SdMasterParamOwner
{
    static byte[] Unpack(JsonElement e)
    {
        using var input = new MemoryStream(Convert.FromBase64String(e.GetString()!));
        using var zlib = new System.IO.Compression.ZLibStream(input, System.IO.Compression.CompressionMode.Decompress);
        using var output = new MemoryStream(); zlib.CopyTo(output); return output.ToArray();
    }
    static JsonDocument Fixture()
    {
        for (string? dir = AppContext.BaseDirectory; dir != null; dir = Path.GetDirectoryName(dir))
        {
            string path = Path.Combine(dir, "Tests", "ViewOracle", "Data", "sound_master_param_owner_client.json");
            if (File.Exists(path)) return JsonDocument.Parse(File.ReadAllText(path));
        }
        throw new FileNotFoundException("Original client master-owner transaction evidence missing.");
    }
    internal static void CheckEvidence(T6HudRig rig)
    {
        using var fixture = Fixture();
        foreach (var c in fixture.RootElement.GetProperty("cases").EnumerateArray())
        {
            using var owner = new T6SdMasterParamOwner();
            var before = c.GetProperty("before"); Unpack(before.GetProperty("pool")).CopyTo(owner.pool, 0);
            owner.pending = before.GetProperty("pending").GetInt32(); owner.active = before.GetProperty("active").GetInt32();
            owner.inUse = before.GetProperty("inUse").GetUInt32(); owner.allocated = before.GetProperty("allocated").GetUInt32();
            for (int id = 1; id <= Count; ++id) if (U(owner.P(id), StateOffset) != 0) owner.owners[id - 1] = 1;
            string mode = c.GetProperty("mode").GetString()!; int result = 0;
            if (mode == "init")
            { Array.Clear(owner.pool); Array.Clear(owner.owners); owner.pending = owner.active = 0; owner.inUse = owner.allocated = 0; }
            else if (mode.StartsWith("allocate-", StringComparison.Ordinal)) result = owner.Allocate();
            else if (mode.StartsWith("set-", StringComparison.Ordinal))
            { int target = c.GetProperty("target").GetInt32(); if (target != 0) owner.SetParam(target); else owner.SetParam(null); }
            else owner.Update();
            var after = c.GetProperty("after");
            rig.Check(result == c.GetProperty("result").GetInt32(), $"original master-owner {mode} result");
            rig.Check(owner.pool.AsSpan().SequenceEqual(Unpack(after.GetProperty("pool"))), $"original master-owner {mode} whole pool");
            rig.Check(owner.pending == after.GetProperty("pending").GetInt32() && owner.active == after.GetProperty("active").GetInt32() &&
                owner.inUse == after.GetProperty("inUse").GetUInt32() && owner.allocated == after.GetProperty("allocated").GetUInt32(),
                $"original master-owner {mode} complete handoff counters");
        }
        CheckLeaseLifetime(rig);
    }
    static void CheckLeaseLifetime(T6HudRig rig)
    {
        using var owner = new T6SdMasterParamOwner();
        var leases = new Lease[Count];
        for (int i = 0; i < Count; ++i) rig.Check(owner.TryAllocate(out leases[i]) && leases[i].Identity == i + 1, "master four source-owned slots");
        rig.Check(!owner.TryAllocate(out _), "master pool exhaustion returns no lease");
        var image = Enumerable.Range(0, Size).Select(i => (byte)(i * 29)).ToArray();
        owner.Write(leases[0], image); owner.SetParam(leases[0]); owner.UpdateParam();
        bool rejected = false; try { owner.Write(leases[0], image); } catch (InvalidOperationException) { rejected = true; }
        rig.Check(rejected, "published master image is immutable");
        bool read = owner.ReadActive(bytes =>
        {
            rig.Check(bytes.Slice(0, StateOffset).SequenceEqual(image.AsSpan(0, StateOffset)) && U(bytes, StateOffset) == 1 &&
                bytes.Slice(StateOffset + 4).SequenceEqual(image.AsSpan(StateOffset + 4)), "active read preserves complete DSP bytes and owned state");
            bool reentered = false; try { owner.UpdateParam(); } catch (InvalidOperationException) { reentered = true; }
            rig.Check(reentered, "active consumption prevents reentrant recycling");
        });
        rig.Check(read, "active master image consumption");
        owner.SetParam(leases[1]); owner.SetParam(leases[2]);
        rig.Check(owner.inUse == 3 && U(owner.P(2), StateOffset) == 0, "pending replacement retires unconsumed image only");
        owner.UpdateParam();
        rig.Check(owner.active == 3 && owner.inUse == 2 && U(owner.P(1), StateOffset) == 0, "new active handoff retires old active image");
        rig.Check(owner.TryAllocate(out var recycled) && recycled.Identity == 1 && recycled.Generation != leases[0].Generation, "recycled master slot has fresh generation");
        rejected = false; try { owner.Release(leases[0]); } catch (InvalidOperationException) { rejected = true; }
        rig.Check(rejected, "stale master generation cannot release new owner");
        using var foreign = new T6SdMasterParamOwner(); foreign.TryAllocate(out var other);
        rejected = false; try { owner.SetParam(other); } catch (InvalidOperationException) { rejected = true; }
        rig.Check(rejected, "foreign master image publication rejects");
        owner.Release(recycled); owner.Dispose(); owner.Dispose();
        rig.Check(owner.inUse == 0 && owner.pending == 0 && owner.active == 0 && owner.owners.All(v => v == 0), "retirement releases active pending and worker images exactly once");
        rig.Check(!owner.TryAllocate(out _) && !owner.ReadActive(_ => throw new InvalidOperationException()), "retired master owner cannot allocate or expose image");
    }
}
