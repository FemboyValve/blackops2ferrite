namespace T6.Game;
internal sealed partial class T6ServerGame
{
    sealed record ActorCloseFixture(string Name, bool Handle, float Distance, bool OtherGameObject, bool Pile, bool Reciprocal, short Path, int Anim, bool PileUp, float Look, bool Client, int Team, int DontAvoid, int Trace, int State, float Velocity, float PlayerX, int Health, int CloseResult, bool ReciprocalResult);
    static readonly ActorCloseFixture[] ActorCloseFixtures = [
        new("null", false, 0f, false, false, false, 0, 0, false, -1.0f, true, 2, 0, 33554432, 1, 0.0f, 0.0f, 100, 0, false),
        new("distance-0.0-reciprocal-False", true, 0.0f, true, false, false, 0, 0, false, -1.0f, false, 2, 0, 33554432, 1, 0.0f, 0.0f, 100, 1, false),
        new("distance-0.0-reciprocal-True", true, 0.0f, true, false, true, 0, 0, false, -1.0f, false, 2, 0, 33554432, 1, 0.0f, 0.0f, 100, 1, true),
        new("distance-29.999-reciprocal-False", true, 29.999f, true, false, false, 0, 0, false, -1.0f, false, 2, 0, 33554432, 1, 0.0f, 0.0f, 100, 1, false),
        new("distance-29.999-reciprocal-True", true, 29.999f, true, false, true, 0, 0, false, -1.0f, false, 2, 0, 33554432, 1, 0.0f, 0.0f, 100, 1, true),
        new("distance-30.0-reciprocal-False", true, 30.0f, true, false, false, 0, 0, false, -1.0f, false, 2, 0, 33554432, 1, 0.0f, 0.0f, 100, 1, false),
        new("distance-30.0-reciprocal-True", true, 30.0f, true, false, true, 0, 0, false, -1.0f, false, 2, 0, 33554432, 1, 0.0f, 0.0f, 100, 1, true),
        new("distance-37.499-reciprocal-False", true, 37.499f, true, false, false, 0, 0, false, -1.0f, false, 2, 0, 33554432, 1, 0.0f, 0.0f, 100, 1, false),
        new("distance-37.499-reciprocal-True", true, 37.499f, true, false, true, 0, 0, false, -1.0f, false, 2, 0, 33554432, 1, 0.0f, 0.0f, 100, 1, true),
        new("distance-37.5-reciprocal-False", true, 37.5f, true, false, false, 0, 0, false, -1.0f, false, 2, 0, 33554432, 1, 0.0f, 0.0f, 100, 0, false),
        new("distance-37.5-reciprocal-True", true, 37.5f, true, false, true, 0, 0, false, -1.0f, false, 2, 0, 33554432, 1, 0.0f, 0.0f, 100, 0, false),
        new("distance-37.501-reciprocal-False", true, 37.501f, true, false, false, 0, 0, false, -1.0f, false, 2, 0, 33554432, 1, 0.0f, 0.0f, 100, 0, false),
        new("distance-37.501-reciprocal-True", true, 37.501f, true, false, true, 0, 0, false, -1.0f, false, 2, 0, 33554432, 1, 0.0f, 0.0f, 100, 0, false),
        new("distance-nan-reciprocal-False", true, float.NaN, true, false, false, 0, 0, false, -1.0f, false, 2, 0, 33554432, 1, 0.0f, 0.0f, 100, 1, false),
        new("distance-nan-reciprocal-True", true, float.NaN, true, false, true, 0, 0, false, -1.0f, false, 2, 0, 33554432, 1, 0.0f, 0.0f, 100, 1, true),
        new("near-pile", true, 10.0f, true, true, true, 0, 0, false, -1.0f, false, 2, 0, 33554432, 1, 0.0f, 0.0f, 100, 0, true),
        new("path--1-dot--1.0", true, 30.0f, false, false, false, -1, 1, false, -1.0f, false, 2, 0, 33554432, 1, 0.0f, 0.0f, 100, 1, false),
        new("path--1-dot-0.0", true, 30.0f, false, false, false, -1, 1, false, 0.0f, false, 2, 0, 33554432, 1, 0.0f, 0.0f, 100, 1, false),
        new("path--1-dot-1.0", true, 30.0f, false, false, false, -1, 1, false, 1.0f, false, 2, 0, 33554432, 1, 0.0f, 0.0f, 100, 1, false),
        new("path--1-dot-nan", true, 30.0f, false, false, false, -1, 1, false, float.NaN, false, 2, 0, 33554432, 1, 0.0f, 0.0f, 100, 1, false),
        new("path-0-dot--1.0", true, 30.0f, false, false, false, 0, 1, false, -1.0f, false, 2, 0, 33554432, 1, 0.0f, 0.0f, 100, 1, false),
        new("path-0-dot-0.0", true, 30.0f, false, false, false, 0, 1, false, 0.0f, false, 2, 0, 33554432, 1, 0.0f, 0.0f, 100, 1, false),
        new("path-0-dot-1.0", true, 30.0f, false, false, false, 0, 1, false, 1.0f, false, 2, 0, 33554432, 1, 0.0f, 0.0f, 100, 1, false),
        new("path-0-dot-nan", true, 30.0f, false, false, false, 0, 1, false, float.NaN, false, 2, 0, 33554432, 1, 0.0f, 0.0f, 100, 1, false),
        new("path-1-dot--1.0", true, 30.0f, false, false, false, 1, 1, false, -1.0f, false, 2, 0, 33554432, 1, 0.0f, 0.0f, 100, 0, false),
        new("path-1-dot-0.0", true, 30.0f, false, false, false, 1, 1, false, 0.0f, false, 2, 0, 33554432, 1, 0.0f, 0.0f, 100, 1, false),
        new("path-1-dot-1.0", true, 30.0f, false, false, false, 1, 1, false, 1.0f, false, 2, 0, 33554432, 1, 0.0f, 0.0f, 100, 1, false),
        new("path-1-dot-nan", true, 30.0f, false, false, false, 1, 1, false, float.NaN, false, 2, 0, 33554432, 1, 0.0f, 0.0f, 100, 1, false),
        new("pileup-preserves", true, 30.0f, false, false, false, 1, 1, true, -1.0f, false, 2, 0, 33554432, 1, 0.0f, 0.0f, 100, 1, false),
        new("player-29", true, 10.0f, false, false, false, 0, 0, false, -1.0f, true, 2, 0, 33554432, 1, 0.0f, 0.0f, 100, 1, false),
        new("player-30", true, 10.0f, false, false, false, 0, 0, false, -1.0f, true, 2, 0, 33554432, 1, 0.0f, 0.0f, 0, 1, false),
        new("player-31", true, 10.0f, false, false, false, 0, 0, false, -1.0f, true, 1, 0, 33554432, 1, 0.0f, 0.0f, 100, 1, false),
        new("player-32", true, 10.0f, false, false, false, 0, 0, false, -1.0f, true, 2, 1, 33554432, 1, 0.0f, 0.0f, 100, 1, false),
        new("player-33", true, 10.0f, false, false, false, 0, 0, false, -1.0f, true, 2, 0, 0, 1, 0.0f, 0.0f, 100, 1, false),
        new("player-34", true, 10.0f, false, false, false, 0, 0, false, -1.0f, true, 2, 0, 33554432, 2, 0.0f, 0.0f, 100, 1, false),
        new("player-35", true, 10.0f, false, false, false, 0, 0, false, -1.0f, true, 2, 0, 33554432, 1, 0.0f, 80.0f, 100, 2, false),
        new("player-36", true, 10.0f, false, false, false, 0, 0, false, -1.0f, true, 2, 0, 33554432, 1, -800.0f, 80.0f, 100, 1, false),
        new("player-37", true, 10.0f, false, false, false, 0, 0, false, -1.0f, true, 2, 0, 33554432, 1, 800.0f, 1.0f, 100, 2, false),
    ];
    sealed record ActorCloseClaimPatch(string Record, int Offset, byte[] Bytes, string Relocation);
    sealed record ActorCloseClaimFixture(string Name, bool NaN, ActorCloseClaimPatch[] Patches);
    static readonly ActorCloseClaimFixture[] ActorCloseClaimFixtures = [
        new("permanent-claim-transfer", false, [
            new("actor", 2480, [], "playerHandle"),
            new("actor", 688, [0], ""),
            new("self", 100, [], "zero"),
            new("self", 112, [0], ""),
            new("playerSentient", 100, [], "node"),
            new("playerSentient", 132, [246], ""),
            new("playerSentient", 133, [9], ""),
            new("node", 68, [], "playerSentientHandle"),
            new("node", 80, [236], ""),
            new("node", 81, [19], ""),
        ]),
        new("horizontal-NaN-claim-rejected", true, [
            new("actor", 2480, [], "playerHandle"),
        ]),
    ];
}
