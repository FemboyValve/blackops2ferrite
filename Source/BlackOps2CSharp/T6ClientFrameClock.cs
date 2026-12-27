namespace T6.Game;

/// <summary>
/// The client frame's time base (Com_Frame / CL_CreateNewCommands): one client frame per rendered frame, and a client frame
/// is at least one millisecond long. The retail frame time is an integer millisecond count (Com_Frame's minMsec caps the
/// frame rate at 1000), and a usercmd must advance the command time (T6PredictionClient.AddCommand), so a rendered frame
/// shorter than a millisecond is carried into the next one instead of stepping with a command that would not advance.
/// </summary>
internal struct T6ClientFrameClock
{
    /// <summary>The smallest client frame, seconds (one millisecond: the integer-ms command clock's resolution).</summary>
    public const double MinimumFrameSeconds = 0.001;

    /// <summary>The longest client frame, seconds. PORT-DIVERGENCE: the engine's frame time is wall clock, so the frame that follows a
    /// blocking map load carries the whole load (retail restarts its frame clock when a load ends), and a stalled window carries its
    /// stall. The fixed step this frame replaced bounded that catch-up (max_ticks_per_frame ticks); a listen server steps its server
    /// by this time, so an unbounded frame would run minutes of server time in one call. Com_ModifyMsec's listen-server clamp (200 ms)
    /// is the bound; the excess is dropped, not carried.</summary>
    public const double MaximumFrameSeconds = 0.2;

    double carried;

    /// <summary>
    /// Adds this rendered frame's time. True with the client frame's duration (this frame plus anything carried) once it is at
    /// least <see cref="MinimumFrameSeconds"/>; false (the time is carried to the next frame) otherwise, or for a frame time
    /// that is not a finite positive number.
    /// </summary>
    public bool TryBegin(double frameSeconds, out double clientFrameSeconds)
    {
        clientFrameSeconds = 0;
        if (!double.IsFinite(frameSeconds) || frameSeconds <= 0)
            return false;
        double total = carried + Math.Min(frameSeconds, MaximumFrameSeconds);
        if (total < MinimumFrameSeconds)
        {
            carried = total;
            return false;
        }
        carried = 0;
        clientFrameSeconds = Math.Min(total, MaximumFrameSeconds);
        return true;
    }

    /// <summary>Drops the carried time (a new session).</summary>
    public void Reset() => carried = 0;
}
