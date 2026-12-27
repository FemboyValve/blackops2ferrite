using System.Numerics;
using System.Text.Json;

namespace T6.Game;

internal static class T6MantleAnimationBankTests
{
    static Vector3 Vector(JsonElement a) => new(a[0].GetSingle(), a[1].GetSingle(), a[2].GetSingle());
    [HudSuite("mantle-animation-delta")]
    static void OriginalDelta(T6HudRig rig)
    {
        string? path = null;
        for (string? d = AppContext.BaseDirectory; d != null; d = Path.GetDirectoryName(d))
        {
            string candidate = Path.Combine(d, "Tests", "LaneHOracle", "Data", "mantle_delta_client.json");
            if (File.Exists(candidate)) { path = candidate; break; }
        }
        using var doc = JsonDocument.Parse(File.ReadAllText(path ?? throw new FileNotFoundException("Missing original mantle delta fixture.")));
        foreach (var c in doc.RootElement.GetProperty("cases").EnumerateArray())
        {
            var leaf = new T6MantleAnimationBank.Leaf(c.GetProperty("frames").GetInt32(), 30,
                c.GetProperty("enabled").GetBoolean(), Vector(c.GetProperty("constant")),
                Vector(c.GetProperty("minimum")), Vector(c.GetProperty("scale")),
                c.GetProperty("keys").EnumerateArray().Select(x => x.GetInt32()).ToArray(),
                c.GetProperty("values").EnumerateArray().Select(Vector).ToArray());
            Vector3 result = leaf.Sample(c.GetProperty("time").GetSingle());
            var expected = c.GetProperty("result");
            foreach (var (value, index) in new[] { (result.X, 0), (result.Y, 1), (result.Z, 2) })
                rig.CheckEqual(BitConverter.SingleToUInt32Bits(value), expected[index].GetUInt32(), "unchanged complete client mantle delta IEEE word");
        }
    }
    [HudSuite("mantle-animation-bank")]
    static void LoadedBank(T6HudRig rig)
    {
        using var bank = T6MantleAnimationBank.Capture(rig.Game.Database);
        rig.CheckEqual(bank.AbsDeltaTranslation(0, .5f), Vector3.Zero, "PLAYER_MANTLE blend root has zero delta");
        for (int i = 1; i < 11; ++i)
        {
            rig.Check(bank.NumFrames(i) > 0 && bank.Framerate(i) > 0, $"actual loaded mantle leaf {T6Mantle.AnimNames[i]} has authored duration");
            Vector3 end = bank.AbsDeltaTranslation(i, 1);
            Vector3 wanted = i < 8 ? new(16, 0, T6Mantle.Transitions[i - 1].Height) : new(31, 0, -18);
            rig.Check(Vector3.Distance(end, wanted) <= 1.75f, "actual loaded mantle leaf passes original endpoint constraints");
        }
        for (int transition = 0; transition < 7; ++transition)
        {
            var ps = new T6PlayerState { MantleTransIndex = transition, MantleStateFlags = 1, MantleYaw = 0 };
            var d = new T6MovementDvars();
            int duration = T6Mantle.GetDuration(ps, bank, d);
            ps.MantleTimer = duration;
            rig.CheckEqual(T6Mantle.GetMantleFrac(ps, bank, d), 1f, "authored up plus over duration reaches exact full mantle fraction");
            rig.Check(float.IsFinite(T6Mantle.GetAnimDelta(ps, duration, bank, d).X), "authored mantle end uses captured root delta");
        }
        bank.Dispose();
        bool retired = false;
        try { bank.NumFrames(1); } catch (ObjectDisposedException) { retired = true; }
        rig.Check(retired, "retired bank rejects stale actor/client references");
    }
    [HudSuite("mantle-animation-replacement")]
    static void Replacement(T6HudRig rig)
    {
        var binding = new T6MantleAnimationBinding();
        rig.Check(binding.Current is null, "unbound movement owner has no fabricated mantle bank");
        using var first = T6MantleAnimationBank.Capture(rig.Game.Database);
        using var second = T6MantleAnimationBank.Capture(rig.Game.Database);
        IT6MantleAnims? current = first;
        binding.Bind(() => current ?? throw new InvalidOperationException("Game mantle bank is unavailable during shutdown."));
        rig.Check(ReferenceEquals(binding.Current, first), "movement binding selects actual first game bank");
        first.Dispose(); current = null;
        bool gap = false;
        try { _ = binding.Current; } catch (InvalidOperationException) { gap = true; }
        rig.Check(gap, "shutdown gap rejects access instead of falling back to a retired bank");
        current = second;
        rig.Check(ReferenceEquals(binding.Current, second), "same surviving movement binding selects replacement game bank");
        rig.Check(binding.Current!.NumFrames(1) > 0, "replacement bank retains genuine loaded animation duration");
        bool stale = false;
        try { first.AbsDeltaTranslation(1, .5f); } catch (ObjectDisposedException) { stale = true; }
        rig.Check(stale, "retained old bank remains retired after replacement publication");
    }
}
