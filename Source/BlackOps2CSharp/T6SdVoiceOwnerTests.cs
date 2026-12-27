using System.Runtime.InteropServices;
using System.Text.Json;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("authored-sound-voice-owner")]
    static void CheckSourceVoiceOwner(T6HudRig rig) => T6SdVoiceOwner.CheckEvidence(rig);
}

internal sealed partial class T6SdVoiceOwner
{
    sealed class FixturePreload(List<string> calls) : IPreloadOwner
    { public void Frame() => calls.Add("preload"); }
    sealed class FixtureSource(string mode, List<string> calls) : ISourceLease
    {
        internal int Disposals, DecoderFrees, RetireCalls;
        internal bool AllowRetirement = true;
        public void Update(Span<byte> source, uint decoderIdentity) => calls.Add("update:0");
        public bool SourceError(ReadOnlySpan<byte> source) { calls.Add("error:0"); return mode == "active-source-error"; }
        public bool DecoderError(uint decoderIdentity) => mode == "active-decoder-error";
        public bool Pump(uint decoderIdentity, Span<byte> source, Span<byte> output, Span<short> ring)
        { calls.Add("pump:0"); return mode is "active-pump-done" or "active-pump-tail"; }
        public void FreeDecoder(uint decoderIdentity) { calls.Add("free-decoder:0"); ++DecoderFrees; }
        public bool RetireSource(ReadOnlySpan<byte> source) { ++RetireCalls; return AllowRetirement; }
        public void Dispose() => ++Disposals;
    }
    static JsonDocument OwnerFixture(string file)
    {
        for (string? dir = AppContext.BaseDirectory; dir != null; dir = Path.GetDirectoryName(dir))
        {
            string path = Path.Combine(dir, "Tests", "ViewOracle", "Data", file);
            if (File.Exists(path)) return JsonDocument.Parse(File.ReadAllText(path));
        }
        throw new FileNotFoundException("Complete SD owner transaction fixture missing", file);
    }
    static byte[] OwnerImage(JsonElement image, string property)
    {
        using var input = new MemoryStream(Convert.FromBase64String(image.GetProperty(property).GetString()!));
        using var zlib = new System.IO.Compression.ZLibStream(input, System.IO.Compression.CompressionMode.Decompress);
        using var output = new MemoryStream(); zlib.CopyTo(output); return output.ToArray();
    }
    internal static void CheckEvidence(T6HudRig rig)
    {
        using var fixture = OwnerFixture("sound_voice_owner_client.json");
        foreach (var c in fixture.RootElement.GetProperty("cases").EnumerateArray())
        {
            string mode = c.GetProperty("mode").GetString()!;
            var calls = new List<string>(); var owner = new T6SdVoiceOwner(new FixturePreload(calls));
            var before = c.GetProperty("before");
            owner.ImportEvidence(before);
            var source = new FixtureSource(mode, calls);
            if (mode.StartsWith("active", StringComparison.Ordinal) || mode.StartsWith("freed", StringComparison.Ordinal)) owner.sources[0] = source;
            int result = 0;
            switch (mode)
            {
                case "init": owner.Init(); break;
                case "allocate-first": case "allocate-last":
                    owner.TryAllocateVoice(out var allocated); result = allocated.Identity; break;
                case "param-allocate": owner.TryAllocateParam(out var param); result = param.Identity; break;
                case "set": owner.SetParam(0, 3); break;
                case "update": owner.UpdateParam(0); break;
                case "started": result = U(owner.V(0), 0) == 2 && owner.current[0] != 0 ? 1 : 0; break;
                default:
                    if (mode.StartsWith("active", StringComparison.Ordinal)) owner.FrameActive();
                    else owner.FrameFreed(); break;
            }
            rig.Check(result == c.GetProperty("result").GetInt32(), $"original SD owner {mode} result");
            owner.CheckImages(rig, c.GetProperty("after"), mode);
            rig.Check(calls.SequenceEqual(c.GetProperty("boundaries").EnumerateArray().Select(v => v.GetString()!)),
                $"original SD owner {mode} external callback order");
        }
        CheckOwnership(rig);
    }
    void ImportEvidence(JsonElement image)
    {
        OwnerImage(image, "voices").CopyTo(voices, 0);
        OwnerImage(image, "params").CopyTo(parameters, 0);
        MemoryMarshal.Cast<byte, short>(OwnerImage(image, "rings").AsSpan()).CopyTo(rings);
        MemoryMarshal.Cast<byte, int>(OwnerImage(image, "pending").AsSpan()).CopyTo(pending);
        MemoryMarshal.Cast<byte, int>(OwnerImage(image, "current").AsSpan()).CopyTo(current);
        MemoryMarshal.Cast<byte, int>(OwnerImage(image, "yearns").AsSpan()).CopyTo(yearns);
        head = image.GetProperty("head").GetInt32();
        paramInUse = image.GetProperty("paramInUse").GetInt32(); voiceInUse = image.GetProperty("voiceInUse").GetInt32();
        for (int i = 0; i < ParamCount; ++i) paramOwners[i] = U(P(i), 0) == 0 ? (byte)0 : (byte)1;
        for (int i = 0; i < VoiceCount; ++i)
        { if (pending[i] != 0) paramOwners[pending[i] - 1] = 2; if (current[i] != 0) paramOwners[current[i] - 1] = 3; }
    }
    void CheckImages(T6HudRig rig, JsonElement image, string mode)
    {
        foreach (var item in new (string Name, byte[] Actual)[]
        {
            ("voices", voices), ("params", parameters),
            ("rings", MemoryMarshal.AsBytes(rings.AsSpan()).ToArray()),
            ("pending", MemoryMarshal.AsBytes(pending.AsSpan()).ToArray()),
            ("current", MemoryMarshal.AsBytes(current.AsSpan()).ToArray()),
            ("yearns", MemoryMarshal.AsBytes(yearns.AsSpan()).ToArray())
        })
            rig.Check(item.Actual.AsSpan().SequenceEqual(OwnerImage(image, item.Name)),
                $"complete original SD {mode} {item.Name}, all 100/200 slots including untouched bytes");
        rig.Check(head == image.GetProperty("head").GetInt32() && paramInUse == image.GetProperty("paramInUse").GetInt32() &&
            voiceInUse == image.GetProperty("voiceInUse").GetInt32(), $"original SD {mode} free-list/census");
    }
    static void CheckOwnership(T6HudRig rig)
    {
        var calls = new List<string>(); var owner = new T6SdVoiceOwner(new FixturePreload(calls));
        var acquired = new ParamLease[ParamCount];
        for (int i = 0; i < ParamCount; ++i) rig.Check(owner.TryAllocateParam(out acquired[i]), "all 200 real parameter owners admitted");
        rig.Check(!owner.TryAllocateParam(out _), "parameter exhaustion returns without dereferencing null or fabricating capacity");
        foreach (var p in acquired) owner.ReleaseParam(p);
        bool stale = false; try { owner.ReleaseParam(acquired[0]); } catch (InvalidOperationException) { stale = true; }
        rig.Check(stale && owner.paramInUse == 0, "duplicate/stale parameter release preserves census");
        owner.TryAllocateVoice(out var voice); owner.TryAllocateParam(out var first);
        byte[] sourceBytes = new byte[48]; W(sourceBytes, 32, 1);
        var source = new FixtureSource("", calls) { AllowRetirement = false };
        owner.PublishActive(voice, sourceBytes, 1, 1, source, first);
        bool transferred = false; try { owner.WriteParam(first, new byte[256]); } catch (InvalidOperationException) { transferred = true; }
        rig.Check(transferred && owner.Started(voice), "current parameter ownership transferred exactly once");
        owner.TryAllocateParam(out var p1); owner.TryAllocateParam(out var p2);
        owner.SetParam(voice, p1); owner.SetParam(voice, p2);
        rig.Check(owner.paramInUse == 2 && owner.pending[voice.Identity - 1] == p2.Identity,
            "replaced unpublished parameter physically returned while current remains owned");
        bool pendingWrite = false;
        try { owner.WriteParam(p2, new byte[256]); } catch (InvalidOperationException) { pendingWrite = true; }
        rig.Check(pendingWrite, "published pending parameter immutable to the former worker owner");
        owner.BeginRetirement(); owner.FrameFreed(); owner.FrameFreed();
        rig.Check(source.DecoderFrees == 1 && source.Disposals == 0 && owner.voiceInUse == 1 && owner.paramInUse == 0 && !owner.Retired,
            "deferred physical source retirement retains bank lease and voice slot, no double decoder/parameter free");
        rig.Check(!owner.TryAllocateVoice(out _) && !owner.TryAllocateParam(out _), "retirement stops new pool admission");
        source.AllowRetirement = true; owner.FrameFreed(); owner.FrameFreed();
        rig.Check(source.DecoderFrees == 1 && source.Disposals == 1 && owner.Retired,
            "physical retirement completes before immutable bank lease disposal, exactly once");
        bool retired = false; try { owner.RequestFree(voice); } catch (InvalidOperationException) { retired = true; }
        rig.Check(retired, "retired voice token cannot mutate a free slot");
        var capacity = new T6SdVoiceOwner(new FixturePreload(new()));
        for (int i = 0; i < VoiceCount; ++i) rig.Check(capacity.TryAllocateVoice(out _), "all 100 physical SD slots admitted");
        rig.Check(!capacity.TryAllocateVoice(out _) && capacity.voiceInUse == 100, "physical SD exhaustion never aliases the 68 logical caller voices");
        var failed = new T6SdVoiceOwner(new FixturePreload(new())); failed.TryAllocateVoice(out var failedVoice);
        var failedSource = new FixtureSource("", new()) { AllowRetirement = false };
        failed.PublishFailedAcquisition(failedVoice, new byte[48], 1, failedSource);
        failed.BeginRetirement(); failed.FrameFreed();
        rig.Check(failedSource.DecoderFrees == 1 && failedSource.Disposals == 0 && !failed.Retired,
            "failed acquisition retains source/bank storage through physical decoder and stream cleanup");
        failedSource.AllowRetirement = true; failed.FrameFreed();
        rig.Check(failed.Retired && failedSource.Disposals == 1, "failed acquisition cleanup releases immutable source lease exactly once");
        var recycled = new T6SdVoiceOwner(new FixturePreload(new()));
        recycled.TryAllocateParam(out var old); recycled.ReleaseParam(old); recycled.TryAllocateParam(out var replacement);
        bool oldWrite = false; try { recycled.WriteParam(old, new byte[256]); } catch (InvalidOperationException) { oldWrite = true; }
        rig.Check(oldWrite && replacement.Identity == old.Identity && replacement.Generation != old.Generation,
            "recycled pool address never revalidates a stale parameter generation");
        recycled.ReleaseParam(replacement);
    }
}
