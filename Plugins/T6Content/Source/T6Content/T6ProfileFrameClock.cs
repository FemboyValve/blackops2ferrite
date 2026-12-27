namespace T6.Content;

/// <summary>
/// NOT RETAIL, benchmark only (T6_PROFILE_AUTOJOIN=1 and T6_PROFILE_FIXED_CLOCK=1): Sys_Milliseconds from the rendered
/// frame count instead of the wall clock, so the script VM, the LUI and the listen server read the same times in every
/// run of a --deterministic capture. One viewport paint advances the clock by one engine frame step: 1/60 s until the host
/// reports the frame delta (<see cref="NoteFrameSeconds"/>, fed by the client character's frame update: the engine's frame
/// delta, fixed under --deterministic, never the wall-time tick delta), then that delta, so a
/// `time_fixed_frame_hz 200` run reads 5 ms per paint, as game time advances. The milliseconds are exact and drift-free:
/// a whole-hertz step carries its remainder as an integer (n paints at 60 Hz read floor(n * 1000 / 60) ms, as before), any
/// other step carries a fractional millisecond. The waits that spin on the clock inside one frame (the `map` command's
/// stats wait, the task waits) all sleep through Sys_Sleep: the slept time advances this clock, so they end as they do on
/// the real clock.
/// </summary>
internal sealed class T6ProfileFrameClock
{
    internal const int BaseMilliseconds = 1000, DefaultFramesPerSecond = 60;
    readonly object gate_ = new();
    long elapsed_, slept_;
    int hz_ = DefaultFramesPerSecond;       // whole-hertz step, or 0 when the step is not a whole hertz
    long remainder_;                        // whole-hertz carry, in 1/hz ms
    double stepMilliseconds_ = 1000.0 / DefaultFramesPerSecond, carry_;   // the step and the fractional carry (non-whole hertz)

    /// <summary>The process's clock, null (the wall clock) unless the environment selects this one.</summary>
    internal static T6ProfileFrameClock? Process { get; } = FromEnvironment(Environment.GetEnvironmentVariable);

    internal static T6ProfileFrameClock? FromEnvironment(Func<string, string?> environment) =>
        environment("T6_PROFILE_AUTOJOIN") == "1" && environment("T6_PROFILE_FIXED_CLOCK") == "1" ? new() : null;

    /// <summary>The step of one paint in seconds.</summary>
    internal double StepSeconds { get { lock (gate_) return stepMilliseconds_ / 1000.0; } }

    /// <summary>True once a valid frame delta has been noted (before that the step is the 1/60 default).</summary>
    internal bool StepLearned { get { lock (gate_) return learned_; } }
    bool learned_;

    /// <summary>Sets the game-time length of one engine frame (the host's frame delta). A non-finite, non-positive,
    /// under-0.1-ms or over-a-second value (a paused or hitching frame) keeps the previous step.</summary>
    internal void NoteFrameSeconds(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 1e-4 || seconds > 1) return;
        lock (gate_) learned_ = true;
        double rate = 1.0 / seconds, whole = Math.Round(rate);
        int hz = whole >= 1 && Math.Abs(rate - whole) <= whole * 1e-4 ? (int)whole : 0;
        lock (gate_)
        {
            if (hz != 0)
            {
                if (hz == hz_) return;
                remainder_ = hz_ != 0 ? remainder_ * hz / hz_ : (long)Math.Floor(carry_ * hz);   // the same fraction of a ms
                hz_ = hz;
                stepMilliseconds_ = 1000.0 / hz;
                carry_ = 0;
                return;
            }
            double step = seconds * 1000.0;
            if (hz_ == 0 && stepMilliseconds_ == step) return;
            if (hz_ != 0) carry_ = (double)remainder_ / hz_;
            hz_ = 0;
            remainder_ = 0;
            stepMilliseconds_ = step;
        }
    }

    internal void AdvanceFrame()
    {
        lock (gate_)
        {
            if (hz_ != 0)
            {
                remainder_ += 1000;
                elapsed_ += remainder_ / hz_;
                remainder_ %= hz_;
                return;
            }
            carry_ += stepMilliseconds_;
            long whole = (long)Math.Floor(carry_);
            elapsed_ += whole;
            carry_ -= whole;
        }
    }

    internal void Slept(int milliseconds) { lock (gate_) slept_ += Math.Max(0, milliseconds); }

    internal int Read() { lock (gate_) return unchecked((int)(BaseMilliseconds + elapsed_ + slept_)); }
}
