namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("entity-walkable")]
    static void CheckEntityWalkable(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var g = rig.Game;
        var world = new ServerPmoveWorld(g);
        var pm = new T6Pmove { Ps = new T6PlayerState { ClientNum = 1 } };
        uint player = T6GameMemory.Ent(0);
        uint ent = T6GameMemory.Ent(700);
        // These mapped bytes are an isolated predicate fixture, not a running AI actor.
        uint actorBytes = T6GameMemory.Ent(701);
        g.mem.Clear(ent, T6GameMemory.GENTITY_SIZE);
        g.mem.Clear(actorBytes, T6GameMemory.GENTITY_SIZE);
        g.mem.U32(player + GE.client) = T6GameMemory.Client(0);
        rig.Check(!world.IsEntWalkable(pm, 0), "another player is not walkable ground (live bot spawn case)");
        rig.Check(world.IsEntWalkable(pm, 0x3fe), "world entity takes the ordinary walkable branch");
        rig.Check(world.IsEntWalkable(pm, 700), "ordinary nonclient entity is walkable");
        g.mem.I16(ent + GE.s_eType) = 6;
        uint moverByte = ent + GE.s_lerp + GL.LerpEntityState.u + 28;
        rig.Check(world.IsEntWalkable(pm, 700), "script mover without no-walk bit is walkable");
        g.mem.U8(moverByte) = 2;
        rig.Check(world.IsEntWalkable(pm, 700), "unrelated mover bits do not disable walking");
        g.mem.U8(moverByte) = 1;
        rig.Check(!world.IsEntWalkable(pm, 700), "script mover bit zero disables walking");
        g.mem.I16(ent + GE.s_eType) = 4;
        rig.Check(world.IsEntWalkable(pm, 700), "nonmover union byte does not disable walking");
        g.mem.U32(ent + GL.gentity_t.actor) = actorBytes;
        g.mem.I32(actorBytes + 12) = 1;
        rig.Check(!world.IsEntWalkable(pm, 700), "AI_SPECIES_BIGDOG is not walkable");
        g.mem.I32(actorBytes + 12) = 0;
        rig.Check(world.IsEntWalkable(pm, 700), "other actor species remains walkable");
        g.mem.U32(ent + GE.client) = T6GameMemory.Client(1);
        g.mem.U32(ent + GL.gentity_t.actor) = 0xffffffff;
        rig.Check(!world.IsEntWalkable(pm, 700), "client predicate short circuits the actor access");
        g.mem.U32(ent + GE.client) = 0;
        g.mem.I16(ent + GE.s_eType) = 6;
        rig.Check(!world.IsEntWalkable(pm, 700), "mover predicate short circuits the actor access");
    }
}
