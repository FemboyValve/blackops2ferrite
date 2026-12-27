using System.Globalization;
using System.Numerics;

namespace T6.Game;

/// <summary>A teleport a probe script asks for: the hull-bottom origin and the view angles to stand at.</summary>
internal readonly record struct T6ProbeTeleport(Vector3 Origin, float Yaw, float Pitch);

/// <summary>One probe frame: the synthetic input for the usercmd and an optional teleport that precedes it.</summary>
internal readonly record struct T6ProbeFrame(T6InputSample Input, T6ProbeTeleport? Teleport, bool Done);

/// <summary>
/// The scripted movement probes the live game runs headless for verification, as synthetic input: the same
/// <see cref="T6InputSample"/> a keyboard or gamepad layer would produce, so the probe exercises the real usercmd path.
/// Selected by environment variable:
/// <list type="bullet">
/// <item><c>T6_COLLISION_PROBE=1</c>: stand 1 s, then walk forward.</item>
/// <item><c>T6_MOVE_PROBE=1</c>: idle, walk, strafe, sprint, jump with landing, back-pedal, release (9.5 s).</item>
/// <item><c>T6_MOVE_PROBE_LISTEN_DIVE=1</c> (with move probe enabled): after real class selection and spawn,
/// sprint, request prone then hold its direct-key guard, observe dive/landing/exit, and jump back to stand.
/// Reports decoded authoritative snapshots and the live camera; no authority teleport or menu bypass.</item>
/// <item><c>T6_MOVE_PROBE_SCRIPT</c> (with <c>T6_MOVE_PROBE=1</c>): explicit steps separated by ';':
/// <c>tp x y z yaw pitch</c> puts ps.origin (hull bottom) at x y z with that view and zero velocity;
/// <c>hold s f r [sprint] [jump] [crouch] [prone]</c> holds forwardmove f / rightmove r (-1..1) for s seconds, a jump
/// pressing once, <c>pitch=&lt;deg/s&gt;</c> / <c>yaw=&lt;deg/s&gt;</c> turning the view (pitch positive down, yaw positive
/// left), <c>crouch</c> tapping the stance key (stand to crouch and back) and <c>prone</c> the prone toggle.
/// A dolphin dive is <c>sprint</c> held until sprint is active, then one hold with both, e.g.
/// <c>hold 1 1 0 sprint; hold 0.6 1 0 sprint prone; hold 1.5 1 0</c>: the prone toggle while
/// sprinting requests dive-to-prone (the dive button + prone), the last hold rides the slide out.
/// Weapon holds accept <c>attack</c>, <c>ads</c>, <c>reload</c>, <c>melee</c> and <c>frag</c>.
/// Omitting a token in the next hold releases it through the ordinary usercmd path.
/// <c>loop n</c> continues at step n (0-based, an earlier step), so a fixed fire pattern repeats for the whole run; the
/// steps from n to the loop must take time.
/// A <c>tp</c> step is a LOCAL probe-hook contract, not a retail path: it moves the body and the
/// view and drops an active dive (flag + dive timers), while the time-based post-dive pause, the
/// body stance and the input stance selection are preserved.</item>
/// </list>
/// </summary>
internal sealed class T6MoveProbe
{
    readonly bool collisionWalk;
    readonly string[]? script;
    readonly bool scripted;
    double time;
    bool defaultJumped;
    int step = -1;
    double stepEnd;
    (float Forward, float Right, bool Sprint, bool Jump) held;
    int crouchTap;
    // Look rates in degrees per second (pitch positive down, yaw positive left) and the current frame's duration.
    float lookPitchRate, lookYawRate;
    double frameSeconds;
    bool proneTap;
    bool proneHeld;
    uint heldWeaponButtons;
    bool heldAds;
    double loopedAt = double.NegativeInfinity;
    public bool ListenDiveFixture { get; private init; }

    T6MoveProbe(bool collisionWalk, bool scripted, string[]? script)
    {
        this.collisionWalk = collisionWalk;
        this.scripted = scripted;
        this.script = script;
    }

    /// <summary>The probe the environment selects, or null for normal play.</summary>
    public static T6MoveProbe? FromEnvironment()
    {
        bool collision = Environment.GetEnvironmentVariable("T6_COLLISION_PROBE") == "1";
        bool move = Environment.GetEnvironmentVariable("T6_MOVE_PROBE") == "1";
        string[]? script = Environment.GetEnvironmentVariable("T6_MOVE_PROBE_SCRIPT")?
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (move)
        {
            bool dive = Environment.GetEnvironmentVariable("T6_MOVE_PROBE_LISTEN_DIVE") == "1";
            if (dive && script is null)
                script = ["hold 0.5 0 0", "hold 1.0 1 0 sprint", "hold 0.8 1 0 sprint proneheld",
                    "hold 2.5 0 0", "hold 0.1 0 0 jump", "hold 1.0 0 0"];
            return new(false, true, script) { ListenDiveFixture = dive };
        }
        return collision ? new(true, false, null) : null;
    }

    /// <summary>True for the probes that log the playerState every 50 ms (the move probes).</summary>
    public bool LogsPlayerState => scripted;

    /// <summary>The probe's elapsed time in seconds.</summary>
    public double Time => time;

    /// <summary>A line to log when the script enters a step (a teleport or a hold), else null.</summary>
    public string? StepLog { get; private set; }

    public T6ProbeFrame Next(double deltaSeconds)
    {
        time += deltaSeconds;
        frameSeconds = deltaSeconds;
        StepLog = null;
        if (collisionWalk)
            return new(Sample(time >= 1.0 ? 1f : 0f, 0f, false, false, false, false, false), null, false);
        if (script is null)
        {
            var (forward, right, sprint) = DefaultSequence(time, out bool jump);
            return new(Sample(forward, right, sprint, jump, false, false, false), null, time >= 9.5);
        }
        return ScriptFrame();
    }

    T6ProbeFrame ScriptFrame()
    {
        var inv = CultureInfo.InvariantCulture;
        T6ProbeTeleport? teleport = null;
        while (step < 0 || time >= stepEnd)
        {
            if (++step >= script!.Length)
                return new(default, null, true);
            string[] w = script[step].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            StepLog = $"move-probe step '{script[step]}'";
            if (w[0] == "loop")
            {
                int target = int.Parse(w[1], inv);
                // stepEnd is the script time the loop is reached at: it must advance between two passes.
                if (target < 0 || target >= step || stepEnd <= loopedAt)
                    throw new InvalidOperationException($"Move probe '{script[step]}' needs an earlier step and timed holds.");
                loopedAt = stepEnd;
                step = target - 1;
                continue;
            }
            if (w[0] == "tp")
            {
                teleport = new(new(float.Parse(w[1], inv), float.Parse(w[2], inv), float.Parse(w[3], inv)),
                    float.Parse(w[4], inv), float.Parse(w[5], inv));
                stepEnd = time;
                continue;
            }
            stepEnd = time + double.Parse(w[1], inv);
            held = (float.Parse(w[2], inv), float.Parse(w[3], inv), w.Contains("sprint"), w.Contains("jump"));
            heldWeaponButtons = (w.Contains("attack") ? 0x80000000u : 0u) |
                (w.Contains("reload") ? 0x08000000u : 0u) |
                (w.Contains("melee") ? 0x20000000u : 0u) |
                (w.Contains("frag") ? 0x00020000u : 0u);
            heldAds = w.Contains("ads");
            if (heldAds) heldWeaponButtons |= 0x80u;
            lookPitchRate = LookRate(w, "pitch=");
            lookYawRate = LookRate(w, "yaw=");
            // The stance key goes down on the step's first frame and up on the next.
            crouchTap = w.Contains("crouch") ? 2 : 0;
            proneHeld = w.Contains("proneheld");
            proneTap = w.Contains("prone") || proneHeld;
            // A jump presses once, on the step's first frame.
            bool jumpNow = held.Jump;
            held.Jump = false;
            return new(TapSample(held.Forward, held.Right, held.Sprint, jumpNow), teleport, false);
        }
        return new(TapSample(held.Forward, held.Right, held.Sprint, false), teleport, false);
    }

    // The stance taps ride on top of the held movement for the frames they last.
    T6InputSample TapSample(float forward, float right, bool sprint, bool jump)
    {
        bool crouchDown = crouchTap == 2, crouchUp = crouchTap == 1;
        if (crouchTap > 0)
            --crouchTap;
        bool prone = proneTap;
        proneTap = false;
        return Sample(forward, right, sprint, jump, crouchDown, crouchUp, prone) with
        {
            LookPitchDown = (float)(lookPitchRate * frameSeconds),
            LookYawLeft = (float)(lookYawRate * frameSeconds),
            ClientButtonBits0 = heldWeaponButtons,
            Weapon = new T6WeaponControls(0, heldAds, false, 0, false, null, 1),
            // The initial toggle selects dive-to-prone; following frames hold the direct-key refusal guard.
            // This models the held-guard path, not a physical +prone binding encoder.
            DirectStanceHeld = proneHeld && !prone
        };
    }

    static float LookRate(string[] words, string prefix) =>
        words.FirstOrDefault(x => x.StartsWith(prefix, StringComparison.Ordinal)) is { } word
            ? float.Parse(word[prefix.Length..], CultureInfo.InvariantCulture) : 0f;

    static T6InputSample Sample(float forward, float right, bool sprint, bool jumpPressed, bool stanceDown, bool stanceUp,
        bool prone) =>
        new(forward, right, 0f, 0f, sprint, jumpPressed, jumpPressed, stanceDown, stanceDown, stanceUp, prone);

    // idle, walk, strafe, sprint, jump + landing, back-pedal, release.
    (float Forward, float Right, bool Sprint) DefaultSequence(double t, out bool jump)
    {
        jump = false;
        if (t >= 5.0 && !defaultJumped)
        {
            defaultJumped = true;
            jump = true;
        }
        return t switch
        {
            < 1.0 => (0f, 0f, false),
            < 2.0 => (1f, 0f, false),
            < 3.0 => (0f, 1f, false),
            < 5.0 => (1f, 0f, true),
            < 7.0 => (1f, 0f, false),
            < 8.0 => (-1f, 0f, false),
            _ => (0f, 0f, false)
        };
    }
}
