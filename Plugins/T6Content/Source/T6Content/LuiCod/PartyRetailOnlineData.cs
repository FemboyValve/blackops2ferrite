using Ferrite.Managed;

namespace T6.Content.LuiCod;

// ============================================================================
// Retail wire: the connected arm's publisher-file read (T6RetailOnlineData.cs) and what retail does with it (LiveStorage_ProcessOnlineWAD 007f12b0, recomp
// Engine/src/CIL_library/source_part83.cpp:678-790): the WAD's playlists replace the local playlists_mp.info, and playlist_versionNum is the "version" line of that file
// (Game/Client/src/UI/ui_playlists.cpp:2092), the PLAYLIST_VERSION of the search query (cl_session_search.cpp:173) and of the lobby (cl_party_frame.cpp:1765).
// ============================================================================
internal static partial class LuiCodParty
{
    /// <summary>
    /// Per Live frame while connected (state 10): reads the FFOTD and the online WAD once and installs the playlists. Off the gate nothing happens.
    /// </summary>
    static void Live_RetailOnlineDataArm_NotRetail()
    {
        var e = E;
        if (!T6RetailWire.Enabled || e.liveOnline_notRetail?.Online is not { } online)
            return;
        bool zombies = e.ModeProfile.IsZombies;
        if (!T6RetailOnlineData.IsDone)
        {
            T6RetailOnlineData.Update(online, zombies, Live_Log_Raw);
            if (!T6RetailOnlineData.IsDone || T6RetailOnlineData.Wad is not { } wad)
                return;
            if (!LuiCodPlaylists.InstallRetail(wad, zombies))
                Live_Log("the online WAD's playlists could not be installed");
        }
    }

    /// <summary>
    /// playlist_versionNum for a search / lobby. Retail: the "version" line of the playlist file (the online WAD's). NOT RETAIL (Ferrite wire): the SHA-256 prefix of the local file.
    /// </summary>
    internal static uint PlaylistVersionOf(T6PlaylistUi ui) =>
        T6RetailWire.Enabled ? unchecked((uint)ui.Playlists.VersionNumber) : ui.Playlists.FileHash;
}

internal static partial class LuiCodParty
{
    static readonly Dictionary<string, string> s_onlineTrace = new(StringComparer.Ordinal);

    /// <summary>
    /// INFO trace of the online checks the main lobby's PUBLIC MATCH handler makes (CoD.MainLobby.OnlinePlayAvailable and the handler of ui_mp/t6/zombie mainlobby.lua): the call and its answer, printed
    /// when the answer for that key changes. On the retail wire or with T6_ONLINE_TRACE=1; otherwise nothing.
    /// </summary>
    internal static void OnlineTrace(string key, string answer)
    {
        if (!T6RetailWire.Enabled && Environment.GetEnvironmentVariable("T6_ONLINE_TRACE") != "1")
            return;
        if (OnlineTraceEveryCallActive)
        {
            LuiCodSeam.Print($"T6 online trace (call): {key} -> {answer}\n");
            return;
        }
        if (s_onlineTrace.TryGetValue(key, out string? last) && last == answer)
            return;
        s_onlineTrace[key] = answer;
        LuiCodSeam.Print($"T6 online trace: {key} -> {answer}\n");
    }

    static long s_traceEveryCallUntil;

    /// <summary>
    /// Scripted UI click support (NOT RETAIL: the T6 UI script): for the next <paramref name="milliseconds"/> OnlineTrace logs EVERY call, not only a changed answer, so a handler that
    /// ran and got the same answers as before still shows up.
    /// </summary>
    internal static void OnlineTraceEveryCall(int milliseconds) =>
        s_traceEveryCallUntil = Environment.TickCount64 + milliseconds;

    internal static bool OnlineTraceEveryCallActive => Environment.TickCount64 < s_traceEveryCallUntil;
    /// <summary>
    /// Opt-in (env T6_DUMP_ONLINE_PLAYLISTS=&lt;directory&gt;): writes the online WAD's playlist entry as online_&lt;file name&gt; for offline tests. Never writes inside the repository unless the
    /// directory is chosen there; no network, read only data.
    /// </summary>
    internal static void DumpOnlinePlaylists(T6RetailWadEntry entry)
    {
        string? directory = Environment.GetEnvironmentVariable("T6_DUMP_ONLINE_PLAYLISTS");
        if (string.IsNullOrEmpty(directory))
            return;
        try
        {
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, "online_" + entry.Name);
            File.WriteAllBytes(path, entry.Data);
            Live_Log($"dumped the online {entry.Name} ({entry.Data.Length} bytes) to {path}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Live_Log($"could not dump the online {entry.Name}: {e.Message}");
        }
    }
}
