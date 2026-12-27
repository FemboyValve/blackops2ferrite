namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Demo_AddBookmark's footer storage is mutated even in an offline game. Keep the two
    // packed words, including untouched reserved bits, rather than pretending recording is enabled.
    internal struct RankDemoBookmark
    {
        internal uint Identity, Metadata;
        internal int Time, BirthTime;
    }

    internal const int RankDemoBookmarkCapacity = 2500;
    internal readonly RankDemoBookmark[] RankDemoBookmarks = new RankDemoBookmark[RankDemoBookmarkCapacity];
    internal int RankDemoBookmarkCount;

    // AddRankXP's two source arms: medal uses its inlined type-8 writer; popup uses
    // Demo_AddBookmark(7, level.time, client, client, priority, -1, 0, 0, 0, 0).
    internal void AddRankDemoBookmark(int type, int client, int priority)
    {
        if (RankDemoBookmarkCount >= RankDemoBookmarkCapacity || priority <= 0)
            return;
        if (client > 18)
            client = 0;
        ref RankDemoBookmark bookmark = ref RankDemoBookmarks[RankDemoBookmarkCount];
        bookmark.Identity = (uint)(type & 0x7f) | (0x3ffu << 7)
            | ((uint)client & 0x1f) << 17 | ((uint)client & 0x1f) << 22;
        bookmark.Metadata = (bookmark.Metadata & 0xffe00000u)
            | ((uint)LevelI32(MatchRoundsPlayed) & 0xff) << 5 | ((uint)priority & 0x7f) << 14;
        bookmark.Time = level_time;
        bookmark.BirthTime = 0;
        ++RankDemoBookmarkCount;
        if (level_time < 0)
            Console.Error.WriteLine("Birthtime is greater than current time for entity -1. Inform Bat about this.");
    }
}
