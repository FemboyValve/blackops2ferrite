// Standalone runner of the general XAnim tree's retail differentials; see XAnimTreeOracleTests.csproj.
//   (no argument)   every corpus, in the order below
//   --update        the viewmodel per-frame update corpus (Data/xanim.json.gz, codex/weapon-viewmodel's)
//   --setters       the viewmodel setter / restart / clone / allocator corpus (Data/xanim_setters.json.gz)
//   --lifecycle     the viewmodel accessor / tree free / construction-failure corpus (Data/xanim_lifecycle.json.gz)
//   --tree          the general tree corpus (Data/xanim_tree.json.gz: nested parents, sync nodes, complete goal
//                   weights, knobs, clears, notifies)
//   --calc          the pose corpus on generated clips (Data/xanim_calc.json.gz)
//   --delta         the root-motion corpus (Data/xanim_delta.json.gz)
//   --real          the pose corpus on retail clips (Data/xanim_real_clips.json.gz + Data/xanim_real.json.gz)
//   <Data dir>      as the last argument: where the corpora are
static string DataDirectory(string[] args)
{
    string? given = args.LastOrDefault(a => !a.StartsWith("--"));
    if (given is not null)
        return given;
    for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
    {
        string candidate = Path.Combine(dir.FullName, "Tests", "XAnimOracle", "Data");
        if (Directory.Exists(candidate))
            return candidate;
    }
    throw new DirectoryNotFoundException("Tests/XAnimOracle/Data");
}

string data = DataDirectory(args);
string[] switches = [.. args.Where(a => a.StartsWith("--"))];
bool Wanted(string name) => switches.Length == 0 || switches.Contains(name);
if (Wanted("--update"))
    TreeUpdateCorpus.Run(Path.Combine(data, "xanim.json.gz"));
if (Wanted("--setters"))
    TreeSetterCorpus.Run(Path.Combine(data, "xanim_setters.json.gz"));
if (Wanted("--lifecycle"))
    TreeLifecycleCorpus.Run(Path.Combine(data, "xanim_lifecycle.json.gz"));
if (Wanted("--tree"))
    TreeGeneralCorpus.Run(Path.Combine(data, "xanim_tree.json.gz"));
if (Wanted("--calc"))
    TreeCalcCorpus.Run(Path.Combine(data, "xanim_calc.json.gz"));
if (Wanted("--delta"))
    TreeDeltaCorpus.Run(Path.Combine(data, "xanim_delta.json.gz"));
if (Wanted("--real"))
{
    // The retail clips are the install's own data and are not committed: real_dump.sh writes them from the local install and
    // real_oracle.py the client's poses. Without them the corpus is reported as not run, never as passed.
    string clips = Path.Combine(data, "xanim_real_clips.json.gz"), poses = Path.Combine(data, "xanim_real.json.gz");
    if (File.Exists(clips) && File.Exists(poses))
        TreeRealCorpus.Run(clips, poses);
    else if (switches.Contains("--real"))
        throw new FileNotFoundException("the real-clip corpus is not present: run real_dump.sh, then real_oracle.py", clips);
    else
        Console.WriteLine("xanim real-clip corpus: NOT RUN (Data/xanim_real_clips.json.gz and Data/xanim_real.json.gz are made locally: real_dump.sh, real_oracle.py)");
}
Console.WriteLine("xanim tree oracles passed");
