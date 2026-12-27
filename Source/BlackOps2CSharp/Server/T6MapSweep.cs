using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace T6.Game;

/// <summary>
/// The map sweep (DIAGNOSTIC, not retail): every multiplayer map of the install booted headless in a process of its own
/// (`server &lt;install&gt; &lt;map&gt; --census --sweep --steam-owns-dlc --script-bots=N`: the zones, G_InitGame, the map's entities, then a bot TDM
/// through the retail bot scripts) and one row per map: the result, the first trap with its retail address, the classnames whose spawn
/// function is not ported and the omitted subsystems. One process per map keeps a map's failure (and the zone database's
/// memory) from the next one. A map passes when no trap, error or crash stopped it, the scripts joined every bot and spawned
/// it on its team with its class weapon, and the script spawned the host who then played (T6ServerFlowRig.VerifyScriptBots,
/// VerifySweepHost); with --full-match the full-match acceptance instead. The children run with --steam-owns-dlc (a test
/// double of the Steam client that owns every DLC): the DLC maps of the install are swept like an owner's; a client whose
/// platform reports no DLC answers PLATFORM_MISSINGMAP on them, as retail.
///   BlackOps2CSharpTests map-sweep &lt;install&gt; [--maps a,b,..] [--bots N] [--friends N] [--frames N] [--full-match=MINUTES]
///                                  [--timeout SECONDS] [--out DIR] [--lock DIR --lock-owner TEXT]
/// The transcripts go to DIR/&lt;map&gt;.txt, the table to DIR/sweep.md (Docs/T6MpPortBacklog.md keeps the last one). Exit code
/// 0 when every map passed. --lock names a directory mutex (mkdir is the acquire, as the lanes' build lock) taken around each
/// map and released between maps, so a sweep of half an hour shares a machine that runs one heavy process at a time.
/// </summary>
public static class T6MapSweep
{
    sealed class Row
    {
        public string Map = "";
        public string Result = "";
        public int ExitCode;
        public int Entities = -1;
        public int Frames = -1;
        public double Seconds;
        public string Stop = "";
        public string StopAt = "";
        public readonly List<string> Unported = [];
        public readonly List<string> Omitted = [];
    }

    public static int Run(string[] args)
    {
        string? install = null, outDir = null, fullMatch = null, lockDir = null;
        string lockOwner = "map-sweep";
        string[]? only = null;
        int bots = 8, friends = -1, frames = 1500, timeout = 1800;
        for (int i = 0; i < args.Length; ++i)
        {
            if (args[i] == "--maps" && i + 1 < args.Length)
                only = args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries);
            else if (args[i] == "--bots" && i + 1 < args.Length)
                bots = int.Parse(args[++i]);
            else if (args[i] == "--friends" && i + 1 < args.Length)
                friends = int.Parse(args[++i]);
            else if (args[i] == "--frames" && i + 1 < args.Length)
                frames = int.Parse(args[++i]);
            else if (args[i] == "--timeout" && i + 1 < args.Length)
                timeout = int.Parse(args[++i]);
            else if (args[i] == "--out" && i + 1 < args.Length)
                outDir = args[++i];
            else if (args[i] == "--lock" && i + 1 < args.Length)
                lockDir = args[++i];
            else if (args[i] == "--lock-owner" && i + 1 < args.Length)
                lockOwner = args[++i];
            else if (args[i].StartsWith("--full-match=", StringComparison.Ordinal))
                fullMatch = args[i];
            else if (install == null)
                install = args[i];
            else
                return Usage();
        }
        if (install == null || bots is < 1 or > 17)
            return Usage();
        if (friends < 0)
            friends = (bots - 1) / 2;                       // the host is one of its team: 8 bots are 4 against 5 minus the host
        outDir ??= Path.Combine(Path.GetTempPath(), "t6-map-sweep");
        Directory.CreateDirectory(outDir);
        string[] maps = only ?? Maps(install);
        if (maps.Length == 0)
        {
            Console.Error.WriteLine($"map-sweep: no mp_*.ff level zone under {Path.Combine(install, "zone", "all")}");
            return 2;
        }
        string exe = Environment.ProcessPath ?? throw new InvalidOperationException("map-sweep: no process path");
        var rows = new List<Row>();
        foreach (string map in maps)
        {
            Row row;
            string? owner = lockDir == null ? null : AcquireLock(lockDir, lockOwner);
            try
            {
                row = RunMap(exe, install, map, bots, friends, frames, fullMatch, timeout, outDir);
            }
            finally
            {
                if (lockDir != null)
                    ReleaseLock(lockDir, owner!);
            }
            rows.Add(row);
            Console.WriteLine($"{row.Map,-18} {row.Result,-8} {row.Seconds,6:F0} s  entities {row.Entities,4}  frames {row.Frames,5}  {row.Stop}");
            File.WriteAllText(Path.Combine(outDir, "sweep.md"), Table(rows, bots, friends, frames, fullMatch));
        }
        Console.WriteLine();
        Console.Write(Table(rows, bots, friends, frames, fullMatch));
        Console.WriteLine($"map-sweep: {rows.Count(r => r.Result == "PASS")} of {rows.Count} maps passed; transcripts and sweep.md in {outDir}");
        return rows.All(r => r.Result == "PASS") ? 0 : 1;
    }

    /// <summary>The directory mutex: an exclusive mkdir (cmd's mkdir fails on an existing directory), then the owner file.</summary>
    static string AcquireLock(string lockDir, string owner)
    {
        string path = Path.GetFullPath(lockDir);
        while (true)
        {
            using (var mkdir = Process.Start(new ProcessStartInfo("cmd.exe") { ArgumentList = { "/c", "mkdir", path }, UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true })!)
            {
                mkdir.StandardError.ReadToEnd();
                mkdir.WaitForExit();
                if (mkdir.ExitCode == 0)
                    break;
            }
            Thread.Sleep(5000);
        }
        string text = $"{owner} {DateTime.Now:O}\n";
        File.WriteAllText(Path.Combine(path, "owner"), text);
        return text;
    }

    static void ReleaseLock(string lockDir, string owner)
    {
        string path = Path.GetFullPath(lockDir);
        string file = Path.Combine(path, "owner");
        if (File.Exists(file) && File.ReadAllText(file) == owner)
            Directory.Delete(path, recursive: true);
        else
            Console.Error.WriteLine($"map-sweep: the lock {path} is no longer this sweep's; left alone");
    }

    static int Usage()
    {
        Console.Error.WriteLine("usage: map-sweep <install> [--maps a,b,..] [--bots N] [--friends N] [--frames N] [--full-match=MINUTES] [--timeout SECONDS] [--out DIR] [--lock DIR --lock-owner TEXT]");
        return 2;
    }

    /// <summary>
    /// The install's multiplayer levels: zone/all/mp_*.ff that has a level (a clip map), told by the zone's name: the load
    /// zones of a level end in "_load" and the shared zones are not "mp_&lt;level&gt;" names a `map` command takes.
    /// </summary>
    public static string[] Maps(string install)
    {
        string zones = Path.Combine(install, "zone", "all");
        if (!Directory.Exists(zones))
            return [];
        return [.. Directory.EnumerateFiles(zones, "mp_*.ff")
            .Select(f => Path.GetFileNameWithoutExtension(f).ToLowerInvariant())
            .Where(n => !n.EndsWith("_load", StringComparison.Ordinal) && !n.EndsWith("_patch", StringComparison.Ordinal) && n != "mp_patch")
            .OrderBy(n => n, StringComparer.Ordinal)];
    }

    static Row RunMap(string exe, string install, string map, int bots, int friends, int frames, string? fullMatch, int timeout, string outDir)
    {
        var row = new Row { Map = map };
        string transcript = Path.Combine(outDir, map + ".txt");
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string a in (string[])["server", install, map, "--census", "--sweep", "--steam-owns-dlc", $"--script-bots={bots}", $"--script-bot-friends={friends}", "--frames", frames.ToString()])
            psi.ArgumentList.Add(a);
        if (fullMatch != null)
            psi.ArgumentList.Add(fullMatch);
        var lines = new List<string>();
        var errors = new List<string>();
        var watch = Stopwatch.StartNew();
        using var process = new Process { StartInfo = psi };
        process.OutputDataReceived += (_, e) => { if (e.Data != null) lock (lines) lines.Add(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (errors) errors.Add(e.Data); };
        process.Start();
        try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (InvalidOperationException) { }
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        bool exited = process.WaitForExit(timeout * 1000);
        if (!exited)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            process.WaitForExit();
        }
        else
            process.WaitForExit();                          // drains the redirected streams
        row.Seconds = watch.Elapsed.TotalSeconds;
        row.ExitCode = exited ? process.ExitCode : -1;
        // The bullet / perception diagnostics of a full match are megabytes: the transcript keeps the lines a reader needs.
        File.WriteAllLines(transcript, lines.Where(l => !l.StartsWith("bullet segment:", StringComparison.Ordinal)).Concat(errors.Select(e => "stderr: " + e)));
        Parse(row, lines, errors, exited, timeout);
        return row;
    }

    static readonly Regex s_census = new(@"^census\s+(\d+) (\S+) \| (.*)$", RegexOptions.Compiled);
    static readonly Regex s_initDone = new(@"^G_InitGame done: level\.time (-?\d+), (\d+) entities", RegexOptions.Compiled);
    static readonly Regex s_frames = new(@"^(\d+) executed frames", RegexOptions.Compiled);
    static readonly Regex s_frame = new(@"^\s+at (\S+?)\(.*?\)(?: in (.*):line (\d+))?", RegexOptions.Compiled);

    static void Parse(Row row, List<string> lines, List<string> errors, bool exited, int timeout)
    {
        for (int i = 0; i < lines.Count; ++i)
        {
            string l = lines[i];
            Match m;
            if ((m = s_census.Match(l)).Success)
            {
                if (m.Groups[3].Value.StartsWith("unported", StringComparison.Ordinal))
                    row.Unported.Add($"{m.Groups[2].Value} x{m.Groups[1].Value}");
            }
            else if ((m = s_initDone.Match(l)).Success)
                row.Entities = int.Parse(m.Groups[2].Value);
            else if ((m = s_frames.Match(l)).Success)
                row.Frames = int.Parse(m.Groups[1].Value);
            else if (l.StartsWith("omitted ", StringComparison.Ordinal))
                row.Omitted.Add(l["omitted ".Length..]);
            else if (row.Stop.Length == 0 && (l.StartsWith("STOP ", StringComparison.Ordinal) || l.StartsWith("FAIL", StringComparison.Ordinal)))
            {
                row.Stop = l;
                row.StopAt = FirstGameFrame(lines.Skip(i + 1).SelectMany(s => s.Split('\n')));
            }
        }
        if (row.Stop.Length == 0 && !exited)
            row.Stop = $"TIMEOUT after {timeout} s";
        if (row.Stop.Length == 0 && row.ExitCode != 0)
        {
            // An exception the headless host does not catch: the runtime prints it on stderr.
            string first = errors.FirstOrDefault(e => e.StartsWith("Unhandled exception", StringComparison.Ordinal)) ?? errors.FirstOrDefault() ?? $"exit code {row.ExitCode}";
            row.Stop = "CRASH " + first;
            row.StopAt = FirstGameFrame(errors);
        }
        row.Result = row.ExitCode == 0 && row.Stop.Length == 0 ? "PASS"
            : row.Entities < 0 ? "BOOT"                     // before G_InitGame returned: the zones, the scripts or the map's entities
            : "MATCH";                                      // in the frames (or the acceptance after them)
    }

    /// <summary>The innermost stack frame with a source position ("Method File.cs:line").</summary>
    static string FirstGameFrame(IEnumerable<string> stack)
    {
        foreach (string l in stack)
        {
            Match m = s_frame.Match(l);
            if (!m.Success)
                continue;
            string method = m.Groups[1].Value;
            int dot = method.LastIndexOf('.');
            if (dot >= 0)
                method = method[(dot + 1)..];
            if (method is "Trap" or "Com_Error" or "PortTrap")
                continue;
            return m.Groups[2].Success ? $"{method} {Path.GetFileName(m.Groups[2].Value)}:{m.Groups[3].Value}" : method;
        }
        return "";
    }

    static string Cell(string s) => s.Replace("|", "\\|").Replace("\r", "").Replace("\n", " ");

    static string Table(List<Row> rows, int bots, int friends, int frames, string? fullMatch)
    {
        var sb = new StringBuilder();
        sb.Append($"`map-sweep`: {bots} script bots ({friends} friends), {(fullMatch != null ? fullMatch : $"{frames} frames")}; {rows.Count(r => r.Result == "PASS")} of {rows.Count} maps pass.\n\n");
        sb.Append("| Map | Result | Entities | Frames | First stop | At | Unported spawn classes |\n|---|---|---|---|---|---|---|\n");
        foreach (Row r in rows)
        {
            string stop = r.Stop.Length > 220 ? r.Stop[..220] + "..." : r.Stop;
            sb.Append($"| {r.Map} | {r.Result} | {(r.Entities < 0 ? "" : r.Entities.ToString())} | {(r.Frames < 0 ? "" : r.Frames.ToString())} | {Cell(stop)} | {Cell(r.StopAt)} | {Cell(string.Join(", ", r.Unported))} |\n");
        }
        var omitted = rows.SelectMany(r => r.Omitted.Distinct().Select(o => (o, r.Map))).GroupBy(x => x.o).OrderByDescending(g => g.Count()).ToList();
        if (omitted.Count != 0)
        {
            sb.Append("\nOmitted subsystems reached (maps):\n\n");
            foreach (var g in omitted)
                sb.Append($"- {g.Key} ({g.Count()})\n");
        }
        return sb.ToString();
    }
}
