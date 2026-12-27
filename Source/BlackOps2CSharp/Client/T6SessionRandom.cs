namespace T6.Game;

/// <summary>
/// NOT RETAIL: client-side presentation randomness (view weapon idle/hide timing, remote weapon hide timing, the sound alias
/// fallback) that retail takes from an unseeded source, drawn from streams derived from the match seed instead, so two runs
/// of the same match draw the same sequences (the client-state fingerprint needs that). The seed is the one G_InitGame
/// receives (G_srand / cgame holdrand); a process that never ran a server game (a remote client, the front end) keeps
/// unseeded streams, as before. Every <see cref="Stream"/> restarts from its derived seed when the match is seeded again.
/// The distribution is the BCL's, unchanged.
/// </summary>
internal static class T6SessionRandom
{
    static uint seed;
    static int generation;   // only ever increases, so a generation number is never reused
    static volatile bool seeded;

    /// <summary>Test only: back to "never seeded", so a later suite does not draw from a test's seed. The generation keeps
    /// counting (a stream built before the reset notices it), never reused.</summary>
    internal static void ResetForTests()
    {
        seeded = false;
        seed = 0;
        Interlocked.Increment(ref generation);
    }

    // OWNER THREAD ONLY: Seed is called from the thread that runs G_InitGame and the streams are read on the same (owner)
    // thread. When the server moves to its own lane (P2), capture the seed at kick and hand it to the owner instead of
    // seeding from the lane, or the frame that observes a reseed becomes scheduling dependent.
    /// <summary>The match seed (G_InitGame's randomSeed). Streams restart from it.</summary>
    internal static void Seed(uint matchSeed)
    {
        seed = matchSeed;
        seeded = true;
        Interlocked.Increment(ref generation);
    }

    /// <summary>Stream identifiers (fixed numbers, never reused).</summary>
    internal const uint WeaponPresentation = 1, RemoteWeaponVisibility = 2, AudioAlias = 3;

    static ulong Derive(uint stream) => T6ClientStateHash.Mix(T6ClientStateHash.Mix(0, seed), stream);

    /// <summary>One consumer's stream. Not thread safe (every consumer is owner-thread code, as the unseeded Random it replaces was).</summary>
    internal sealed class Stream(uint id)
    {
        Random? random;
        int seenGeneration = -1;

        Random Current
        {
            get
            {
                int now = Volatile.Read(ref generation);
                if (random is null || now != seenGeneration)
                {
                    random = !seeded ? new Random() : new Random(unchecked((int)Derive(id)));
                    seenGeneration = now;
                }
                return random;
            }
        }

        public int Next() => Current.Next();
        public int Next(int maxValue) => Current.Next(maxValue);
        public int Next(int minValue, int maxValue) => Current.Next(minValue, maxValue);
        public double NextDouble() => Current.NextDouble();
    }
}
