using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using Ferrite.Managed;

namespace T6.Content.LuiCod;

// ============================================================================
// T6RetailOnlineData: the PUBLISHER files of the retail wire, READ ONLY (no write exists), only under T6RetailWire.Enabled. Retail reads them once the lobby is
// connected (CL_Client_OnlineLobbyConnected, recomp Game/Client/src/PC/cl_party_pc/cl_online_prerequisites.cpp:41-50):
//   LiveStorage_FetchFFOTD 007f1ca0 / FetchFFOTDChunk 007f1bb0 (Engine/src/Online/live_storage_pub.cpp:183-262): the file "<ffotd fastfile><.ff>.%02d" chunk by chunk,
//       FFOTD_FAST_FILE_NAME = "ffotd" + "_tu17" + "_mp"|"_zm" + "_147" (Engine/src/Database/db_registry.cpp:513-533), so "ffotd_tu17_mp_147.ff.00", ".01", ...
//       each chunk ends in a 16 byte footer "SKID" + little endian timestamp / total size (_BigLong is the identity on PC), chunk count at +14, index at +15 (LiveStorage_FetchFFOTDChunkSuccessful 007f19b0, Engine/src/CIL_library/source_part83.cpp:258-342).
//   LiveStorage_FetchOnlineWAD 007f1640 (live_storage_pub.cpp:264-345): "online_tu17_mp_<language>.wad" / "online_tu17_zm_<language>.wad" (LiveStorage_GetOnlineWADFilename
//       007f0ab0, source_part83.cpp:420-432), language = g_languages[loc_language] (english), at most 0x10000 bytes.
//   LiveStorage_ProcessOnlineWAD 007f12b0 (source_part83.cpp:678-790): the WAD directory and entries (T6RetailWad below); the entry named Playlist_GetPlaylistFilename
//       (playlists_mp.info / playlists_zm.info) is parsed by Playlist_ParsePlaylists, whose "version" line is playlist_versionNum (Game/Client/src/UI/ui_playlists.cpp:2092):
//       the PLAYLIST_VERSION of the search query (cl_session_search.cpp:173) and of the lobby (cl_party_frame.cpp:1765).
// NOT RETAIL: the FFOTD fastfile is not loaded as a zone (its dvar settings, LiveStorage_ExecFFOTDSettings, and s_ffotdVersion are not applied); the WAD is applied without
// waiting for it (retail ProcessOnlineWAD waits for s_completedFFOTD). Reads retry with backoff while the platform is not ready, as T6RetailStats.
// ============================================================================

/// <summary>One entry of the online WAD.</summary>
internal sealed record T6RetailWadEntry(string Name, byte[] Data);

/// <summary>The online WAD (recomp LiveStorage_ProcessOnlineWAD 007f12b0).</summary>
internal sealed class T6RetailWad
{
    /// <summary>The WAD magic (source_part83.cpp:696 wadMagic); a file whose first word is it big endian has big endian header words, else little endian.</summary>
    public const uint Magic = 0x543377ab;
    public const int HeaderSize = 16, EntrySize = 44;
    /// <summary>Largest file (s_onlineWADBuffer 0x10000) and largest inflated entry (outputCapacity 0x40000, the size must be below it).</summary>
    public const int MaxFileBytes = 0x10000, MaxEntryBytes = 0x40000;

    public required IReadOnlyList<T6RetailWadEntry> Entries { get; init; }
    /// <summary>The word at +12 (s_minimumFFOTDVersion: the stats read waits for an FFOTD at least this version).</summary>
    public uint MinimumFeatureVersion { get; init; }

    public T6RetailWadEntry? Find(string name) => Entries.FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));

    static uint Word(ReadOnlySpan<byte> bytes, int at, bool bigEndian) =>
        bigEndian ? System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes[at..]) : System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes[at..]);

    /// <summary>
    /// The directory checks and decompression of ProcessOnlineWAD. Header: word 0 magic, word 8 entry count, word 12 minimum feature version (byte order from the magic);
    /// entry (44 bytes at 16 + 44 i): 32 byte name (must hold a NUL), big endian compressed size (+32), uncompressed size (+36), offset (+40): the offset is at or past the
    /// directory end and within the file, the compressed bytes within the file, the uncompressed size below 0x40000. Every entry is a zlib stream (LiveStorage_DecompressBuffer
    /// 007f1030: inflateInit2 windowBits 15, the stream must end and produce less than 0x40000 bytes).
    /// </summary>
    public static bool TryParse(ReadOnlySpan<byte> file, out T6RetailWad? wad, out string error)
    {
        wad = null;
        error = "";
        if (file.Length < HeaderSize || file.Length > MaxFileBytes)
        {
            error = "Platform wad file is missing or invalid.";
            return false;
        }
        bool big = Word(file, 0, true) == Magic;
        if (Word(file, 0, big) != Magic)
        {
            error = "Platform wad file is missing or invalid.";
            return false;
        }
        uint count = Word(file, 8, big);
        if (count > (uint)((file.Length - HeaderSize) / EntrySize))
        {
            error = "Platform wad file is missing or invalid.";
            return false;
        }
        int directoryEnd = HeaderSize + (int)count * EntrySize;
        var entries = new List<T6RetailWadEntry>((int)count);
        for (int i = 0; i < count; ++i)
        {
            var entry = file.Slice(HeaderSize + i * EntrySize, EntrySize);
            uint compressed = Word(entry, 32, true), uncompressed = Word(entry, 36, true), offset = Word(entry, 40, true);
            int nul = entry[..32].IndexOf((byte)0);
            if (nul < 0 || offset < directoryEnd || offset > file.Length || compressed > (uint)file.Length - offset || uncompressed >= MaxEntryBytes)
            {
                error = "Online WAD has an invalid entry directory.";
                return false;
            }
            string name = Encoding.Latin1.GetString(entry[..nul]);
            if (!TryInflate(file.Slice((int)offset, (int)compressed), out byte[] data))
            {
                error = $"Could not decompress online WAD entry '{name}'.";
                return false;
            }
            entries.Add(new T6RetailWadEntry(name, data));
        }
        wad = new T6RetailWad { Entries = entries, MinimumFeatureVersion = Word(file, 12, big) };
        return true;
    }

    /// <summary>LiveStorage_DecompressBuffer 007f1030 (live_storage_pub.cpp:119-141).</summary>
    public static bool TryInflate(ReadOnlySpan<byte> compressed, out byte[] data)
    {
        data = [];
        try
        {
            using var input = new MemoryStream(compressed.ToArray());
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            var buffer = new byte[4096];
            int read;
            while ((read = zlib.Read(buffer, 0, buffer.Length)) > 0)
            {
                output.Write(buffer, 0, read);
                if (output.Length >= MaxEntryBytes)
                    return false;   // stream.total_out >= outputCapacity
            }
            data = output.ToArray();
            return true;
        }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            return false;
        }
    }
}

/// <summary>The FFOTD chunk reassembly (LiveStorage_FetchFFOTDChunkSuccessful 007f19b0).</summary>
internal sealed class T6RetailFfotd
{
    public const int FooterSize = 16, BufferSize = 0x20000, MaxTotal = 0x1ffe0;

    readonly List<byte> data_ = new();
    uint timestamp_, totalSize_;
    int chunkCount_;

    /// <summary>The next chunk to read (chunksDownloaded).</summary>
    public int ChunksDownloaded { get; private set; }
    public bool Complete { get; private set; }
    public byte[] Data => data_.ToArray();
    public string Error { get; private set; } = "";

    /// <summary>LiveStorage_FetchFFOTDChunk: "%s.%02d".</summary>
    public static string ChunkName(string fastFileName, int index) => $"{fastFileName}.{index:D2}";

    /// <summary>The FFOTD file name of a product: the fastfile "ffotd" + "_tu17" + "_mp"|"_zm" + "_147" + ".ff" (db_registry.cpp:513-533).</summary>
    public static string FileName(bool zombies) => "ffotd_tu17" + (zombies ? "_zm" : "_mp") + "_147.ff";

    /// <summary>Takes chunk <see cref="ChunksDownloaded"/>. False (and <see cref="Error"/>) for a chunk retail refuses (no "SKID" footer, a first chunk that is not index 0, a mismatch).</summary>
    public bool Accept(ReadOnlySpan<byte> chunk)
    {
        if (chunk.Length < FooterSize || data_.Count + chunk.Length - FooterSize > BufferSize)
            return Fail("chunk too small or too large");
        var footer = chunk[^FooterSize..];
        if (!footer[..4].SequenceEqual("SKID"u8))
            return Fail($"FFOTD chunk {ChunksDownloaded} does not have valid footer.");
        uint stamp = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(footer[4..]);
        uint total = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(footer[8..]);
        int count = footer[14], index = footer[15];
        if (chunkCount_ == 0)
        {
            timestamp_ = stamp;
            totalSize_ = total;
            chunkCount_ = count;
            if (index != 0)
                return Fail($"FFOTD chunk {index} should not be the first chunk.");
            if (totalSize_ > MaxTotal)
                return Fail($"FFOTD is too large ({totalSize_} bytes).");
        }
        else
        {
            if (stamp != timestamp_)
                return Fail($"FFOTD chunk {index} has a mismatched timestamp.");
            if (total != totalSize_)
                return Fail($"FFOTD chunk {index} has a mismatched size.");
            if (count != chunkCount_)
                return Fail($"FFOTD chunk {index} has a mismatched total chunk count.");
            if (index != ChunksDownloaded)
                return Fail($"FFOTD chunk {index} downloaded when we were expecting {ChunksDownloaded}");
        }
        data_.AddRange(chunk[..^FooterSize].ToArray());
        ++ChunksDownloaded;
        Complete = ChunksDownloaded == chunkCount_;
        return true;
    }

    bool Fail(string error)
    {
        Error = error;
        return false;
    }
}

/// <summary>The driver: reads the FFOTD chunks, then the online WAD, from the platform's title storage (read only). Call <see cref="Update"/> each frame while connected.</summary>
internal static class T6RetailOnlineData
{
    public static int RetryWindowMs = 90_000, AttemptTimeoutMs = 30_000, FirstRetryMs = 500, MaxRetryMs = 8_000;

    static readonly Stopwatch clock_ = Stopwatch.StartNew();
    public static Func<long> Clock { get; set; } = () => clock_.ElapsedMilliseconds;

    enum Phase { Idle, Ffotd, Wad, Done, Failed }
    static Phase phase_;
    static bool zombies_;
    static T6OnlineOp<byte[]>? op_;
    static string name_ = "";
    static long windowStart_, attemptStart_, nextAttempt_;
    static int attempt_;
    static T6RetailFfotd? ffotd_;

    /// <summary>The applied online WAD (null until read).</summary>
    public static T6RetailWad? Wad { get; private set; }
    /// <summary>The reassembled FFOTD file, read but not loaded (null when absent).</summary>
    public static byte[]? FfotdData { get; private set; }

    /// <summary>s_ffotdVersion (t6mp 00bb75fc). Retail: 0 until an FFOTD was fetched, -1 when the publisher storage has none
    /// (LiveStorage_PublisherStorageFetchFFOTDNotFound 007f1920, source_part83.cpp:796), else the number of the `ffotdversion N`
    /// command (LiveStorage_SetFFOTDVersion_f 007f1f20, live_storage_pub.cpp:688: atoi of argv[1]) that the FFOTD zone's
    /// mp/ffotd_settings.cfg (zm/ for Zombies) runs through LiveStorage_ExecFFOTDSettings 007f1dd0.
    /// NOT RETAIL: the zone is not loaded into the game's asset database and the cfg is not executed; the FFOTD is loaded on its own
    /// and only the `ffotdversion` line of its settings cfg is applied.</summary>
    public static int FfotdVersion { get; private set; }

    /// <summary>The `ffotdversion N` number in a fastfile's decompressed stream (null when the file cannot be read or has none).</summary>
    static int? ReadFfotdVersion(byte[] fastFile, Action<string>? log)
    {
        string path = Path.Combine(Path.GetTempPath(), "t6_ffotd_" + Environment.ProcessId + "_" + Guid.NewGuid().ToString("N") + ".ff");
        try
        {
            File.WriteAllBytes(path, fastFile);
            // The zone is loaded on its own (no global asset registration) and its mp/ffotd_settings.cfg (zm/ for Zombies) RawFile is
            // the text LiveStorage_ExecFFOTDSettings runs (live FFOTD 147 MP: line 1 is "ffotdversion 11").
            // The zone name keys the Salsa20 IV table (DB_GetStreamIV), so it must be the real one, not the temp file's.
            var zone = T6.Content.Loader.DbLoad.Load(path, Path.GetFileNameWithoutExtension(T6RetailFfotd.FileName(zombies_)));
            string cfgName = (zombies_ ? "zm/" : "mp/") + "ffotd_settings.cfg";
            foreach (var asset in zone.Assets)
            {
                if (asset.Type != T6.Content.Loader.XAssetType.RawFile || !string.Equals(asset.Name, cfgName, StringComparison.OrdinalIgnoreCase))
                    continue;
                int length = (int)zone.U32(asset.Header + T6.Content.Loader.L.RawFile.len);
                uint buffer = zone.U32(asset.Header + T6.Content.Loader.L.RawFile.buffer);
                if (length <= 0 || buffer == 0)
                    return null;
                return ParseFfotdVersionCommand(System.Text.Encoding.Latin1.GetString(zone.Bytes(buffer, length)));
            }
            log?.Invoke($"T6 retail online data: the FFOTD has no {cfgName} (loaded {zone.AssetsLoaded}/{zone.AssetsDeclared} assets)\n");
            return null;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            log?.Invoke($"T6 retail online data: the FFOTD fastfile could not be read for its version: {e.Message}\n");
            return null;
        }
        finally
        {
            try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
    /// <summary>The value of the last `ffotdversion N` line of a cfg's text (null when there is none). Commands match case-insensitively
    /// (Cmd_ExecuteSingleCommand); the number is atoi of argv[1] (LiveStorage_SetFFOTDVersion_f), so a non-numeric argument is 0.</summary>
    internal static int? ParseFfotdVersionCommand(string cfg)
    {
        int? version = null;
        foreach (string rawLine in cfg.Split('\n'))
        {
            string[] argv = rawLine.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (argv.Length == 0 || !string.Equals(argv[0], "ffotdversion", StringComparison.OrdinalIgnoreCase))
                continue;
            string arg = argv.Length > 1 ? argv[1].Trim('"') : "";
            int i = 0, value = 0;
            bool negative = arg.StartsWith('-');
            if (negative || arg.StartsWith('+'))
                i = 1;
            for (; i < arg.Length && arg[i] >= '0' && arg[i] <= '9'; ++i)
                value = unchecked(value * 10 + (arg[i] - '0'));
            version = negative ? -value : value;
        }
        return version;
    }
    public static bool IsDone => phase_ == Phase.Done;
    public static bool Failed => phase_ == Phase.Failed;
    public static string LastError { get; private set; } = "";
    /// <summary>Raised once when the WAD was read and decoded (the owner installs the playlists).</summary>
    public static event Action<T6RetailWad>? WadReady;

    public static string WadFileName(bool zombies, string language = "english") => (zombies ? "online_tu17_zm_" : "online_tu17_mp_") + language + ".wad";

    public static void Reset()
    {
        phase_ = Phase.Idle;
        op_ = null;
        Wad = null;
        FfotdData = null;
        FfotdVersion = 0;
        ffotd_ = null;
        LastError = "";
    }

    static bool Retryable(OnlineResultCode code) => code is OnlineResultCode.NotSignedIn or OnlineResultCode.ServiceUnavailable or OnlineResultCode.Busy
        or OnlineResultCode.Timeout or OnlineResultCode.NetworkError or OnlineResultCode.RateLimited;

    public static void Update(IT6Online online, bool zombies, Action<string>? log)
    {
        if (!T6RetailWire.Enabled)
            return;
        if (phase_ != Phase.Idle && zombies_ != zombies)
            Reset();
        if (phase_ is Phase.Done or Phase.Failed)
            return;
        long now = Clock();
        if (phase_ == Phase.Idle)
        {
            zombies_ = zombies;
            ffotd_ = new T6RetailFfotd();
            Begin(Phase.Ffotd, T6RetailFfotd.ChunkName(T6RetailFfotd.FileName(zombies), 0), now);
        }
        if (op_ is not null)
        {
            if (op_.IsDone)
            {
                var done = op_;
                op_ = null;
                Complete(done, now, log);
            }
            else if (now - attemptStart_ > AttemptTimeoutMs)
            {
                op_ = null;
                Retry(now, "the platform did not answer", log);
            }
            return;
        }
        if (now < nextAttempt_)
            return;
        ++attempt_;
        attemptStart_ = now;
        log?.Invoke($"T6 retail online data: reading {name_} from the platform's publisher storage (read only, attempt {attempt_})\n");
        try
        {
            op_ = online.ReadTitleFile(name_);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Retry(now, "the read could not start: " + e.Message, log);
        }
    }

    static void Begin(Phase phase, string name, long now)
    {
        phase_ = phase;
        name_ = name;
        attempt_ = 0;
        nextAttempt_ = now;
        windowStart_ = now;
    }

    static void Retry(long now, string why, Action<string>? log)
    {
        if (now - windowStart_ >= RetryWindowMs)
        {
            GiveUp(why, log);
            return;
        }
        int wait = (int)Math.Min(MaxRetryMs, (long)FirstRetryMs << Math.Min(attempt_ - 1, 10));
        nextAttempt_ = now + wait;
        log?.Invoke($"T6 retail online data: {name_}: {why}; retrying in {wait} ms\n");
    }

    static void GiveUp(string why, Action<string>? log)
    {
        if (phase_ == Phase.Ffotd)
        {
            // LiveStorage_PublisherStorageFetchFFOTDNotFound 007f1920: s_ffotdVersion = -1, s_completedFFOTD = true; the online WAD read follows.
            log?.Invoke($"T6 retail online data: no FFOTD ({why}); continuing with the online WAD\n");
            ffotd_ = null;
            FfotdVersion = -1;   // s_ffotdVersion = -1 (007f1920)
            Begin(Phase.Wad, WadFileName(zombies_), Clock());
            return;
        }
        LastError = $"{name_}: {why}";
        phase_ = Phase.Failed;
        log?.Invoke($"T6 retail online data: FAILED: {LastError}\n");
    }

    static void Complete(T6OnlineOp<byte[]> op, long now, Action<string>? log)
    {
        if (!op.IsOk || op.Value is not { } bytes)
        {
            var result = op.Result;
            if (phase_ == Phase.Ffotd && result.Code == OnlineResultCode.NotFound)
            {
                GiveUp("not found in publisher storage", log);
                return;
            }
            if (Retryable(result.Code))
            {
                Retry(now, $"{result.Code} {result.Message}".TrimEnd(), log);
                return;
            }
            GiveUp($"{result.Code} {result.Message}".TrimEnd(), log);
            return;
        }
        if (phase_ == Phase.Ffotd)
        {
            if (!ffotd_!.Accept(bytes))
            {
                GiveUp(ffotd_.Error, log);
                return;
            }
            if (ffotd_.Complete)
            {
                FfotdData = ffotd_.Data;
                log?.Invoke($"T6 retail online data: FFOTD read ({FfotdData.Length} bytes in {ffotd_.ChunksDownloaded} chunk(s)); NOT loaded as a zone\n");
                // Opt-in (env T6_DUMP_ONLINE_PLAYLISTS=<directory>, the same switch as the playlist dump): keep the fastfile for offline tests.
                string? dumpDirectory = Environment.GetEnvironmentVariable("T6_DUMP_ONLINE_PLAYLISTS");
                if (!string.IsNullOrEmpty(dumpDirectory))
                {
                    try { File.WriteAllBytes(Path.Combine(dumpDirectory, (zombies_ ? "ffotd_zm" : "ffotd_mp") + ".ff"), FfotdData); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log?.Invoke($"T6 retail online data: FFOTD dump failed: {e.Message}\n"); }
                }
                // s_ffotdVersion: the cfg's `ffotdversion N` sets it; with no such command in the FFOTD it stays 0.
                FfotdVersion = ReadFfotdVersion(FfotdData, log) ?? 0;
                log?.Invoke($"T6 retail online data: s_ffotdVersion = {FfotdVersion}\n");
                Begin(Phase.Wad, WadFileName(zombies_), now);
            }
            else
            {
                Begin(Phase.Ffotd, T6RetailFfotd.ChunkName(T6RetailFfotd.FileName(zombies_), ffotd_.ChunksDownloaded), now);
            }
            return;
        }
        if (!T6RetailWad.TryParse(bytes, out var wad, out string error))
        {
            LastError = $"{name_}: {error}";
            phase_ = Phase.Failed;
            log?.Invoke($"T6 retail online data: FAILED: {LastError}\n");
            return;
        }
        Wad = wad;
        phase_ = Phase.Done;
        log?.Invoke($"T6 retail online data: online WAD read ({wad!.Entries.Count} entries, minimum feature version {wad.MinimumFeatureVersion})\n");
        WadReady?.Invoke(wad);
    }
}
