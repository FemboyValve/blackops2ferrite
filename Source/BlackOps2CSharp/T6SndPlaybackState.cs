namespace T6.Game;

// g_snd.playbacks is272 ID records, independent of the68 hardware/source
// voices. Client00422b70 matches the ID field alone, including zero.
// The database sound session owns this state before output admission. Future
// actual playback publication must use this same owner, not another registry.
internal sealed class T6SndPlaybackState
{
    internal const int Capacity = 272;
    readonly int[] ids = new int[Capacity];
    // SndPlayback.playedMs (+0xc of the 0x1c-byte record, g_snd.playbacks t6mp 02e52594).
    readonly int[] playedMs = new int[Capacity];
    readonly object gate = new();

    internal bool IsPlaying(int playbackId)
    {
        lock (gate)
            return Array.IndexOf(ids, playbackId) >= 0;
    }

    // t6mp 0067e510: playedMs of the first record whose id matches (an unused record matches id 0), 0 without one.
    internal int PlayedMs(int playbackId)
    {
        lock (gate)
        {
            int slot = Array.IndexOf(ids, playbackId);
            return slot < 0 ? 0 : playedMs[slot];
        }
    }

    // The playback owner's per-update progress of a published record.
    internal void PublishPlayedMs(int slot, int milliseconds)
    {
        if ((uint)slot >= Capacity) throw new ArgumentOutOfRangeException(nameof(slot));
        lock (gate) playedMs[slot] = milliseconds;
    }

    // A source playback record publication, not a request/alias allocation.
    // No live producer currently admits output; callers must publish only
    // after actual source playback ownership has been accepted.
    internal void Publish(int slot, int playbackId)
    {
        if ((uint)slot >= Capacity) throw new ArgumentOutOfRangeException(nameof(slot));
        lock (gate) ids[slot] = playbackId;
    }
}
