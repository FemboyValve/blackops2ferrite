using System.Numerics;

namespace T6.Game;

// The exposed reacquire path: Actor_FindPathToSentient (t6zm 006cfdf0), which Actor_Exposed_Resume (0040b3c0) calls when
// the actor returns to the reacquire-move substate (0x66) and Actor_Exposed_ReacquireMove (004d6f6c) uses.
internal sealed partial class T6ServerGame
{
    // ===== t6zm 006cfdf0: Actor_FindPathToSentient (actor @ECX, sentient @EDX, unused) =====
    bool Actor_FindPathToSentient(uint actor, uint sentient)
    {
        uint other = mem.U32(sentient);
        float[] position = ReadVec(other + GE.r_currentOrigin);                                 // 006cfe01 00420de0
        uint path = actor + 0x540;
        if (Actor_HasPathLength(actor))                                                         // 006cfe0e 0061a7e0
        {
            if (!Path_NeedsReplacement(path))                                                   // 006cfe1f 006ea710
            {
                float z = mem.F32(actor + 0x8d8) - position[2];
                if (!(z * z > 6400f))                                                           // c3e258
                {
                    float x = position[0] - mem.F32(actor + 0x8d0), y = position[1] - mem.F32(actor + 0x8d4);
                    if (4f >= y * y + x * x) return true;                                       // c62604 (COMISS/JB)
                }
            }
            Actor_ClearPath(actor);                                                             // 006cfe84..006cfea4 (inline 0054b450)
        }
        mem.U8(mem.U32(actor + 8) + 0x70) = 0;                                                  // 006cfead 0069dd80 bNearestNodeValid
        var input = new PathFindInput
        {
            Path = path,
            StartPosition = mem.U32(actor + 4) + GE.r_currentOrigin,
            GoalPosition = ActorStackVector(position),
            Team = mem.I32(mem.U32(actor + 8) + 4),
            SearchEntity = 0x3ff,
            AllowNegotiationLinks = mem.I32(actor + 0xc) != 1 ? 1 : 0,                         // 006cff00 00540130 (not a big dog)
            UseChokePoints = 0,
            // [esp+3c]: 1, cleared by an ordered zero badPlaceAwareness (+53c) (UCOMISS/JNP). Path_FindPath reads no
            // bIgnoreBadPlaces word (see Path_FindPath), so this store has no consumer.
            IgnoreBadPlaces = mem.F32(actor + 0x53c) == 0f ? 0 : 1,
        };
        input.NodeFrom = Sentient_NearestNode(mem.U32(actor + 8));                              // 006cff33 005f87d0
        if (input.NodeFrom == 0) return false;
        input.NodeTo = Sentient_NearestNode(sentient);                                          // 006cff4c 005f87d0
        if (input.NodeTo == 0) return false;
        // PORT-DIVERGENCE: useChokePoints ([esp+38]) is never written by 006cfdf0 (retail passes whatever an earlier
        // callee left in that stack word, and a nonzero value draws two extra rand() calls and choke costs in
        // Path_FindPath). Stack garbage cannot be reproduced; the port passes UseChokePoints = 0 and logs once.
        PortOmitted(0x006cff61, "Actor_FindPathToSentient useChokePoints",
            "PathFindInput.useChokePoints ([esp+38]) is uninitialized on the retail stack; the port passes 0");
        Path_FindPath(ref input);                                                               // 006cff61 0061a9c0
        return Actor_HasPathLength(actor);
    }
}
