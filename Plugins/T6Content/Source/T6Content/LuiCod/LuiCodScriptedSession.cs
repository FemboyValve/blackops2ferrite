using System.Globalization;
using System.Text;
using T6.Content.Hks;
using HL = T6.Content.Hks.HL;

namespace T6.Content.LuiCod;

// ============================================================================
// NOT RETAIL: a scripted player for unattended runs of the client (the live process and the headless harnesses). It feeds the
// LUI host the same events a person's devices produce, through the host's own entry points (CL_KeyEvent, CL_MouseEvent, the
// console's Cbuf_AddText), from inside the client frame: no OS input is injected and the window needs no focus.
//
// The script is text, one step per line (`#` starts a comment):
//   until text <TEXT> [ms]      wait until an element showing TEXT is visible (default limit 120000 ms)
//   until notext <TEXT> [ms]    wait until no visible element shows TEXT
//   until state <N> [ms]        wait until clientUIActives[0].connectionState is N (0 front end, 10 in game)
//   until menu <N> [ms]         wait until uiInfoArray[0].currentMenuType (the uiMenuCommand_t UI_SetActiveMenu last set) is N
//                               (decimal or 0x hex: 1 MainMenu, 0x14 the system-link game lobby "PrivateLocalGameLobby")
//   until dvar <NAME> <VALUE> [ms]
//   wait <ms>                   wait real time
//   frames <N>                  wait client frames
//   touch <path>                creates (or empties) the file: the signal of the engine's --screenshot-trigger
//   key <NAME>                  a key press and its release one frame later (Key_StringToKeynum names: ENTER, ESCAPE,
//                               UPARROW, DOWNARROW, TAB, F1, a character; or 0xNN)
//   click <TEXT>                the mouse moves onto the element showing TEXT, then MOUSE1 down and up on the next frames
//   hover <TEXT>                the mouse moves onto the element showing TEXT (the focus follows it)
//   cmd <console line>          Cbuf_AddText
//   dump                        logs the visible texts with their rectangles
//   menus                       logs the menus under the LUI roots with their input / mouse disabled flags (also logged at each click)
//   watch <Menu>                logs each tick the menu's flags change (m_inputDisabled / occluded), with the engine events begun and the last Lua C calls in between
//   dvars <NAME> [NAME...]      logs the dvars' displayable values
//   log <message>
//   quit                        the host's quit (Com_Quit_f's engine shutdown)
//   hold <NAME> / release <NAME>  a key press without its release / the release alone (a held +activate, +attack)
// Gameplay input (what a person's movement keys and mouse produce; the host's input layer reads it into its command):
//   move <forward> <right> <N>  the movement axes (-1..1) held for N client frames, then released
//   look <yawLeft> <pitchDown>  one frame's view change in degrees
//   face <X> <Y> [Z]            one frame's view change that turns the view to the point (Z: also its pitch from the eye)
//   goto <X> <Y> [radius] [ms]  walks to the point: turns toward it and holds forward until within radius (default 16)
//   route <X> <Y> [radius] [ms] walks the host's route to the point (Route: waypoints), then to the point as goto
//   pos                         logs the local player's origin and view (the host's PlayerPose)
//   state [FILTER]              logs the host's game-state description (GameState): the local player, or the entities FILTER names
//   until probe <KEY> <VALUE> [ms]  waits until the host's Probe(KEY) displays VALUE
//   until pose <X> <Y> <Z> <PITCH> <YAW> [units] [ms]  waits until the local player's origin is within units (default 2) of the
//                               point on each axis and its view within 0.5 degrees of PITCH / YAW (the host's PlayerPose)
//   fight <KEY> <ms> [BUTTON [CLOSE]]  for ms: each frame turns the view to the point Probe(KEY) displays ("X Y Z";
//                               anything else is no target) and, while there is one, presses and releases BUTTON (default
//                               MOUSE1; V is +melee) on alternate frames; with CLOSE, holds forward while the target is
//                               farther than CLOSE units (0: never; negative: backs off while nearer than -CLOSE); with RANGE, works the button only within RANGE units
//                               A last word stop:<KEY2>=<VALUE> (or stop:<KEY2>!=<VALUE>) ends the step early, released, once Probe(KEY2)
//                               displays VALUE (or anything else): fight until a power-up drops, walk onto it until it is taken.
// TEXT matches the element's text without regard to case; an exact match wins over a containing one, and of several the last
// in draw order (the topmost menu); TEXT#n names the n-th exact match in draw order instead. A step that runs out of time logs FAIL with the visible texts and quits.
// ============================================================================
internal sealed class LuiCodScriptedSession
{
    readonly record struct Step(int Line, string Verb, string Argument);
    internal readonly record struct TextElement(string Text, float Left, float Top, float Right, float Bottom);

    readonly List<Step> steps_ = [];
    readonly Action<string> log_;
    int index_;
    int phase_;          // a step's own progress (key: 1 = release owed; click: 1 = press owed, 2 = release owed)
    int stepStartMs_ = -1;
    int framesLeft_;
    int heldKey_;

    /// <summary>The local player's origin, eye height and view (pitch down, yaw) the gameplay steps steer by.</summary>
    internal readonly record struct Pose(float X, float Y, float Z, float EyeZ, float Pitch, float Yaw);

    /// <summary>The movement axes the script holds this frame (forward / right, -1..1).</summary>
    public float MoveForward { get; private set; }
    public float MoveRight { get; private set; }
    float lookYaw_, lookPitch_;

    /// <summary>The view change the script asked for since the last call (degrees: yaw left, pitch down); taking it clears it.</summary>
    public (float YawLeft, float PitchDown) TakeLook()
    {
        var look = (lookYaw_, lookPitch_);
        lookYaw_ = lookPitch_ = 0;
        return look;
    }

    /// <summary>The host's local player pose (null when no player is in game).</summary>
    public Func<Pose?>? PlayerPose { get; set; }
    /// <summary>The host's description of the game state (the state verb's argument: empty for the local player).</summary>
    public Func<string, string>? GameState { get; set; }
    /// <summary>The host's value of a named game fact (until probe), null when it has none.</summary>
    public Func<string, string?>? Probe { get; set; }
    /// <summary>The host's waypoints from the local player toward a point (route), null when it has no route.</summary>
    public Func<float, float, IReadOnlyList<(float X, float Y)>?>? Route { get; set; }
    List<(float X, float Y)>? route_;
    int routeIndex_;
    int legStartMs_;

    /// <summary>The script ran to its end (or failed and quit).</summary>
    public bool Done => index_ >= steps_.Count;
    public bool Failed { get; private set; }

    public LuiCodScriptedSession(string script, Action<string> log)
    {
        log_ = log;
        int number = 0;
        foreach (string raw in script.Split('\n'))
        {
            ++number;
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#')
                continue;
            int space = line.IndexOf(' ');
            steps_.Add(new Step(number, (space < 0 ? line : line[..space]).ToLowerInvariant(), space < 0 ? "" : line[(space + 1)..].Trim()));
        }
    }

    /// <summary>The script of the T6_UI_SCRIPT file, or null when the variable is not set.</summary>
    public static LuiCodScriptedSession? FromEnvironment(Action<string> log)
    {
        string? path = Environment.GetEnvironmentVariable("T6_UI_SCRIPT");
        if (string.IsNullOrEmpty(path))
            return null;
        log($"T6 UI script: {path} (NOT RETAIL: scripted input)");
        return new LuiCodScriptedSession(File.ReadAllText(path), log);
    }

    internal void ResetForFrontendSwitch()
    {
        // A confirmation press already admitted the transition. Its release belongs to the retired host.
        if (!Done && ((steps_[index_].Verb == "key" && phase_ == 1) ||
            (steps_[index_].Verb == "click" && phase_ == 2))) ++index_;
        phase_ = 0;
        heldKey_ = 0;
        stepStartMs_ = -1;
        framesLeft_ = -1;
    }

    /// <summary>One client frame: runs steps until one has to wait. Call before the frame's Com_Frame.</summary>
    // The ticks this script has seen (one per client frame live, one per harness frame headless): a `log` line
    // carries it, so an unattended run can relate its progress to the engine's frame index (screenshot frames).
    int ticks_;

    // NOT RETAIL diagnostic (watch verb): the first frame an element's m_inputDisabled changes, with what the engine began that frame.
    string? watchMenu_;
    string watchLast_ = "?";
    readonly List<string> watchEvents_ = [];

    void Watch(LuiCodHost host)
    {
        if (watchMenu_ == null)
            return;
        string state = DescribeMenus(host);
        int at = state.IndexOf("Menu." + watchMenu_ + "[", StringComparison.Ordinal);
        string current = at < 0 ? "(absent)" : state.Substring(at, Math.Min(state.Length - at, state.IndexOf(']', at) - at + 1));
        if (current != watchLast_)
        {
            log_($"T6 UI script: watch {watchMenu_} (tick {ticks_}): {watchLast_} -> {current}; engine events since the last tick: [{string.Join(", ", watchEvents_)}]; last calls: {LuiCodCallReport.Recent(24)}");
            watchLast_ = current;
        }
        watchEvents_.Clear();
    }
    public void Tick(LuiCodHost host, int nowMs)
    {
        ++ticks_;
        Watch(host);
        for (int guard = 0; guard < 64 && index_ < steps_.Count; ++guard)
        {
            Step step = steps_[index_];
            if (stepStartMs_ < 0)
            {
                stepStartMs_ = nowMs;
                phase_ = 0;
                framesLeft_ = -1;
            }
            bool advance;
            try
            {
                advance = Run(host, step, nowMs);
            }
            catch (FormatException error)
            {
                Fail(host, step, "malformed step: " + error.Message);
                return;
            }
            if (Failed)
                return;
            if (!advance)
                return;
            ++index_;
            stepStartMs_ = -1;
            if (step.Verb is "key" or "click" or "hover" or "cmd" or "hold" or "release" or "look" or "face")
                return;   // one input per frame, as a device delivers them
        }
    }

    bool Run(LuiCodHost host, Step step, int nowMs)
    {
        switch (step.Verb)
        {
            case "log":
                log_($"T6 UI script: {step.Argument} (tick {ticks_})");
                return true;
            case "touch":
                // Creates (or empties) the file: the signal of an engine --screenshot-trigger, or any file watcher.
                File.WriteAllText(step.Argument, "");
                log_($"T6 UI script: line {step.Line} touch {step.Argument} (tick {ticks_})");
                return true;
            case "watch":
                watchMenu_ = step.Argument;
                watchLast_ = "?";
                Lui.Lui.EventTap = name => { lock (watchEvents_) watchEvents_.Add(name); };
                log_($"T6 UI script: line {step.Line} watch {step.Argument}");
                return true;
            case "menus":
                log_($"T6 UI script: line {step.Line} menus: " + DescribeMenus(host));
                return true;
            case "dump":
                log_($"T6 UI script: line {step.Line} texts (state {host.ConnectionState}, catchers 0x{host.Engine.keyCatchers:x}): " + Describe(host));
                return true;
            case "hudelems":
                log_($"T6 UI script: line {step.Line} hudelems: " + string.Join(" | ", HudElemTexts(host)));
                return true;
            case "dvars":
            {
                var values = new StringBuilder();
                using (host.Enter())
                    foreach (string name in step.Argument.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                        values.Append(' ').Append(name).Append('=').Append(host.Dvars.Dvar_FindVar(Encoding.Latin1.GetBytes(name)) is { } dvar
                            ? "'" + Encoding.Latin1.GetString(Dvars.Dvar_DisplayableValue(dvar)) + "'" : "(unregistered)");
                log_($"T6 UI script: line {step.Line} dvars{values}");
                return true;
            }
            case "cmd":
                log_($"T6 UI script: line {step.Line} cmd {step.Argument}");
                using (host.Enter())
                    host.Engine.Cmd.Cbuf_AddText(0, Encoding.Latin1.GetBytes(step.Argument + "\n"));
                return true;
            case "quit":
                log_($"T6 UI script: line {step.Line} quit");
                index_ = steps_.Count;
                using (host.Enter())
                    host.Engine.HostActions?.Shutdown();
                return false;
            case "wait":
                return nowMs - stepStartMs_ >= int.Parse(step.Argument, CultureInfo.InvariantCulture);
            case "frames":
                if (framesLeft_ < 0)
                    framesLeft_ = int.Parse(step.Argument, CultureInfo.InvariantCulture);
                return framesLeft_-- <= 0;
            case "key":
                if (phase_ == 0)
                {
                    heldKey_ = KeyNumber(step.Argument);
                    log_($"T6 UI script: line {step.Line} key {step.Argument}");
                    host.KeyEvent(heldKey_, true);
                    phase_ = 1;
                    return false;
                }
                host.KeyEvent(heldKey_, false);
                return true;
            case "click":
                return Click(host, step, nowMs, press: true);
            case "hover":
                return Click(host, step, nowMs, press: false);
            case "until":
                return Until(host, step, nowMs);
            case "hold":
            case "release":
                log_($"T6 UI script: line {step.Line} {step.Verb} {step.Argument}");
                host.KeyEvent(KeyNumber(step.Argument), step.Verb == "hold");
                return true;
            case "move":
            {
                string[] words = Words(step, 3);
                if (framesLeft_ < 0)
                {
                    framesLeft_ = int.Parse(words[2], CultureInfo.InvariantCulture);
                    MoveForward = Math.Clamp(float.Parse(words[0], CultureInfo.InvariantCulture), -1, 1);
                    MoveRight = Math.Clamp(float.Parse(words[1], CultureInfo.InvariantCulture), -1, 1);
                    log_($"T6 UI script: line {step.Line} move {MoveForward} {MoveRight} for {framesLeft_} frames");
                }
                if (framesLeft_-- > 0)
                    return false;
                MoveForward = MoveRight = 0;
                return true;
            }
            case "look":
            {
                string[] words = Words(step, 2);
                lookYaw_ += float.Parse(words[0], CultureInfo.InvariantCulture);
                lookPitch_ += float.Parse(words[1], CultureInfo.InvariantCulture);
                return true;
            }
            case "face":
            {
                string[] words = step.Argument.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (words.Length is < 2 or > 3)
                    throw new FormatException("face needs X Y [Z]");
                if (RequirePose(host, step, nowMs) is not { } pose)
                    return false;
                float x = float.Parse(words[0], CultureInfo.InvariantCulture), y = float.Parse(words[1], CultureInfo.InvariantCulture);
                lookYaw_ += YawError(pose, x, y);
                if (words.Length == 3)
                {
                    float z = float.Parse(words[2], CultureInfo.InvariantCulture);
                    float pitch = -MathF.Atan2(z - pose.EyeZ, MathF.Sqrt((x - pose.X) * (x - pose.X) + (y - pose.Y) * (y - pose.Y))) * (180f / MathF.PI);
                    lookPitch_ += pitch - pose.Pitch;
                }
                log_($"T6 UI script: line {step.Line} face {step.Argument} from {Describe(pose)}");
                return true;
            }
            case "fight":
                return Fight(host, step, nowMs);
            case "goto":
                return Goto(host, step, nowMs);
            case "route":
                return RouteStep(host, step, nowMs);
            case "pos":
                if (RequirePose(host, step, nowMs) is not { } here)
                    return false;
                log_($"T6 UI script: line {step.Line} pos {Describe(here)}");
                return true;
            case "state":
                log_($"T6 UI script: line {step.Line} state {GameState?.Invoke(step.Argument) ?? "(the host describes no game state)"}");
                return true;
            default:
                throw new FormatException($"unknown verb '{step.Verb}'");
        }
    }

    bool Click(LuiCodHost host, Step step, int nowMs, bool press)
    {
        if (phase_ == 0)
        {
            if (Find(host, step.Argument) is not { } target)
            {
                if (nowMs - stepStartMs_ >= 20000)
                    Fail(host, step, $"no visible element shows '{step.Argument}'");
                return false;
            }
            int x = (int)((target.Left + target.Right) * 0.5f), y = (int)((target.Top + target.Bottom) * 0.5f);
            log_($"T6 UI script: line {step.Line} {step.Verb} '{target.Text}' at {x},{y}");
            // Two motions: LUI's mouse-over follows a moving cursor (CL_MouseEvent forwards only a real motion).
            host.MouseMove(x - 2, y - 1, -2, -1);
            host.MouseMove(x, y, 2, 1);
            phase_ = 1;
            return !press;
        }
        if (phase_ == 1)
        {
            LuiCodParty.OnlineTraceEveryCall(3000);
            log_($"T6 UI script: line {step.Line} press: online trace logs every call for 3 s");
            log_($"T6 UI script: line {step.Line} menus at the press: " + DescribeMenus(host));
            host.MouseButton(0, true);
            phase_ = 2;
            return false;
        }
        host.MouseButton(0, false);
        return true;
    }

    bool Until(LuiCodHost host, Step step, int nowMs)
    {
        string[] words = step.Argument.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 2)
            throw new FormatException("until needs a condition");
        string kind = words[0].ToLowerInvariant();
        int limit = 120000;
        bool met;
        string what;
        switch (kind)
        {
            case "text":
            case "notext":
            {
                int end = words.Length;
                if (end > 2 && int.TryParse(words[^1], NumberStyles.None, CultureInfo.InvariantCulture, out int ms))
                {
                    limit = ms;
                    --end;
                }
                what = string.Join(' ', words[1..end]);
                met = (Find(host, what) != null) == (kind == "text");
                break;
            }
            case "hudtext":
            {
                int end = words.Length;
                if (end > 2 && int.TryParse(words[^1], NumberStyles.None, CultureInfo.InvariantCulture, out int ms))
                {
                    limit = ms;
                    --end;
                }
                what = string.Join(' ', words[1..end]);
                string wanted = what;
                met = HudElemTexts(host).Exists(t => t.Contains(wanted, StringComparison.OrdinalIgnoreCase));
                break;
            }
            case "drawtext":
            {
                // A text the client's 2D text commands drew since the last poll (hud elems, legacy HUD owner draws such as
                // the cursor hint), with the [{...}] directives and the &&1 key already replaced.
                int end = words.Length;
                if (end > 2 && int.TryParse(words[^1], NumberStyles.None, CultureInfo.InvariantCulture, out int ms))
                {
                    limit = ms;
                    --end;
                }
                what = string.Join(' ', words[1..end]);
                string wanted = what;
                using (host.Enter())
                {
                    List<string> drawn = host.Engine.hudDraw.DebugDrawnTexts ??= [];
                    string? hit = drawn.Find(t => t.Contains(wanted, StringComparison.OrdinalIgnoreCase));
                    met = hit != null;
                    if (met)
                    {
                        what += $" (drawn '{hit}')";
                        host.Engine.hudDraw.DebugDrawnTexts = null;
                    }
                    else
                    {
                        if (nowMs - stepStartMs_ >= limit)
                            log_($"T6 UI script: line {step.Line} drawtext: the last poll drew: {string.Join(" | ", drawn.Distinct())}");
                        drawn.Clear();
                    }
                }
                break;
            }
            case "state":
                if (words.Length > 2)
                    limit = int.Parse(words[2], CultureInfo.InvariantCulture);
                what = "state " + words[1];
                met = host.ConnectionState == int.Parse(words[1], CultureInfo.InvariantCulture);
                break;
            case "menu":
            {
                if (words.Length > 2)
                    limit = int.Parse(words[2], CultureInfo.InvariantCulture);
                int menu = words[1].StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                    ? int.Parse(words[1].AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)
                    : int.Parse(words[1], CultureInfo.InvariantCulture);
                int current;
                using (host.Enter())
                    current = host.Engine.currentMenuType;
                what = $"0x{menu:x}";
                met = current == menu;
                if (!met && nowMs - stepStartMs_ >= limit)
                    what += $" (is 0x{current:x})";
                break;
            }
            case "probe":
            {
                if (words.Length < 3)
                    throw new FormatException("until probe needs a key and a value");
                if (words.Length > 3)
                    limit = int.Parse(words[3], CultureInfo.InvariantCulture);
                string? value = Probe?.Invoke(words[1]);
                what = $"{words[1]} {words[2]}";
                met = value != null && string.Equals(value, words[2], StringComparison.OrdinalIgnoreCase);
                if (!met && nowMs - stepStartMs_ >= limit)
                    what += $" (is '{value ?? "(none)"}')";
                break;
            }
            case "pose":
            {
                if (words.Length is < 6 or > 8)
                    throw new FormatException("until pose needs X Y Z PITCH YAW [units] [ms]");
                float x = float.Parse(words[1], CultureInfo.InvariantCulture), y = float.Parse(words[2], CultureInfo.InvariantCulture);
                float z = float.Parse(words[3], CultureInfo.InvariantCulture);
                float pitch = float.Parse(words[4], CultureInfo.InvariantCulture), yaw = float.Parse(words[5], CultureInfo.InvariantCulture);
                float units = words.Length > 6 ? float.Parse(words[6], CultureInfo.InvariantCulture) : 2f;
                if (words.Length > 7)
                    limit = int.Parse(words[7], CultureInfo.InvariantCulture);
                what = string.Join(' ', words[1..6]);
                if (PlayerPose?.Invoke() is { } pose)
                {
                    float pitchError = MathF.IEEERemainder(pose.Pitch - pitch, 360f), yawError = MathF.IEEERemainder(pose.Yaw - yaw, 360f);
                    met = MathF.Abs(pose.X - x) <= units && MathF.Abs(pose.Y - y) <= units && MathF.Abs(pose.Z - z) <= units &&
                        MathF.Abs(pitchError) <= 0.5f && MathF.Abs(yawError) <= 0.5f;
                    if (met)
                        what += string.Create(CultureInfo.InvariantCulture, $" (at {Describe(pose)} eye {pose.EyeZ:F1})");
                    else if (nowMs - stepStartMs_ >= limit)
                        log_($"T6 UI script: line {step.Line} until pose: the player is at {Describe(pose)}");
                }
                else
                {
                    met = false;
                    if (nowMs - stepStartMs_ >= limit)
                        log_($"T6 UI script: line {step.Line} until pose: no local player pose");
                }
                break;
            }
            case "dvar":
                if (words.Length < 3)
                    throw new FormatException("until dvar needs a name and a value");
                if (words.Length > 3)
                    limit = int.Parse(words[3], CultureInfo.InvariantCulture);
                what = $"dvar {words[1]} {words[2]}";
                using (host.Enter())
                    met = host.Dvars.Dvar_FindVar(Encoding.Latin1.GetBytes(words[1])) is { } dvar &&
                        string.Equals(Encoding.Latin1.GetString(Dvars.Dvar_DisplayableValue(dvar)), words[2], StringComparison.OrdinalIgnoreCase);
                break;
            default:
                throw new FormatException($"unknown condition '{kind}'");
        }
        if (met)
        {
            log_($"T6 UI script: line {step.Line} until {kind} {what}: met after {nowMs - stepStartMs_} ms");
            return true;
        }
        if (nowMs - stepStartMs_ >= limit)
            Fail(host, step, $"'{step.Argument}' not met in {limit} ms");
        return false;
    }

    static string[] Words(Step step, int count)
    {
        string[] words = step.Argument.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length != count)
            throw new FormatException($"{step.Verb} needs {count} arguments");
        return words;
    }

    static string Describe(Pose pose) => string.Create(CultureInfo.InvariantCulture,
        $"origin {pose.X:F1} {pose.Y:F1} {pose.Z:F1} pitch {pose.Pitch:F1} yaw {pose.Yaw:F1}");

    // The yaw change (degrees, positive left) that points the view at (x, y), in (-180, 180].
    static float YawError(Pose pose, float x, float y)
    {
        float wanted = MathF.Atan2(y - pose.Y, x - pose.X) * (180f / MathF.PI);
        float error = MathF.IEEERemainder(wanted - pose.Yaw, 360f);
        return error <= -180f ? error + 360f : error;
    }

    // fight: aims at the probed point each frame (as face X Y Z) and alternates MOUSE1 down / up while a target exists.
    bool Fight(LuiCodHost host, Step step, int nowMs)
    {
        string[] words = step.Argument.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string? stop = words.Length > 0 && words[^1].StartsWith("stop:", StringComparison.Ordinal) ? words[^1][5..] : null;
        if (stop != null)
            words = words[..^1];
        if (words.Length is < 2 or > 5)
            throw new FormatException("fight needs KEY ms [BUTTON [CLOSE [RANGE]]] [stop:KEY=VALUE]");
        int limit = int.Parse(words[1], CultureInfo.InvariantCulture);
        int fire = KeyNumber(words.Length >= 3 ? words[2] : "MOUSE1");
        float close = words.Length >= 4 ? float.Parse(words[3], CultureInfo.InvariantCulture) : 0f;
        float range = words.Length == 5 ? float.Parse(words[4], CultureInfo.InvariantCulture) : 0f;
        MoveForward = 0;
        bool stopped = false;
        if (stop != null && stop.LastIndexOf('=') is var eq and > 0)
        {
            bool negate = stop[eq - 1] == '!';
            string shown = Probe?.Invoke(stop[..(negate ? eq - 1 : eq)]) ?? "";
            stopped = (shown == stop[(eq + 1)..]) != negate;
        }
        if (stopped || nowMs - stepStartMs_ >= limit)
        {
            if (phase_ == 1) host.KeyEvent(fire, false);
            phase_ = 0;
            log_($"T6 UI script: line {step.Line} fight {step.Argument}: {(stopped ? $"stopped after {nowMs - stepStartMs_} ms" : "done")}");
            return true;
        }
        if (PlayerPose?.Invoke() is not { } pose)
            return false;
        string[] target = (Probe?.Invoke(words[0]) ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (target.Length != 3)
        {
            if (phase_ == 1) { host.KeyEvent(fire, false); phase_ = 0; }
            return false;
        }
        float x = float.Parse(target[0], CultureInfo.InvariantCulture), y = float.Parse(target[1], CultureInfo.InvariantCulture);
        float z = float.Parse(target[2], CultureInfo.InvariantCulture);
        lookYaw_ += YawError(pose, x, y);
        float pitch = -MathF.Atan2(z - pose.EyeZ, MathF.Sqrt((x - pose.X) * (x - pose.X) + (y - pose.Y) * (y - pose.Y))) * (180f / MathF.PI);
        lookPitch_ += pitch - pose.Pitch;
        // CLOSE: forward is held while the target is farther than CLOSE units (2D), as a player closes in to knife.
        float distanceSq = (x - pose.X) * (x - pose.X) + (y - pose.Y) * (y - pose.Y);
        if (close > 0f && distanceSq > close * close)
            MoveForward = 1;
        // A negative CLOSE keeps the distance instead: backward is held while the target is nearer than -CLOSE units.
        if (close < 0f && distanceSq < close * close)
            MoveForward = -1;
        // RANGE: the button is only worked while the target is within RANGE units (no shots at a far target).
        if (range > 0f && distanceSq > range * range)
        {
            if (phase_ == 1) { host.KeyEvent(fire, false); phase_ = 0; }
            return false;
        }
        // MOUSE1 alternates every frame; another button is held three frames and released three (a one-frame tap of the
        // melee key can fall between the server's command samples and never show as a press edge).
        int cadence = words.Length >= 3 ? 3 : 1;
        if (++fightFrames_ % cadence == 0)
        {
            phase_ = phase_ == 1 ? 0 : 1;
            host.KeyEvent(fire, phase_ == 1);
        }
        return false;
    }

    int fightFrames_;

    Pose? RequirePose(LuiCodHost host, Step step, int nowMs)
    {
        if (PlayerPose?.Invoke() is { } pose)
            return pose;
        if (nowMs - stepStartMs_ >= 20000)
            Fail(host, step, "no local player pose (the host has no player in game)");
        return null;
    }

    // goto: per frame, the view turns toward the point (at most 30 degrees a frame) and forward is held while the point is
    // within 45 degrees of the view; done within the radius. A walk that does not arrive in time fails.
    bool Goto(LuiCodHost host, Step step, int nowMs)
    {
        string[] words = step.Argument.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length is < 2 or > 4)
            throw new FormatException("goto needs X Y [radius] [ms]");
        float x = float.Parse(words[0], CultureInfo.InvariantCulture), y = float.Parse(words[1], CultureInfo.InvariantCulture);
        float radius = words.Length > 2 ? float.Parse(words[2], CultureInfo.InvariantCulture) : 16f;
        int limit = words.Length > 3 ? int.Parse(words[3], CultureInfo.InvariantCulture) : 60000;
        if (RequirePose(host, step, nowMs) is not { } pose)
            return false;
        float dx = x - pose.X, dy = y - pose.Y;
        if (dx * dx + dy * dy <= radius * radius)
        {
            MoveForward = MoveRight = 0;
            log_($"T6 UI script: line {step.Line} goto {step.Argument}: arrived after {nowMs - stepStartMs_} ms at {Describe(pose)}");
            return true;
        }
        if (nowMs - stepStartMs_ >= limit)
        {
            MoveForward = MoveRight = 0;
            Fail(host, step, $"did not arrive in {limit} ms; at {Describe(pose)}");
            return false;
        }
        float error = YawError(pose, x, y);
        lookYaw_ += Math.Clamp(error, -30f, 30f);
        MoveForward = MathF.Abs(error) < 45f ? 1f : 0f;
        MoveRight = 0;
        return false;
    }

    // route: the host's waypoints, each walked as goto with radius 24, then the point with the step's radius. Each leg has the
    // step's time limit.
    bool RouteStep(LuiCodHost host, Step step, int nowMs)
    {
        string[] words = step.Argument.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length is < 2 or > 4)
            throw new FormatException("route needs X Y [radius] [ms]");
        float x = float.Parse(words[0], CultureInfo.InvariantCulture), y = float.Parse(words[1], CultureInfo.InvariantCulture);
        float radius = words.Length > 2 ? float.Parse(words[2], CultureInfo.InvariantCulture) : 16f;
        int limit = words.Length > 3 ? int.Parse(words[3], CultureInfo.InvariantCulture) : 60000;
        if (route_ == null)
        {
            if (RequirePose(host, step, nowMs) is null)
                return false;
            var waypoints = Route?.Invoke(x, y);
            if (waypoints == null)
            {
                Fail(host, step, "the host has no route to the point");
                return false;
            }
            route_ = [.. waypoints, (x, y)];
            routeIndex_ = 0;
            legStartMs_ = nowMs;
            log_($"T6 UI script: line {step.Line} route {step.Argument}: {route_.Count} legs " +
                string.Join(" ", route_.Select(p => string.Create(CultureInfo.InvariantCulture, $"({p.X:F0},{p.Y:F0})"))));
        }
        if (RequirePose(host, step, nowMs) is not { } pose)
            return false;
        var (tx, ty) = route_[routeIndex_];
        bool last = routeIndex_ == route_.Count - 1;
        float r = last ? radius : 24f;
        float dx = tx - pose.X, dy = ty - pose.Y;
        if (dx * dx + dy * dy <= r * r)
        {
            if (last)
            {
                MoveForward = MoveRight = 0;
                route_ = null;
                log_($"T6 UI script: line {step.Line} route {step.Argument}: arrived after {nowMs - stepStartMs_} ms at {Describe(pose)}");
                return true;
            }
            ++routeIndex_;
            legStartMs_ = nowMs;
            return false;
        }
        if (nowMs - legStartMs_ >= limit)
        {
            MoveForward = MoveRight = 0;
            route_ = null;
            Fail(host, step, string.Create(CultureInfo.InvariantCulture, $"leg {routeIndex_} to ({tx:F0},{ty:F0}) not reached in {limit} ms; at {Describe(pose)}"));
            return false;
        }
        float error = YawError(pose, tx, ty);
        lookYaw_ += Math.Clamp(error, -30f, 30f);
        MoveForward = MathF.Abs(error) < 45f ? 1f : 0f;
        MoveRight = 0;
        return false;
    }

    void Fail(LuiCodHost host, Step step, string why)
    {
        Failed = true;
        index_ = steps_.Count;
        log_($"T6 UI script: FAIL line {step.Line} ({step.Verb} {step.Argument}): {why}; state {host.ConnectionState}, catchers 0x{host.Engine.keyCatchers:x}; texts: {Describe(host)}");
        using (host.Enter())
            host.Engine.HostActions?.Shutdown();
    }

    static int KeyNumber(string name)
    {
        if (name.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return int.Parse(name[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        int key = LuiCodKeys.Key_StringToKeynum(Encoding.Latin1.GetBytes(name));
        return key > 0 ? key : throw new FormatException($"unknown key '{name}'");
    }

    string Describe(LuiCodHost host) =>
        string.Join(" | ", VisibleTexts(host).Select(t => $"{t.Text}@{(int)t.Left},{(int)t.Top},{(int)t.Right},{(int)t.Bottom}"));

    /// <summary>The server hud elems of the local client's latest snapshot (ps.hud current, then archival; type != 0), each
    /// with its label and text configstrings (0x1e8 + index) as sent, for `hudelems` and `until hudtext`. Read only.</summary>
    internal static List<string> HudElemTexts(LuiCodHost host)
    {
        var texts = new List<string>();
        if (!host.IsRunning)
            return texts;
        using (host.Enter())
        {
            LuiCodSnapshot? snap = host.Engine.cgArray?.nextSnap;
            if (snap == null)
                return texts;
            string Configstring(short index) =>
                index == 0 ? "" : Encoding.Latin1.GetString(host.Engine.gameState.Get(0x1e8 + index)).Replace("\u0015", "").Replace("\u0014", "").TrimEnd((char)0);
            foreach (LuiCodHudElem[] bank in new[] { snap.ps.hudCurrent, snap.ps.hudArchival })
                foreach (LuiCodHudElem he in bank)
                    if (he.type != 0)
                        texts.Add(string.Create(CultureInfo.InvariantCulture,
                            $"type {he.type} label '{Configstring(he.label)}' text '{Configstring(he.text)}' value {he.value} alpha {he.color >> 24}"));
        }
        return texts;
    }

    /// <summary>NOT RETAIL diagnostic (the menus verb, and logged at every click's press): the menus attached under the LUI roots with the
    /// Lua flags that make an element ignore the mouse (LUI.UIElement's mouse handler returns at once when m_inputDisabled or m_mouseDisabled
    /// is set on it), so a click that reaches Lua (LUI_CoD_HandleMouseKey began 1) but does nothing can be told from one the UI refused.</summary>
    internal static string DescribeMenus(LuiCodHost host)
    {
        var text = new StringBuilder();
        if (!host.IsRunning)
            return "(the host is not running)";
        using (host.Enter())
        {
            var m = HksVm.Current.Memory;
            uint L = Lui.Lui.LUI_luaVM;
            if (L == 0)
                return "(no LUI state)";
            string Flag(uint element, string field)
            {
                uint saved = Hks.Hks.L_top(L);
                try
                {
                    Lui.Lui.LUI_PutElementOnTopOfStack(element, L);
                    Hks.Hks.hks_getfield(L, -1, Encoding.ASCII.GetBytes(field));
                    uint type = Hks.Hks.getobj(Hks.Hks.L_top(L) - 8).t & 0xf;
                    return type == Hks.Hks.HKS_TBOOLEAN ? (Hks.Hks.hks_toboolean(L, -1) != 0 ? "1" : "0") : "-";
                }
                finally { Hks.Hks.L_settop(L, saved); }
            }
            string FieldType(uint element, string field)
            {
                uint saved = Hks.Hks.L_top(L);
                try
                {
                    Lui.Lui.LUI_PutElementOnTopOfStack(element, L);
                    Hks.Hks.hks_getfield(L, -1, Encoding.ASCII.GetBytes(field));
                    return (Hks.Hks.getobj(Hks.Hks.L_top(L) - 8).t & 0xf).ToString(CultureInfo.InvariantCulture);   // 0 nil, 5 table
                }
                finally { Hks.Hks.L_settop(L, saved); }
            }
            string Id(uint element)
            {
                uint saved = Hks.Hks.L_top(L);
                try
                {
                    Lui.Lui.LUI_PutElementOnTopOfStack(element, L);
                    Hks.Hks.hks_getfield(L, -1, "id"u8);
                    uint id = Hks.Hks.hks_tolstring(L, Hks.Hks.L_top(L) - 8, out _);
                    return id == 0 ? "" : Encoding.Latin1.GetString(m.CString(id));
                }
                finally { Hks.Hks.L_settop(L, saved); }
            }
            void Walk(uint e, int depth)
            {
                string id = Id(e);
                if (id.StartsWith("Menu.", StringComparison.Ordinal) || id.Contains("Popup", StringComparison.Ordinal) || depth == 0)
                    text.Append($"{new string(' ', depth)}{(id.Length == 0 ? "(element)" : id)}[alpha {m.F32(e + HL.LUIElement.alpha):0.##} inputDisabled {Flag(e, "m_inputDisabled")} mouseDisabled {Flag(e, "m_mouseDisabled")} handleMouseButton {Flag(e, "handleMouseButton")} occludedBy {FieldType(e, "occludedBy")} occludedMenu {FieldType(e, "occludedMenu")}] ");
                if (depth >= 6)
                    return;
                for (uint c = m.U32(e + HL.LUIElement.firstChild); c != 0; c = m.U32(c + HL.LUIElement.nextSibling))
                    Walk(c, depth + 1);
            }
            foreach (string rootName in (ReadOnlySpan<string>)["UIRootFull", "UIRoot0"])
                if (Lui.Lui.LUI_GetRootElement(L, Encoding.ASCII.GetBytes(rootName)) is var root && root != 0)
                {
                    text.Append(rootName).Append(": ");
                    Walk(root, 0);
                }
        }
        return text.ToString();
    }

    TextElement? Find(LuiCodHost host, string text)
    {
        // TEXT#n: the n-th exact match in draw order (1 = the first).
        int ordinal = 0;
        int hash = text.LastIndexOf('#');
        if (hash > 0 && int.TryParse(text[(hash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n > 0)
        {
            ordinal = n;
            text = text[..hash];
        }
        TextElement? exact = null, containing = null;
        int seen = 0;
        foreach (var element in VisibleTexts(host))
        {
            if (string.Equals(element.Text, text, StringComparison.OrdinalIgnoreCase))
            {
                if (ordinal == 0 || ++seen == ordinal)
                    exact = element;
                if (seen == ordinal && ordinal != 0)
                    return exact;
            }
            else if (ordinal == 0 && element.Text.Contains(text, StringComparison.OrdinalIgnoreCase))
                containing = element;
        }
        return ordinal != 0 ? null : exact ?? containing;
    }

    /// <summary>Every element under the LUI roots that has a text and is visible (the alpha of the element and of each ancestor
    /// above zero, a rectangle with an area), in draw order, with its rectangle in display pixels.</summary>
    internal static List<TextElement> VisibleTexts(LuiCodHost host)
    {
        var texts = new List<TextElement>();
        if (!host.IsRunning)
            return texts;
        using (host.Enter())
        {
            var m = HksVm.Current.Memory;
            uint L = Lui.Lui.LUI_luaVM;
            if (L == 0)
                return texts;
            uint registry = m.U32(Hks.Hks.L_G(L) + HL.global_State.registry + HL.HksObject.v);
            void Walk(uint e, float alpha)
            {
                alpha *= m.F32(e + HL.LUIElement.alpha);
                if (alpha <= 0.01f)
                    return;
                int reference = m.I32(e + HL.LUIElement.textRef);
                if (reference != -2)
                {
                    var o = Hks.Hks.hksH_getint(registry, (uint)reference);
                    if ((o.t & 0xf) == Hks.Hks.HKS_TSTRING)
                    {
                        string text = Encoding.Latin1.GetString(Hks.Hks.hks_strbytes(o.v));
                        // A localized string carries its markers (0x15 text 0x14): the match is on what is shown.
                        text = text.Replace("\u0014", "").Replace("\u0015", "").Trim();
                        float l = m.F32(e + HL.LUIElement.pixelLeft), t = m.F32(e + HL.LUIElement.pixelTop);
                        float r = m.F32(e + HL.LUIElement.pixelRight), b = m.F32(e + HL.LUIElement.pixelBottom);
                        if (text.Length > 0 && r > l && b > t)
                            texts.Add(new TextElement(text, l, t, r, b));
                    }
                }
                for (uint c = m.U32(e + HL.LUIElement.firstChild); c != 0; c = m.U32(c + HL.LUIElement.nextSibling))
                    Walk(c, alpha);
            }
            foreach (string rootName in (ReadOnlySpan<string>)["UIRootFull", "UIRoot0"])
            {
                uint root = Lui.Lui.LUI_GetRootElement(L, Encoding.ASCII.GetBytes(rootName));
                if (root != 0)
                    Walk(root, 1.0f);
            }
        }
        return texts;
    }
}
