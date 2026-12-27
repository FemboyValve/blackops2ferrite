using T6.Content;

namespace T6.Game;

// ============================================================================
// The level's collision for the server game: the provider query geometry (what T6CmTrace walks: PM_trace's static half,
// the prone / stance clearance traces, the sight traces) and the "t6.clipmap" blob (the GJK player traces of ground and
// slide moves, T6ClipMap.Parse), extracted from the level zone the server loaded -- the same extraction that publishes
// the WJ01 world document, so the server and the client's engine world see one collision. Built on first use (it
// takes seconds on a large map).
// ============================================================================

internal sealed partial class T6ServerGame
{
    T6WorldExtractor.CollisionData? levelCollision_;

    /// <summary>The loaded level's collision (built from the level zone on first use).</summary>
    public T6WorldExtractor.CollisionData LevelCollision =>
        levelCollision_ ??= T6WorldExtractor.ExtractCollision(
            Database.LevelZone ?? throw Trap(0x005726e0, "level collision: no level zone is loaded"), MapName);
}
