using Ferrite.Managed;

namespace T6.Content.LuiCod;

// ============================================================================
// T6RetailWire: the ONE game-side gate for talking to retail servers, and the safety guards that hang off it.
//
//   Enabled  = the Connections service of this process is routed (not a fallback) to the retail platform (DEMONWARE). Default false.
//              Decided once at engine online install (ConfigureFromEngine, T6Client.cs); tests and harnesses use Override.
//
// Ferrite-to-Ferrite behaviour is byte-identical while Enabled is false: every guard below is an `if (T6RetailWire.Enabled)` branch that
// the false case never enters. Under the gate the following must hold before ANY retail traffic (critique items C2, C3, H4, H7, M7):
//   * the stats image sent to a server is a T6RetailStatsImage (only a Demonware read can make one), never a zero or local-profile image;
//   * the raw UDP `connect <ip:port>` path is refused (it fabricates an identity and a local stats image);
//   * the platform datagram uses the platform's datagram cap and never the FE FF FF FF fragment marker nor a reliable lane;
//   * the retail stats upload stand-in (LiveStorage_UploadStats) sends nothing;
//   * only the outgoing commands listed below may leave; everything else is blocked and logged.
// ============================================================================

/// <summary>The gate and the outgoing-command allowlist. Process-wide (the routing is fixed per process).</summary>
internal static class T6RetailWire
{
    /// <summary>The canonical platform name of the retail online platform (OnlineDemonware).</summary>
    public const string RetailPlatform = "DEMONWARE";

    static volatile bool enabled_;
    static int overrideDepth_;

    /// <summary>True only when Connections is routed to the retail platform. Default false.</summary>
    public static bool Enabled => enabled_;

    /// <summary>True when <paramref name="platformName"/> is the retail platform.</summary>
    public static bool IsRetailPlatformName(string? platformName) => string.Equals(platformName, RetailPlatform, StringComparison.OrdinalIgnoreCase);

    /// <summary>Sets the gate from the Connections platform name ("" / null / anything else = off). Ignored while an <see cref="Override"/> is active.</summary>
    public static void Configure(string? connectionsPlatform)
    {
        if (Volatile.Read(ref overrideDepth_) != 0)
            return;
        enabled_ = IsRetailPlatformName(connectionsPlatform);
    }

    /// <summary>Reads the engine's routing: on only when the Connections binding is available, not a fallback, and names the retail platform.</summary>
    public static void ConfigureFromEngine()
    {
        try
        {
            var binding = OnlineServices.GetBinding(OnlineService.Connections);
            Configure(binding.IsAvailable && !binding.UsedFallback ? binding.Platform : "");
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Configure("");   // an unreadable routing is never retail
        }
    }

    /// <summary>Forces the gate for a test or harness; dispose restores the previous value.</summary>
    public static IDisposable Override(bool enabled) => new OverrideScope(enabled);

    sealed class OverrideScope : IDisposable
    {
        readonly bool previous_;
        bool disposed_;

        public OverrideScope(bool enabled)
        {
            previous_ = enabled_;
            Interlocked.Increment(ref overrideDepth_);
            enabled_ = enabled;
        }

        public void Dispose()
        {
            if (disposed_)
                return;
            disposed_ = true;
            enabled_ = previous_;
            Interlocked.Decrement(ref overrideDepth_);
        }
    }

    // ---- logging -------------------------------------------------------------------------------------------------------------------

    /// <summary>Where the guards report (null: stderr). A line ends with a newline.</summary>
    public static Action<string>? Log { get; set; }

    static void Say(string text)
    {
        if (Log is { } log)
            log(text);
        else
            Console.Error.Write(text);
    }

    // ---- the stats image the connect flow may send (critique C2) -----------------------------------------------------------------------

    /// <summary>The image the retail connect flow uploads; set by the online layer when the Demonware storage read of the account's stats completes (null = none read).</summary>
    public static T6RetailStatsImage? CurrentStatsImage { get; set; }

    /// <summary>The same stats inflated (LiveStats_DecompressStats): the in-memory stats the profile / stats UI shows under the retail wire. Set only by T6RetailStats together with <see cref="CurrentStatsImage"/>.</summary>
    public static byte[]? CurrentStatsMemory { get; set; }

    /// <summary>The inflated class sets file (mpClassSets) read from the platform, or null (not read / missing). Set only by T6RetailStats.</summary>
    public static byte[]? CurrentClassSetsMemory { get; set; }

    // ---- the outgoing allowlist (critique H4) ------------------------------------------------------------------------------------------

    /// <summary>Connectionless commands (the first word after the 0xFFFFFFFF marker) a client may send to a retail server. Compared case-insensitively.</summary>
    static readonly string[] AllowedOob =
    [
        "getchallenge",   // T6NetClientEndpoint.CheckForResend, state Connecting (Net/T6NetConnect.cs: T6NetOob.Print "getchallenge")
        "connect",        // T6NetClientEndpoint.CheckForResend, state Challenging (BuildConnectText: connect "<info>")
        "stats",          // T6NetClientEndpoint.CheckForResend, state SendingStats: the stats packets of the Demonware-read image (T6StatsUplinkClient.BuildPacket)
        "steamAuth",      // T6NetClientEndpoint.SendSteamAuth, the reply to the server's steamAuthReq (CL_AuthRequestPacket)
        "RA",             // T6NetClientEndpoint.ReliableBundle: the "RA %i" acknowledge of a reliable connectionless bundle (CL_ConnectionlessPacket 004df640, recomp cl_main.cpp:712); a pure counter byte, no data
    ];

    /// <summary>Reliable client commands (the first token of the command line) a client may send once connected. Compared case-insensitively.</summary>
    static readonly string[] AllowedClientCommands =
    [
        "disconnect",     // T6NetClientEndpoint.Disconnect (Net/T6NetConnect.cs: Uplink.AddReliableCommand("disconnect")): leaving cleanly
        "userinfo",       // the userinfo update the server's dispatcher takes (Server/T6NetServerHost.cs: Register "userinfo"), needed to be a valid client
        "mr",             // menu response (team / class choice): T6ClientConnection.ILuiCodClientCommands.AddReliableCommand -> T6NetClientLink.CL_AddReliableCommand; server GCmds.cs "mr"
        "follownext",     // spectator cycling: server GCmds.cs ClientCommand "follownext" (read-only)
        "followprev",     // spectator cycling: server GCmds.cs ClientCommand "followprev" (read-only)
    ];

    /// <summary>Counts of blocked sends (tests, diagnostics).</summary>
    public static long BlockedOob, BlockedClientCommands, BlockedOversize, StatsUploadSuppressedCount;

    /// <summary>True when a connectionless command may leave. Off the gate everything is allowed; on it only <see cref="AllowedOob"/>. A blocked send is logged.</summary>
    public static bool AllowOutgoingOob(ReadOnlySpan<byte> payload)
    {
        if (!Enabled)
            return true;
        int end = 0;
        while (end < payload.Length && payload[end] != 0 && payload[end] != (byte)' ' && payload[end] != (byte)'\n')
            ++end;
        string word = System.Text.Encoding.Latin1.GetString(payload[..end]);
        foreach (string allowed in AllowedOob)
            if (string.Equals(word, allowed, StringComparison.OrdinalIgnoreCase))
                return true;
        ++BlockedOob;
        Say($"T6 retail guard: blocked outgoing connectionless command '{Clip(word)}' (not on the join-path allowlist)\n");
        return false;
    }

    /// <summary>True when a reliable client command line may leave (see <see cref="AllowedClientCommands"/>). Off the gate everything is allowed. A blocked command is logged.</summary>
    public static bool AllowOutgoingClientCommand(string line)
    {
        if (!Enabled)
            return true;
        string trimmed = line.TrimStart();
        int end = 0;
        while (end < trimmed.Length && trimmed[end] != ' ' && trimmed[end] != '\t')
            ++end;
        string word = trimmed[..end];
        foreach (string allowed in AllowedClientCommands)
            if (string.Equals(word, allowed, StringComparison.OrdinalIgnoreCase))
                return true;
        ++BlockedClientCommands;
        Say($"T6 retail guard: blocked outgoing client command '{Clip(word)}' (not on the allowlist; it could write results or stats server side)\n");
        return false;
    }

    /// <summary>Reports a refused oversize datagram (no fragment marker, no reliable lane on the retail wire).</summary>
    public static void ReportOversize(int length, int limit)
    {
        ++BlockedOversize;
        Say($"T6 retail guard: refused a {length} byte datagram (the platform carries {limit}); the FE FF FF FF fragment path is unreachable on the retail wire\n");
    }

    /// <summary>The retail LiveStorage_UploadStats stand-in calls this: it never sends anything; the first call logs.</summary>
    public static void NoteStatsUploadSuppressed()
    {
        if (++StatsUploadSuppressedCount == 1)
            Say("T6 retail guard: the stats upload to the retail service is disabled; nothing is sent\n");
    }

    static string Clip(string text) => text.Length <= 32 ? text : text[..32] + "...";
}

/// <summary>
/// The compressed stats image (<see cref="T6RetailStatsImage.Size"/> bytes) that the retail connect flow uploads to a dedicated server.
/// The ONLY way to obtain one is <see cref="FromDemonwareRead"/>, which the online layer's Demonware storage read (account stats, task E2b / D2)
/// calls with the bytes the service returned. Nothing else may call it: not the connect flow, not the local profile, not a test of Ferrite-to-Ferrite
/// play. The factory refuses a wrong length and an all-zero image, so a missing, empty or default image can never become one.
/// </summary>
internal sealed class T6RetailStatsImage
{
    /// <summary>LiveStats_CompressStats' output size (0xc400); equals T6StatsUplinkClient.BufferSize.</summary>
    public const int Size = 0xc400;

    readonly byte[] bytes_;

    T6RetailStatsImage(byte[] bytes, int compressedLength)
    {
        bytes_ = bytes;
        CompressedLength = compressedLength;
    }

    /// <summary>The image bytes: the compressed stream zero-padded to <see cref="Size"/>, as retail's 0xc400 download buffer holds it
    /// (a copy-free view; never modify).</summary>
    public ReadOnlyMemory<byte> Bytes => bytes_;

    /// <summary>The length Demonware returned (the compressed stream; e.g. 1933 bytes for a real MP account).</summary>
    public int CompressedLength { get; }

    /// <summary>Wraps bytes the Demonware storage read returned (a copy is taken). The service returns the compressed file at its own length
    /// (retail reads it into a 0xc400 buffer: m_fileSize is the received length); it is padded to <see cref="Size"/> here. Null with
    /// <paramref name="error"/> when the read is empty, larger than the buffer, or all zero.</summary>
    internal static T6RetailStatsImage? FromDemonwareRead(ReadOnlySpan<byte> read, out string error)
    {
        if (read.Length == 0 || read.Length > Size)
        {
            error = $"the stats image is {read.Length} bytes, expected 1..{Size}";
            return null;
        }
        if (!read.ContainsAnyExcept((byte)0))
        {
            error = "the stats image is all zero";
            return null;
        }
        var padded = new byte[Size];
        read.CopyTo(padded);
        error = "";
        return new T6RetailStatsImage(padded, read.Length);
    }
}
