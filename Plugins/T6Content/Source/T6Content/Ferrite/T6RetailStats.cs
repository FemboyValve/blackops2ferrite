using System.Diagnostics;
using System.IO.Compression;
using Ferrite.Managed;

namespace T6.Content.LuiCod;

// ============================================================================
// T6RetailStats: the account's REAL stats files on the retail wire (task G5, critique C2). Only under T6RetailWire.Enabled. READ ONLY: no write exists.
//
// The read set is the recomp's (Game/Client/src/PC/cl_party_pc/cl_online_storage.cpp, CL_Client_OnlineStatsDownloadFrame), one read at a time, started once
// the Demonware lobby is connected:
//   1. mpstatsCompressed / zmstatsCompressed   (zombies = sSessionModeState & 0x10)   FinishStatsDownload: BD_NO_FILE = "no player stats file" (nothing follows)
//   2. mpClassSets   only while the dvar tu8_useClassSets is set (default true; read in Zombies too, as retail)   FinishClassSetsDownload: BD_NO_FILE = Missing
//                    (accepted), a read error or a stream that does not inflate = Invalid (the profile is not published)
//   3. PublishOnlineProfile -> LiveStorage_DoWeHaveAllStats: true once 1 loaded and 2 is Found / Missing (or not required).  <see cref="IsComplete"/>
// NOT PORTED: the stats DDL validation (CheckStatsImage), the class sets size / checksum / DDL validation and the xuid-in-stats check (they need the DDL
// offsets); the NOT RETAIL backup file (zmdatabk0000 / mpdatabk0000) is not read.
//
// Readiness: the routed Demonware sign-in finishes after the Identity (Steam) sign-in the game sees, and a call that races it fails NotSignedIn (or is
// held by the platform). So every read is ATTEMPTED and retried with backoff on NotSignedIn / ServiceUnavailable / Busy / Timeout / NetworkError for up to
// <see cref="RetryWindowMs"/>; one attempt that does not complete in <see cref="AttemptTimeoutMs"/> is abandoned (its late completion is never read).
// Any other failure, or the end of the window, FAILS VISIBLY (log line + <see cref="LastError"/>), never silently.
// ============================================================================

internal static class T6RetailStats
{
    /// <summary>The inflated stats size (LiveStats_DecompressStats' output; equals <see cref="T6RetailStatsImage.Size"/>).</summary>
    public const int MemorySize = 0xc400;
    /// <summary>The longest inflated class sets accepted.</summary>
    public const int MaxClassSetsBytes = 0x10000;

    /// <summary>How long a read keeps retrying a not-yet-ready platform, and how long one attempt may stay pending (milliseconds).</summary>
    public static int RetryWindowMs = 90_000, AttemptTimeoutMs = 30_000, FirstRetryMs = 500, MaxRetryMs = 8_000;

    public enum ClassSets { Pending, Found, Missing, Invalid }
    enum Phase { Idle, Stats, ClassSetsRead, Done, Failed }

    static readonly Stopwatch clock_ = Stopwatch.StartNew();
    /// <summary>Milliseconds; tests replace it.</summary>
    public static Func<long> Clock { get; set; } = () => clock_.ElapsedMilliseconds;

    static Phase phase_;
    static bool zombies_, requireClassSets_;
    static int generation_;
    static T6OnlineOp<byte[]>? op_;
    static string name_ = "";
    static long windowStart_, attemptStart_, nextAttempt_;
    static int attempt_;
    static bool noStatsFile_;

    /// <summary>The stats file name of a mode (the Demonware file names).</summary>
    public static string FileName(bool zombies) => zombies ? "zmstatsCompressed" : "mpstatsCompressed";
    public const string ClassSetsFileName = "mpClassSets";

    /// <summary>LiveStorage_DoWeHaveAllStats: every file of the read set is in.</summary>
    public static bool IsComplete => phase_ == Phase.Done && !noStatsFile_;
    public static bool IsLoaded => IsComplete;
    public static bool IsReading => phase_ is Phase.Stats or Phase.ClassSetsRead;
    public static bool Failed => phase_ == Phase.Failed;
    /// <summary>The account has no stats file at all (retail BD_NO_FILE).</summary>
    public static bool HasNoStatsFile => noStatsFile_;
    public static ClassSets ClassSetsResult { get; private set; }
    /// <summary>Why the last read failed ("" when it did not).</summary>
    public static string LastError { get; private set; } = "";
    /// <summary>The attempts made so far (tests, diagnostics).</summary>
    public static int Attempts { get; private set; }

    /// <summary>Drives the read set; call it every frame while the connected arm runs (idempotent, cheap). Under the gate only; off the gate it does nothing.
    /// A change of <paramref name="zombies"/> starts over. <paramref name="log"/> gets the progress lines (never any file bytes).</summary>
    public static void Update(IT6Online online, bool zombies, bool requireClassSets, Action<string>? log)
    {
        if (!T6RetailWire.Enabled)
            return;
        if (phase_ != Phase.Idle && (zombies_ != zombies || requireClassSets_ != requireClassSets))
            Reset();
        if (phase_ is Phase.Done or Phase.Failed)
            return;
        long now = Clock();
        if (phase_ == Phase.Idle)
        {
            zombies_ = zombies;
            requireClassSets_ = requireClassSets;
            ClassSetsResult = ClassSets.Pending;
            windowStart_ = now;
            Begin(Phase.Stats, FileName(zombies), now);
        }
        if (op_ is not null)
        {
            if (op_.IsDone)
            {
                var done = op_;
                op_ = null;
                Complete(online, done, now, log);
            }
            else if (now - attemptStart_ > AttemptTimeoutMs)
            {
                log?.Invoke($"T6 retail stats: {name_}: attempt {attempt_} did not complete in {AttemptTimeoutMs} ms; abandoned\n");
                op_ = null;
                ++generation_;   // a late completion of the abandoned attempt is ignored
                Retry(now, "the platform did not answer", log);
            }
            return;
        }
        if (now >= nextAttempt_)
            StartAttempt(online, now, log);
    }

    static void Begin(Phase phase, string name, long now)
    {
        phase_ = phase;
        name_ = name;
        attempt_ = 0;
        nextAttempt_ = now;
        windowStart_ = now;
    }

    static void StartAttempt(IT6Online online, long now, Action<string>? log)
    {
        ++attempt_;
        ++Attempts;
        attemptStart_ = now;
        log?.Invoke($"T6 retail stats: reading {name_} from the platform's online storage (read only, attempt {attempt_})\n");
        try
        {
            op_ = online.ReadUserFile(name_);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            op_ = null;
            Retry(now, "the read could not start: " + e.Message, log);
        }
    }

    static bool Retryable(OnlineResultCode code) => code is OnlineResultCode.NotSignedIn or OnlineResultCode.ServiceUnavailable or OnlineResultCode.Busy
        or OnlineResultCode.Timeout or OnlineResultCode.NetworkError or OnlineResultCode.RateLimited;

    static void Retry(long now, string why, Action<string>? log)
    {
        if (now - windowStart_ >= RetryWindowMs)
        {
            Fail($"{name_}: {why} (gave up after {attempt_} attempts in {(now - windowStart_) / 1000} s)", log);
            return;
        }
        int wait = (int)Math.Min(MaxRetryMs, (long)FirstRetryMs << Math.Min(attempt_ - 1, 10));
        nextAttempt_ = now + wait;
        log?.Invoke($"T6 retail stats: {name_}: {why}; the platform is not ready, retrying in {wait} ms\n");
    }

    static void Complete(IT6Online online, T6OnlineOp<byte[]> op, long now, Action<string>? log)
    {
        _ = online;
        if (!op.IsOk || op.Value is not { } bytes)
        {
            var result = op.Result;
            if (phase_ == Phase.ClassSetsRead && result.Code == OnlineResultCode.NotFound)
            {
                ClassSetsResult = ClassSets.Missing;   // BD_NO_FILE: "no separate class sets file", accepted
                log?.Invoke("T6 retail stats: no separate class sets file\n");
                Finish(log);
                return;
            }
            if (phase_ == Phase.Stats && result.Code == OnlineResultCode.NotFound)
            {
                noStatsFile_ = true;   // BD_NO_FILE: "no player stats file for this product"; nothing follows
                phase_ = Phase.Done;
                log?.Invoke($"T6 retail stats: {name_}: the account has no stats file; no stats are loaded (platform: {result}, platform code {result.PlatformCode})\n");
                return;
            }
            if (Retryable(result.Code))
            {
                Retry(now, $"{result.Code} {result.Message}".TrimEnd(), log);
                return;
            }
            if (phase_ == Phase.ClassSetsRead)
            {
                ClassSetsResult = ClassSets.Invalid;
                Fail($"{name_}: {result.Code} {result.Message}".TrimEnd(), log);
                return;
            }
            Fail($"{name_}: {result.Code} {result.Message}".TrimEnd(), log);
            return;
        }

        if (phase_ == Phase.Stats)
        {
            var image = T6RetailStatsImage.FromDemonwareRead(bytes, out string error);
            if (image is null)
            {
                Fail($"{name_}: {error}", log);
                return;
            }
            var memory = new byte[MemorySize];
            if (!TryDecode(image.Bytes.Span[..image.CompressedLength], zombies_, memory, out int expanded, out string decodeError))
            {
                Fail($"{name_}: {decodeError} (first bytes {Convert.ToHexString(bytes[..Math.Min(bytes.Length, 16)])})", log);
                return;
            }
            T6RetailWire.CurrentStatsImage = image;
            T6RetailWire.CurrentStatsMemory = memory;
            log?.Invoke($"T6 retail stats: {name_} read ({bytes.Length} compressed bytes, {expanded} stats bytes)\n");
            if (requireClassSets_)
            {
                Begin(Phase.ClassSetsRead, ClassSetsFileName, now);
                return;
            }
            Finish(log);
            return;
        }

        // class sets: a stream that does not inflate is Invalid (retail: the profile is not published)
        byte[]? classSets = InflateAny(bytes, MaxClassSetsBytes);
        if (classSets is null || classSets.Length < 9)
        {
            ClassSetsResult = ClassSets.Invalid;
            Fail($"{name_}: the class sets do not inflate", log);
            return;
        }
        T6RetailWire.CurrentClassSetsMemory = classSets;
        ClassSetsResult = ClassSets.Found;
        log?.Invoke($"T6 retail stats: {name_} read ({bytes.Length} bytes, {classSets.Length} inflated)\n");
        Finish(log);
    }

    static void Finish(Action<string>? log)
    {
        phase_ = Phase.Done;
        LastError = "";
        log?.Invoke("T6 retail stats: every stats file is in (LiveStorage_DoWeHaveAllStats)\n");
    }

    static void Fail(string why, Action<string>? log)
    {
        phase_ = Phase.Failed;
        op_ = null;
        LastError = why;
        T6RetailWire.CurrentStatsImage = null;
        T6RetailWire.CurrentStatsMemory = null;
        T6RetailWire.CurrentClassSetsMemory = null;
        log?.Invoke($"T6 retail stats: FAILED ({why}); the stats UI shows no stats and a retail join will abort\n");
    }

    /// <summary>Forgets the read stats (sign out / leaving the platform); a read still in flight is dropped (its completion is ignored).</summary>
    public static void Reset()
    {
        ++generation_;
        phase_ = Phase.Idle;
        op_ = null;
        noStatsFile_ = false;
        ClassSetsResult = ClassSets.Pending;
        LastError = "";
        T6RetailWire.CurrentStatsImage = null;
        T6RetailWire.CurrentStatsMemory = null;
        T6RetailWire.CurrentClassSetsMemory = null;
    }
    /// <summary>Retail FinishStatsDownload rejects an expansion shorter than this (recomp cl_online_storage.cpp:283, "expandedSize &lt; 9").</summary>
    public const int MinExpandedSize = 9;
    /// <summary>ClientStatsDownload::expanded (recomp cl_online_storage.cpp:72, uchar expanded[0x20000]): the most Com_DecompressWithZLib may produce.</summary>
    public const int ExpandedCapacity = 0x20000;
    /// <summary>parityTrailerMagic (recomp cl_online_storage.cpp:129): the last word of an expanded image that carries a stats size trailer.</summary>
    public const uint ParityTrailerMagic = 0x11292012;

    /// <summary>The product the last read was for (zombies = sSessionModeState bit 0x10); the stats decode checks the stats' product flag against it.</summary>
    public static bool ZombiesRead => zombies_;

    /// <summary>ReadStatsTrailerWord (recomp cl_online_storage.cpp:98): four bytes, little endian.</summary>
    static uint TrailerWord(ReadOnlySpan<byte> bytes) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes);

    static readonly uint[] CrcTable = BuildCrcTable();

    static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; ++i)
        {
            uint c = i;
            for (int k = 0; k < 8; ++k)
                c = (c & 1) != 0 ? 0xedb88320u ^ (c >> 1) : c >> 1;
            table[i] = c;
        }
        return table;
    }

    /// <summary>Com_BlockChecksum32 (retail 0050a210, recomp Engine/src/CIL_library/source_part31.cpp:995): CRC-32 (reflected 0xedb88320), seed 0xffffffff, result inverted.</summary>
    internal static uint BlockChecksum32(ReadOnlySpan<byte> data)
    {
        uint c = 0xffffffffu;
        foreach (byte b in data)
            c = (c >> 8) ^ CrcTable[(b ^ c) & 0xff];
        return ~c;
    }

    /// <summary>LiveStats_ValidateChecksum (retail 007dfe00, recomp Engine/src/live_stats/source_part03.cpp:794) over a stats body of <paramref name="length"/> bytes:
    /// the first word equals LiveStats_ChecksumGamerStats (007dbf40, source_part01.cpp:345) = Com_BlockChecksum32(buffer + 4, ddlSize - 4).
    /// NOT PORTED: ddlSize is the stats DDL's size for the version in the header (byte swapped word at +4, looked up in ddl_*/stats.ddl, then stats_archive.ddl);
    /// without the DDL here the body length stands in for it (equal for the current DDL: a real MP account has 49410 bytes, DDL 244).</summary>
    internal static bool ValidateChecksum(ReadOnlySpan<byte> stats, int length) => length >= 8 && TrailerWord(stats) == BlockChecksum32(stats[4..length]);

    /// <summary>
    /// FinishStatsDownload (recomp cl_online_storage.cpp:266, retail t6mp) + CheckStatsImage (cl_online_storage.cpp:127), minus the DDL header check:
    ///  * Com_DecompressWithZLib(compressed, size, expanded, 0x20000); fewer than 9 bytes = rejected;
    ///  * the image may end in a parity trailer: when the length is a multiple of 4 and its last word is <see cref="ParityTrailerMagic"/>, the word before
    ///    it is the stats size (0 when it exceeds length - 8); otherwise the stats size is the whole expansion;
    ///  * statsSize &lt; 9 or &gt; 0xc400 (sizeof persistentStats::statsBuffer = 50176), the product flag (byte 8: 2 = ranked/MP, 8 = zombies; the other product's
    ///    bit set is rejected) or LiveStats_ValidateChecksum failing = rejected;
    ///  * <paramref name="memory"/> (0xc400 bytes) receives the first statsSize bytes, the rest zero (memset(stats + statsSize, 0, capacity - statsSize)).
    /// NOT PORTED (needs the DDL files): DDL_ValidateHeader against ddl_mp/stats.ddl + stats_archive.ddl (ddl_zm for zombies), and the DDL size by version in the checksum.
    /// </summary>
    internal static bool TryDecode(ReadOnlySpan<byte> compressed, bool zombies, Span<byte> memory, out int statsSize, out string error)
    {
        statsSize = 0;
        if (memory.Length < MemorySize)
        {
            error = "the stats buffer is too small";
            return false;
        }
        byte[]? expandedBytes = InflateAny(compressed, ExpandedCapacity);
        if (expandedBytes is null || expandedBytes.Length < MinExpandedSize)
        {
            error = $"the image does not inflate (Com_DecompressWithZLib: {(expandedBytes?.Length ?? 0)} bytes, at least {MinExpandedSize} and at most {ExpandedCapacity} expected)";
            return false;
        }
        int expandedSize = expandedBytes.Length;
        uint size = (uint)expandedSize;
        if ((expandedSize & 3) == 0 && TrailerWord(expandedBytes.AsSpan(expandedSize - 4)) == ParityTrailerMagic)
        {
            size = TrailerWord(expandedBytes.AsSpan(expandedSize - 8));
            if (size > (uint)(expandedSize - 8))
                size = 0;
        }
        const byte RankedStats = 2, ZombiesStats = 8;
        if (size < 9 || size > MemorySize || (expandedBytes[8] & (zombies ? RankedStats : ZombiesStats)) != 0 || !ValidateChecksum(expandedBytes, (int)size))
        {
            error = $"the stats failed size, product or checksum validation (expanded {expandedSize}, stats size {size}, flags {expandedBytes[8]:x2}, zombies {zombies})";
            return false;
        }
        memory[..MemorySize].Clear();
        expandedBytes.AsSpan(0, (int)size).CopyTo(memory);
        statsSize = (int)size;
        error = "";
        return true;
    }

    /// <summary>A raw deflate stream inflated to at most <paramref name="limit"/> bytes; null when it is not one or is longer.</summary>
    internal static byte[]? InflateAny(ReadOnlySpan<byte> data, int limit)
    {
        try
        {
            using var input = new MemoryStream(data.ToArray(), writable: false);
            using var inflate = new DeflateStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            byte[] chunk = new byte[4096];
            int n;
            while ((n = inflate.Read(chunk, 0, chunk.Length)) > 0)
            {
                output.Write(chunk, 0, n);
                if (output.Length > limit)
                    return null;
            }
            return output.ToArray();
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }
}
