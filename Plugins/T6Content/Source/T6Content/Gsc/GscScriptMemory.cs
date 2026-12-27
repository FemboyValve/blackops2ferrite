using System.Security.Cryptography;
using System.Text;
using T6.Content.Loader;

namespace T6.Content.Gsc;

// ============================================================================
// The zone address space as the GSC loader and linker see it (Docs/T6GscVmContract.md, "Memory model"): script objects
// are ScriptParseTree assets of the loaded zones (XAssetDatabase.Memory), a code position is the uint zone address of a
// bytecode byte, and the linker patches imports in place in that memory, as retail patches the zone's buffer.
//
// Script lookup: every retail path that finds a script object calls DB_FindXAssetHeader(ASSET_TYPE_SCRIPTPARSETREE
// (0x30), "<name>.gsc|csc", allowCreateDefault, -1) (t6mp 0060b610) and reads ScriptParseTree.buffer (+8):
// Scr_LoadScriptInternal 0046ef23, the script arm's include walk 00570a34, Scr_GetGSCObj 0045a754,
// Scr_GetFunctionHandle 0061759f. A name no zone defines gets DB_CreateDefaultEntry's copy of the default asset
// (common_scripts/default), exactly as the port's database does. The one exception is the NOT RETAIL stand-in (the
// contract's "Stand-in" section): only when the database has no real definition of maps/mp/gametypes/_globallogic.gsc
// does the lookup serve the stand-in file (Tools/build_globallogic_standin.py), mapped into its own region of the same
// address space (StandinRegion) behind a ScriptParseTree header of its own, and says so once on the print sink.
//
// Static region: the linker's own data that bytecode can reach lives in the same space (StaticRegion), laid out as
// t6mp lays it out: gEmptyObj (t6mp 02da2f80, 0x40 bytes: Scr_GetGSCObj / Scr_GetFunctionHandle answer it for an empty
// name) and the two stub functions gServerStubFunction / gClientStubFunction (t6mp 00d6fc44 / 00d6fc58, 0x14 bytes each,
// GscLinkData.g.cs), whose code positions (+4) Scr_GetFunctionHandle hands out for a missing export.
// Region bases: zones are mapped from XAssetDatabase.ZoneRegionStart up to the pool arena at ArenaStart (0xc0000000,
// growing in 1 MB chunks); the two regions sit at the top of the 32-bit space, far above both. Retail's addresses of
// these objects are process addresses; no script-observable behaviour depends on them (the contract's memory model).
// ============================================================================

internal sealed class GscScriptMemory
{
    /// <summary>ASSET_TYPE_SCRIPTPARSETREE.</summary>
    const XAssetType ScriptParseTreeType = XAssetType.ScriptParseTree;

    public const uint StaticRegion = 0xf000_0000;
    public const uint StandinRegion = 0xf010_0000;
    public const uint ZombiesStandinRegion = 0xf020_0000;

    /// <summary>The asset name the stand-in replaces (Docs/T6GameplayScope.md §1.4).</summary>
    public const string StandinAssetName = "maps/mp/gametypes/_globallogic.gsc";
    public const string ZombiesStandinAssetName = "maps/mp/gametypes_zm/_globallogic.gsc";
    public const string ZombiesStandinSha256 = "a9e2e769312690ac87da3bc1ad2ca64a7239e8223d4259dc1589024d601f62a9";

    /// <summary>sha256 of the stand-in Tools/build_globallogic_standin.py builds (OUTPUT_SHA256).</summary>
    public const string StandinSha256 = "5e8e3a5c805de123b4720c04b8aeb47bbc37b8f6412b6255930355c809c61c47";

    readonly XAssetDatabase database_;
    uint standinHeader_;
    uint zombiesStandinHeader_;

    /// <summary>gEmptyObj: the GSC_OBJ Scr_ResetObjCompile clears to the bare magic.</summary>
    public readonly uint gEmptyObj = StaticRegion;

    /// <summary>gServerStubFunction / gClientStubFunction.</summary>
    public readonly uint gServerStubFunction = StaticRegion + GSC_OBJ.Size;
    public readonly uint gClientStubFunction = StaticRegion + GSC_OBJ.Size + GscLinkData.StubFunctionSize;

    /// <summary>gServerScriptStubFunction / gClientScriptStubFunction: the stubs' code positions.</summary>
    public uint gServerScriptStubFunction => gServerStubFunction + GscLinkData.StubCodeOffset;
    public uint gClientScriptStubFunction => gClientStubFunction + GscLinkData.StubCodeOffset;

    /// <summary>The print sink (retail Com_Printf to the console; the host logs).</summary>
    public Action<string>? Print;

    /// <summary>The folder that holds the NOT RETAIL stand-in (<c>&lt;project&gt;/main/standin</c>, with
    /// maps/mp/gametypes/_globallogic.gsc under it); null: no stand-in, a miss is an ordinary database miss (the default
    /// object).</summary>
    public string? StandinRoot { get; set; }

    /// <summary>The stand-in's sha256 once it was served, else null (the provenance of what the VM runs).</summary>
    public string? StandinServedSha256 { get; private set; }
    public string? ZombiesStandinServedSha256 { get; private set; }

    /// <param name="database">The loaded zones; one GscScriptMemory per database (it maps its regions into the
    /// database's address space).</param>
    /// <param name="standinRoot">The initial <see cref="StandinRoot"/>.</param>
    public GscScriptMemory(XAssetDatabase database, string? standinRoot)
    {
        database_ = database;
        StandinRoot = standinRoot;
        Memory.Map(StaticRegion, GSC_OBJ.Size + 2 * GscLinkData.StubFunctionSize, "GSC linker static data");
        GscLinkData.gServerStubFunction.CopyTo(Memory.Span(gServerStubFunction, GscLinkData.StubFunctionSize));
        GscLinkData.gClientStubFunction.CopyTo(Memory.Span(gClientStubFunction, GscLinkData.StubFunctionSize));
    }

    public XMemory Memory => database_.Memory;

    /// <summary>Returns the regions this object mapped into the database's address space (the linker's static data and, when it
    /// was served, the stand-in), so another GscScriptMemory can be made for the same database. For a host that boots the script
    /// system more than once in one process; retail's is process-lifetime.</summary>
    public void Release()
    {
        Memory.Unmap(StaticRegion);
        if (standinHeader_ != 0)
        {
            Memory.Unmap(StandinRegion);
            standinHeader_ = 0;
        }
        if (zombiesStandinHeader_ != 0)
        {
            Memory.Unmap(ZombiesStandinRegion);
            zombiesStandinHeader_ = 0;
        }
    }

    public byte U8(uint a) => Memory.U8(a);
    public ushort U16(uint a) => Memory.U16(a);
    public uint U32(uint a) => Memory.U32(a);
    public void W8(uint a, byte v) => Memory.Span(a, 1)[0] = v;
    public void W16(uint a, ushort v) => System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(Memory.Span(a, 2), v);
    public void W32(uint a, uint v) => Memory.W32(a, v);

    /// <summary>The NUL-terminated bytes at <paramref name="a"/> (without the NUL).</summary>
    public ReadOnlySpan<byte> CString(uint a)
    {
        ReadOnlySpan<byte> tail = Memory.Tail(a);
        int n = tail.IndexOf((byte)0);
        if (n < 0)
            throw new ZoneMemoryException($"unterminated GSC string at {a:x8}");
        return tail[..n];
    }

    public string CStringText(uint a) => Encoding.Latin1.GetString(CString(a));

    /// <summary>The NUL-terminated bytes at <paramref name="a"/> with the NUL (what SL_GetString's strlen + 1 reads).</summary>
    public ReadOnlySpan<byte> CStringWithNul(uint a) => Memory.Tail(a)[..(CString(a).Length + 1)];

    /// <summary>The install root (Sys_DefaultInstallPath: the folder of the retail executables and zone/).</summary>
    public string InstallRoot => database_.InstallRoot;

    /// <summary>
    /// DB_FindXAssetHeader(ASSET_TYPE_SCRIPTPARSETREE, name, allowCreateDefault, -1) as the script paths call it (t6mp
    /// 0060b610): the ScriptParseTree header address. The port's database creates the default entry for any miss
    /// (allowCreateDefault only selects retail's wait report, which the synchronous database never needs). A miss of
    /// maps/mp/gametypes/_globallogic.gsc with a stand-in root serves the NOT RETAIL stand-in instead.
    /// </summary>
    public uint DB_FindXAssetHeader(string name, bool allowCreateDefault)
    {
        _ = allowCreateDefault;
        if (database_.ModeProfile.IsZombies && StandinRoot != null &&
            string.Equals(name, ZombiesStandinAssetName, StringComparison.OrdinalIgnoreCase))
        {
            XAssetEntry? entry = database_.Find(ScriptParseTreeType, name);
            if (entry == null || entry.IsDefault)
                return zombiesStandinHeader_ != 0 ? zombiesStandinHeader_ : ServeZombiesStandin();
        }
        if (StandinRoot != null && string.Equals(name, StandinAssetName, StringComparison.OrdinalIgnoreCase))
        {
            if (standinHeader_ != 0)
                return standinHeader_;
            XAssetEntry? entry = database_.Find(ScriptParseTreeType, name);
            if (entry == null || database_.IsDefault(ScriptParseTreeType, name))
                return ServeStandin();
        }
        return database_.FindXAssetHeader(ScriptParseTreeType, name);
    }

    /// <summary>ScriptParseTree.buffer of a header.</summary>
    public uint ScriptParseTreeBuffer(uint header) => U32(header + (uint)L.ScriptParseTree.buffer);

    /// <summary>Whether the object at <paramref name="buffer"/> is the stand-in (its provenance).</summary>
    public bool IsStandin(uint buffer) =>
        (standinHeader_ != 0 && buffer == ScriptParseTreeBuffer(standinHeader_)) ||
        (zombiesStandinHeader_ != 0 && buffer == ScriptParseTreeBuffer(zombiesStandinHeader_));

    uint ServeZombiesStandin()
    {
        string path = Path.Combine(StandinRoot!, ZombiesStandinAssetName.Replace('/', Path.DirectorySeparatorChar));
        byte[] bytes = File.ReadAllBytes(path);
        GscObj script = GscObj.Parse(bytes);
        if (!string.Equals(script.Name, ZombiesStandinAssetName, StringComparison.Ordinal))
            throw new InvalidDataException($"NOT RETAIL Zombies script identity '{script.Name}' differs from '{ZombiesStandinAssetName}'.");
        string hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (hash != ZombiesStandinSha256)
            throw new InvalidDataException($"NOT RETAIL Zombies script SHA256 {hash} differs from its pinned reconstruction receipt.");
        string receiptPath = Path.Combine(StandinRoot!, "globallogic-zombies-content-receipt.json");
        using var receipt = System.Text.Json.JsonDocument.Parse(File.ReadAllText(receiptPath));
        var root = receipt.RootElement;
        if (root.GetProperty("classification").GetString() != "NOT RETAIL" ||
            root.GetProperty("asset").GetString() != ZombiesStandinAssetName ||
            root.GetProperty("source_commit").GetString() != "d8e72bcb38d041dcd63a9447ec52dbb8bbeaeb0d" ||
            root.GetProperty("source_sha256").GetString() != "0da7dfc88ed618ac101649387582f7bff3c4213568ae1d155ebf92ef0225248b" ||
            root.GetProperty("compiler_sha256").GetString() != "3eff023c3f21cd8f7759fbe6466de37f43b15c4cd6ddfa64b7a44e421b6611ec" ||
            root.GetProperty("object_sha256").GetString() != hash || root.GetProperty("object_bytes").GetInt32() != bytes.Length)
            throw new InvalidDataException("NOT RETAIL Zombies script preparation receipt does not match pinned source/compiler/output.");

        byte[] name = Encoding.Latin1.GetBytes(ZombiesStandinAssetName + "\0");
        uint nameAddress = ZombiesStandinRegion + (uint)L.ScriptParseTree.Size;
        uint buffer = (nameAddress + (uint)name.Length + 0x1f) & ~0x1fu;
        uint size = buffer - ZombiesStandinRegion + (uint)bytes.Length + 1;
        Memory.Map(ZombiesStandinRegion, size, "NOT RETAIL Zombies source reconstruction");
        W32(ZombiesStandinRegion + (uint)L.ScriptParseTree.name, nameAddress);
        W32(ZombiesStandinRegion + (uint)L.ScriptParseTree.len, (uint)bytes.Length);
        W32(ZombiesStandinRegion + (uint)L.ScriptParseTree.buffer, buffer);
        name.CopyTo(Memory.Span(nameAddress, name.Length));
        bytes.CopyTo(Memory.Span(buffer, bytes.Length));
        zombiesStandinHeader_ = ZombiesStandinRegion;
        ZombiesStandinServedSha256 = hash;
        Print?.Invoke($"NOT RETAIL: {ZombiesStandinAssetName} served from pinned source reconstruction (sha256 {hash}; receipt {receiptPath})\n");
        return zombiesStandinHeader_;
    }

    uint ServeStandin()
    {
        string path = Path.Combine(StandinRoot!, StandinAssetName.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path))
            throw new FileNotFoundException(
                $"{StandinAssetName} is in no loaded zone and the NOT RETAIL stand-in is not built " +
                $"(expected {path}; run Tools/build_globallogic_standin.py)", path);
        byte[] bytes = File.ReadAllBytes(path);
        ValidateStandinIdentity(bytes);
        string hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        // As Load_ScriptParseTree (00523c10) lays a zone's script out: the ScriptParseTree { name, len, buffer }, the name
        // string, the buffer 32-aligned with len + 1 bytes (the object and the NUL after it).
        byte[] nameBytes = Encoding.Latin1.GetBytes(StandinAssetName + "\0");
        uint nameAddress = StandinRegion + (uint)L.ScriptParseTree.Size;
        uint buffer = (nameAddress + (uint)nameBytes.Length + 0x1f) & ~0x1fu;
        uint size = buffer - StandinRegion + (uint)bytes.Length + 1;
        Memory.Map(StandinRegion, size, "NOT RETAIL stand-in " + StandinAssetName);
        W32(StandinRegion + (uint)L.ScriptParseTree.name, nameAddress);
        W32(StandinRegion + (uint)L.ScriptParseTree.len, (uint)bytes.Length);
        W32(StandinRegion + (uint)L.ScriptParseTree.buffer, buffer);
        nameBytes.CopyTo(Memory.Span(nameAddress, nameBytes.Length));
        bytes.CopyTo(Memory.Span(buffer, bytes.Length));
        standinHeader_ = StandinRegion;
        StandinServedSha256 = hash;
        string which = hash == StandinSha256 ? "the pinned build" : "NOT the pinned build " + StandinSha256;
        Print?.Invoke($"NOT RETAIL: {StandinAssetName} served from the stand-in (sha256 {hash}, {which})\n");
        return standinHeader_;
    }

    // Validate before mapping or publishing a header. A misplaced/truncated script must
    // not masquerade as _globallogic and fail later with an unrelated import diagnostic.
    internal static void ValidateStandinIdentity(byte[] bytes)
    {
        GscObj script = GscObj.Parse(bytes);
        if (!string.Equals(script.Name, StandinAssetName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"NOT RETAIL stand-in asset identity is '{script.Name}', expected '{StandinAssetName}'");
    }
}
