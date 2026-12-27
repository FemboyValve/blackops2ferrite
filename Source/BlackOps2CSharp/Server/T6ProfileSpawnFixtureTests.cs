using System.Numerics;

namespace T6.Game;

internal static class T6ProfileSpawnFixtureTests
{
    [HudSuite("profile-spawn-fixture")]
    static void AuthoredIdentityRequired(T6HudRig rig)
    {
        const string record = "{\"classname\" \"mp_tdm_spawn\" \"origin\" \"100 200 30\" \"angles\" \"0 180 0\"}";
        var points = T6ProfileSpawnFixture.Authored(record + "{\"classname\" \"script_origin\" \"origin\" \"1 2 3\"}");
        rig.Check(points.Length == 1, "spawn discovery admits map-authored TDM points, excluding arbitrary script origins");
        string identity = points[0].Fingerprint("mp_raid");
        var chosen = T6ProfileSpawnFixture.Resolve(identity, "mp_raid", points);
        rig.Check(chosen.Origin == new Vector3(100, 200, 30) && chosen.Angles.Y == 180,
            "a complete authored fingerprint round-trips without a guessed spawn vector");
        Vector3 gameplayOrigin = new(4524.2f, 3080.2f, 32.125f);
        Vector3 introOrigin = new(1656, 1416, 371);
        rig.Check(!T6ProfileSpawnFixture.IsGameplaySpawn(0, 1, introOrigin, [gameplayOrigin]),
            "an ACTIVE intro/cinematic spawn cannot consume the authored gameplay pin, even with a playing team");
        rig.Check(T6ProfileSpawnFixture.IsGameplaySpawn(0, 1, gameplayOrigin, [gameplayOrigin]),
            "the later genuine authored gameplay spawn becomes eligible after the intro was deferred");
        rig.Check(!T6ProfileSpawnFixture.IsGameplaySpawn(2, 1, gameplayOrigin, [gameplayOrigin]) &&
            !T6ProfileSpawnFixture.IsGameplaySpawn(0, 0, gameplayOrigin, [gameplayOrigin]),
            "spectator and unassigned-team spawns cannot consume the gameplay pin");
        rig.Check(!T6ProfileSpawnFixture.IsGameplaySpawn(0, 1, gameplayOrigin, [gameplayOrigin, gameplayOrigin]),
            "ambiguous placed gameplay origins fail eligibility");
        void Reject(string request, string map, IReadOnlyList<T6ProfileSpawnFixture.Point> available, string reason)
        {
            bool rejected = false;
            try { T6ProfileSpawnFixture.Resolve(request, map, available); }
            catch (Exception error) when (error is InvalidOperationException or FormatException) { rejected = true; }
            rig.Check(rejected, reason);
        }
        Reject(identity, "mp_hijacked", points, "wrong map identity fails closed");
        Reject("mp_raid|mp_tdm_spawn|101,200,30|0,180,0", "mp_raid", points, "an arbitrary nearby origin fails closed");
        Reject("mp_raid|mp_tdm_spawn|100,200,30|0,0,0", "mp_raid", points, "wrong authored orientation fails closed");
        Reject(identity, "mp_raid", [chosen, chosen], "duplicate authored records fail closed rather than choose by ordering");
        Reject(identity, "mp_raid", [], "missing authored records fail closed");
        Reject("mp_raid|mp_tdm_spawn|NaN,200,30|0,180,0", "mp_raid", points, "non-finite fingerprint fails closed");
    }
}
