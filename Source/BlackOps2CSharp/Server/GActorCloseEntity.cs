namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Paired ZM008fa180 (EAX=self), not the dedicated homolog00789320.
    // JB admits unordered at both distance comparisons; JBE rejects it at
    // the final lookahead comparison. Distances are horizontal and SSE y+x.
    bool Actor_CloseEntityRetained(uint actor)
    {
        ushort number = mem.U16(actor + 0x9b0);
        if (number == 0) return false;
        uint entity = mem.U32(actor + 4), close = T6GameMemory.Ent(number - 1);
        float x = mem.F32(close + GE.r_currentOrigin) - mem.F32(entity + GE.r_currentOrigin);
        float y = mem.F32(close + GE.r_currentOrigin + 4) - mem.F32(entity + GE.r_currentOrigin + 4);
        uint other = mem.U32(close + GL.gentity_t.actor);
        return (!(y * y + x * x >= 1406.25f)) &&
            (other == 0 || mem.U32(other + 0x980) != entity);
    }

    bool Actor_PlayerPushEnabled(uint actor) => mem.I32(actor + 0x984) == 0 &&
        (mem.I32(actor + 0x1bf8) & 0x2000000) != 0 &&
        mem.I32(actor + 0x10 + Actor_StateDepth(actor) * 4) != 2;

    // Preflight the complete client range before close/reciprocal/node writes.
    // WorldObject contact is SV_EntityContact (t6zm 005f31f0, the same three arms as GTouch.cs's owner: capsule 0x20,
    // eye-offset cylinder 0x40, else the clip-handle box trace 005f3729 that an actor (svFlags 2) takes).
    void Actor_PreflightCloseEntity(uint actor)
    {
        int count = DvarInt("com_maxclients");
        if (count > svs_clients.Length)
            throw Trap(0x008fa180, "Actor_UpdateCloseEnt: client range exceeds retained client ownership");
        ushort number = mem.U16(actor + 0x9b0);
        if (number > 1024)
            throw Trap(0x008fa180, "Actor_UpdateCloseEnt: invalid entity handle");
        if (!Actor_CloseEntityRetained(actor) || !Actor_PlayerPushEnabled(actor)) return;
        uint entity = mem.U32(actor + 4), self = mem.U32(actor + 8);
        if (self == 0) throw Trap(0x008fa030, "Actor_UpdatePlayerPush: missing actor sentient");
        var claims = new NodeClaimPreflight(this);
        for (int i = 0; i < count; ++i)
        {
            uint player = T6GameMemory.Ent(i), sentient = mem.U32(player + GL.gentity_t.sentient);
            if (sentient == 0 || player == T6GameMemory.Ent(number - 1)) continue;
            int enemies = EnemyTeamFlags(mem.I32(sentient + 4));
            if (((1 << (mem.I32(self + 4) & 31)) & ~enemies) == 0) continue;
            if (mem.U32(player + GL.gentity_t.client) == 0)
                throw Trap(0x008fa030, "Actor_UpdatePlayerPush: sentient client slot lacks playerstate owner");
            // Earlier clients can replace the handle. Track that actual contact
            // progression so a later original close player is also preflighted.
            if (Actor_PlayerPushContact(actor, player))
            {
                uint node = claims.Claim(self);
                if (node != 0 && Actor_AtPlayerPushClaimNode(actor, node)) claims.Force(node, sentient);
                number = (ushort)(i + 1);
            }
        }
    }

    // The paired producer calls00483270, a separate predicate from00423780:
    // it first rejects a null node, and never calls KeepClaimedNode.
    bool Actor_AtPlayerPushClaimNode(uint actor)
    {
        uint node = mem.U32(mem.U32(actor + 8) + 0x64);
        return Actor_AtPlayerPushClaimNode(actor, node);
    }

    bool Actor_AtPlayerPushClaimNode(uint actor, uint node)
    {
        if (node == 0) return false;
        uint entity = mem.U32(actor + 4);
        float z = mem.F32(entity + GE.r_currentOrigin + 8) - Database.Memory.F32(node + 0x20);
        if (z * z > 6400f) return false;
        float x = mem.F32(actor + 0x998) - mem.F32(entity + GE.r_currentOrigin);
        float y = mem.F32(actor + 0x99c) - mem.F32(entity + GE.r_currentOrigin + 4);
        // 004832cb COMISS xmm0(225),xmm1(distance); JB rejects unordered.
        // The earlier vertical JA admits unordered independently.
        return 225f >= y * y + x * x;
    }

    // Whole paired008fa030: EDI=self, ESI=player. Original c083d0 is0.1f;
    // c81c54..68 are mins(-15,-15,0) and maxs(15,15,70), not player.r.maxs.
    void Actor_UpdatePlayerPush(uint actor, uint player)
    {
        if (!Actor_PlayerPushEnabled(actor)) return;
        uint sentient = mem.U32(player + GL.gentity_t.sentient);
        int enemies = EnemyTeamFlags(mem.I32(sentient + 4));
        if (((1 << (mem.I32(mem.U32(actor + 8) + 4) & 31)) & ~enemies) == 0) return;
        if (!Actor_PlayerPushContact(actor, player)) return;
        if (Actor_AtPlayerPushClaimNode(actor))
            Path_ForceClaimNode(mem.U32(mem.U32(actor + 8) + 0x64), sentient);
        EntHandle_SetEnt(actor + 0x9b0, player);
    }

    bool Actor_PlayerPushContact(uint actor, uint player)
    {
        uint client = mem.U32(player + GL.gentity_t.client);
        float x = mem.F32(client + 0x34) * 0.1f + mem.F32(player + GE.r_currentOrigin);
        float y = mem.F32(client + 0x38) * 0.1f + mem.F32(player + GE.r_currentOrigin + 4);
        float z = mem.F32(client + 0x3c) * 0.1f + mem.F32(player + GE.r_currentOrigin + 8);
        return SV_EntityContact([x - 15f, y - 15f, z], [x + 15f, y + 15f, z + 70f], mem.U32(actor + 4));
    }

    void Actor_UpdateCloseEnt(uint actor)
    {
        Actor_PreflightCloseEntity(actor);
        ushort number = mem.U16(actor + 0x9b0);
        if (number != 0 && !Actor_CloseEntityRetained(actor))
        {
            uint entity = mem.U32(actor + 4), close = T6GameMemory.Ent(number - 1);
            uint other = mem.U32(close + GL.gentity_t.actor);
            float x = mem.F32(close + GE.r_currentOrigin) - mem.F32(entity + GE.r_currentOrigin);
            float y = mem.F32(close + GE.r_currentOrigin + 4) - mem.F32(entity + GE.r_currentOrigin + 4);
            if (y * y + x * x >= 1406.25f && other != 0)
            {
                ushort reciprocal = mem.U16(other + 0x9b0);
                if (reciprocal != 0 && T6GameMemory.Ent(reciprocal - 1) == entity)
                    EntHandle_SetEnt(other + 0x9b0, 0);
            }
            EntHandle_SetEnt(actor + 0x9b0, 0);
        }
        for (int i = 0, count = DvarInt("com_maxclients"); i < count; ++i)
        {
            uint player = T6GameMemory.Ent(i);
            number = mem.U16(actor + 0x9b0);
            // Genuine paired check is sentient!=null; there is no health test.
            if (mem.U32(player + GL.gentity_t.sentient) != 0 && number != 0 && T6GameMemory.Ent(number - 1) != player)
                Actor_UpdatePlayerPush(actor, player);
        }
        number = mem.U16(actor + 0x9b0);
        if (number == 0) return;
        uint own = mem.U32(actor + 4), target = T6GameMemory.Ent(number - 1);
        float dx = mem.F32(target + GE.r_currentOrigin) - mem.F32(own + GE.r_currentOrigin);
        float dy = mem.F32(target + GE.r_currentOrigin + 4) - mem.F32(own + GE.r_currentOrigin + 4);
        if (!(dy * dy + dx * dx >= 900f) || mem.U32(actor + 0x97c) != 0 || mem.I32(actor + 0x528) != 1 || !Actor_HasPath(actor)) return;
        float dot = mem.F32(actor + 0x8ec) * (mem.F32(own + GE.r_currentOrigin + 4) - mem.F32(target + GE.r_currentOrigin + 4)) +
            mem.F32(actor + 0x8e8) * (mem.F32(own + GE.r_currentOrigin) - mem.F32(target + GE.r_currentOrigin));
        if (dot > 0f) EntHandle_SetEnt(actor + 0x9b0, 0);
    }
}
