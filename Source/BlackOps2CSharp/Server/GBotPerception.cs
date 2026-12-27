using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // bot_t from the recovered PDB: aim 0x84, steering 0x98, path 0xb8,
    // vLookAt 0x4cc, failsafe 0x4d8. Buttons and the look-at flag share flags.
    const uint BotLookAt = 0x4cc, BotFailsafe = 0x4d8;
    const ushort BotLookAtFlag = 0x80;

    Vector3 BotVector(uint address) => new(mem.F32(address), mem.F32(address + 4), mem.F32(address + 8));
    void BotWriteVector(uint address, Vector3 value)
    {
        mem.F32(address) = value.X;
        mem.F32(address + 4) = value.Y;
        mem.F32(address + 8) = value.Z;
    }
    Vector3 BotEye(uint ent)
    {
        Vector3 origin = BotVector(ent + GE.r_currentOrigin);
        uint client = mem.U32(ent + GE.client);
        return client == 0 ? origin : BG_GetPlayerViewOrigin(client, level_time);
    }
    uint BotParameterNode(uint parameter)
    {
        scr_entref_t reference = GscVm.Scr_GetEntityRef(inst, parameter);
        if (reference.classnum != 2 || reference.entnum >= PathStaticNodeCount)
        {
            GscVm.Scr_ParamError(inst, parameter, "not a pathnode");
            return 0;
        }
        return PathNodeAt(PathNodes, reference.entnum);
    }

    void RegisterBotPerception()
    {
        RegisterBotPathQueries();
        Method(0x008259f0, (g, e) => g.Player_GetTeamPlayers(e, enemies: true));
        Method(0x008258e0, (g, e) => g.Player_GetTeamPlayers(e, enemies: false));
        // AimAssist_RegisterDvars recovered defaults (data image gunnerZheight=90,
        // DCONSTshatterFxMaxDist=55). The bot server consumes these client dvars.
        if (Dvar("aim_turnrate_pitch") is null) Dvars.Dvar_RegisterFloat("aim_turnrate_pitch"u8, 90f, 0f, 1080f, 0x1080, "");
        if (Dvar("aim_turnrate_pitch_ads") is null) Dvars.Dvar_RegisterFloat("aim_turnrate_pitch_ads"u8, 55f, 0f, 1080f, 0x1080, "");
        if (Dvar("aim_turnrate_yaw") is null) Dvars.Dvar_RegisterFloat("aim_turnrate_yaw"u8, 260f, 0f, 1080f, 0x1080, "");
        if (Dvar("aim_turnrate_yaw_ads") is null) Dvars.Dvar_RegisterFloat("aim_turnrate_yaw_ads"u8, 90f, 0f, 1080f, 0x1080, "");
        if (Dvar("aim_scale_view_axis") is null) Dvars.Dvar_RegisterBool("aim_scale_view_axis"u8, true, 0x1080, "");
        if (Dvar("aim_accel_turnrate_enabled") is null) Dvars.Dvar_RegisterBool("aim_accel_turnrate_enabled"u8, true, 0x1080, "");
        if (Dvar("aim_accel_turnrate_lerp") is null) Dvars.Dvar_RegisterFloat("aim_accel_turnrate_lerp"u8, 1200f, 0f, 5000f, 0x1080, "");
        Method(0x008242e0, (g, e) =>
        {
            uint record = g.BotRecordOfEntref(e, "LookAt");
            if (record == 0) return;
            Span<float> value = stackalloc float[3];
            GscVm.Scr_GetVector(g.inst, 0, value);
            g.BotWriteVector(record + BotLookAt, new(value[0], value[1], value[2]));
            g.mem.U16(record + BotRecordButtons) |= BotLookAtFlag;
        });
        Method(0x008243e0, (g, e) =>
        {
            uint record = g.BotRecordOfEntref(e, "ClearLookAt");
            if (record != 0) g.mem.U16(record + BotRecordButtons) &= unchecked((ushort)~BotLookAtFlag);
        });
        Method(0x00823820, (g, e) =>
        {
            uint record = g.BotRecordOfEntref(e, "GetLookaheadDist");
            if (record != 0) GscVm.Scr_AddFloat(g.inst, g.mem.F32(record + 0x478));
        });
        Method(0x00823910, (g, e) =>
        {
            uint record = g.BotRecordOfEntref(e, "GetLookaheadDir");
            if (record != 0)
            {
                Vector3 value = g.BotVector(record + 0x460);
                GscVm.Scr_AddVector(g.inst, [value.X, value.Y, value.Z]);
            }
        });
        Method(0x00823c50, (g, e) =>
        {
            uint record = g.BotRecordOfEntref(e, "BotSetFailsafeNode");
            if (record == 0) return;
            g.mem.U32(record + BotFailsafe) = GscVm.Scr_GetNumParam(g.inst) == 0 ? 0 : g.BotParameterNode(0);
            g.BotClearPath(record);
        });
        Method(0x00823d30, (g, e) =>
        {
            if (g.BotRecordOfEntref(e, "PredictPosition") == 0) return;
            uint target = g.Scr_GetEntity(0);
            int frames = GscVm.Scr_GetInt(g.inst, 1);
            Vector3 position = g.BotVector(target + GE.r_currentOrigin);
            uint client = g.mem.U32(target + GE.client);
            if (client != 0) position += g.BotVector(client + GL.playerState_s.velocity) * (frames * 0.05f);
            GscVm.Scr_AddVector(g.inst, [position.X, position.Y, position.Z]);
        });
        Method(0x00823b40, (g, e) =>
        {
            uint record = g.BotRecordOfEntref(e, "BotSightTracePassed");
            if (record == 0) return;
            uint target = g.Scr_GetEntity(0);
            Vector3 end;
            if (GscVm.Scr_GetNumParam(g.inst) > 1)
            {
                Span<float> point = stackalloc float[3];
                GscVm.Scr_GetVector(g.inst, 1, point);
                end = new(point[0], point[1], point[2]);
            }
            else
            {
                // Retail PlayerCmd_BotSightTracePassed (00580be0): body view origin for players,
                // G_EntityCentroid for non-player entities (turrets, equipment, scorestreaks).
                end = g.BotSightTargetDefaultPoint(target);
            }
            AddBool(g.inst, g.BotSightCheck(g.mem.U32(record), target, end));
        });
        Method(0x00823a30, (g, e) =>
        {
            uint record = g.BotRecordOfEntref(e, "FindThreats");
            if (record == 0) return;
            float fov = (float)GscVm.Scr_GetFloat(g.inst, 0);
            GscVm.Scr_MakeArray(g.inst);
            foreach (BotThreat threat in g.BotGetThreats(g.mem.U32(record), fov))
            {
                g.Scr_AddEntity(threat.Entity);
                GscVm.Scr_AddArray(g.inst);
            }
        });
    }

    // PlayerCmd_GetEnemies / PlayerCmd_GetFriendlies, source_part96.cpp:1043/1122.
    // These player methods work for humans too, use sess.connected, retain slot order,
    // and filter living pm_type only when the optional integer argument requests it.
    void Player_GetTeamPlayers(scr_entref_t reference, bool enemies)
    {
        uint player = PlayerOfEntref(reference);
        uint client = mem.U32(player + GE.client);
        int team = mem.I32(client + GC.sess_cs + GL.clientState_s.team);
        bool livingOnly = GscVm.Scr_GetNumParam(inst) != 0 && GscVm.Scr_GetInt(inst, 0) != 0;
        GscVm.Scr_MakeArray(inst);
        if (team == TEAM_SPECTATOR || !enemies && team == 0) return;
        int count = Math.Min(Math.Max(DvarInt("com_maxclients"), 0), svs_clients.Length);
        for (int slot = 0; slot < count; ++slot)
        {
            uint candidate = T6GameMemory.Ent(slot);
            if (candidate == player || mem.U8(candidate + GE.r_inuse) == 0) continue;
            uint otherClient = mem.U32(candidate + GE.client);
            if (otherClient == 0 || mem.I32(otherClient + GC.sess_connected) != CON_CONNECTED ||
                livingOnly && mem.I32(otherClient + GL.playerState_s.pm_type) >= 10) continue;
            int otherTeam = mem.I32(otherClient + GC.sess_cs + GL.clientState_s.team);
            bool include = enemies ? otherTeam != TEAM_SPECTATOR && (team == 0 || otherTeam != team) : otherTeam == team;
            if (!include) continue;
            Scr_AddEntity(candidate);
            GscVm.Scr_AddArray(inst);
        }
    }

    // Retail PlayerCmd_BotSightTracePassed (00580be0, source_part95.cpp:1634-1639):
    // G_GetPlayerBodyViewOrigin for player entities, G_EntityCentroid for non-player entities.
    internal Vector3 BotSightTargetDefaultPoint(uint target)
    {
        uint targetClient = mem.U32(target + GE.client);
        if (targetClient != 0)
        {
            float[] body = G_GetPlayerBodyViewOrigin(targetClient);
            return new(body[0], body[1], body[2]);
        }
        uint mins = target + (uint)(GL.gentity_t.r + GL.entityShared_t.mins);
        uint maxs = target + (uint)(GL.gentity_t.r + GL.entityShared_t.maxs);
        Span<float> p = stackalloc float[3], r = stackalloc float[3];
        for (int i = 0; i < 3; ++i)
            p[i] = (mem.F32(mins + (uint)i * 4) + mem.F32(maxs + (uint)i * 4)) * 0.5f;
        EntityBoxPoint(target, p[0], p[1], p[2], r);
        return new(r[0], r[1], r[2]);
    }

    // G_BotSightTrace (server 0056d8d0, bot.cpp:545) + Bot_SightCheck (client 004431c0, server 0056faa0).
    // Point sight returns a status AND an in/out blocking-brush id. In particular
    // a blocked static-model pass may retain hitNum=0; the final native return
    // deliberately tests that id independently from the trace's return status.
    bool BotSightCheck(uint bot, uint enemy, Vector3 end)
    {
        uint botClient = mem.U32(bot + GE.client);
        Vector3 start;
        if (botClient != 0)
        {
            float[] body = G_GetPlayerBodyViewOrigin(botClient);
            start = new(body[0], body[1], body[2]);
        }
        else
            start = BotVector(bot + GE.r_currentOrigin);
        int botNum = mem.I32(bot + GE.s_number), enemyNum = mem.I32(enemy + GE.s_number);
        bool clientTarget = mem.U32(enemy + GE.client) != 0;
        bool testClient = clientTarget && svs_clients[enemyNum].bIsTestClient;
        return BotSightAdmission(SV_FX_GetVisibility(start, end), () =>
        {
            // The recovered source explicitly initializes the retail uninitialized
            // cached-brush slot to zero: this caller has no previous blocking brush.
            int hit = 0;
            bool clear = SV_SightTracePoint(ref hit, [start.X, start.Y, start.Z], [end.X, end.Y, end.Z],
                new SightContext(0x810001, botNum, enemyNum, StaticModels: true, Locational: true));
            return (clear, hit);
        }, !clientTarget || testClient, () => Target_GetTargetIndex(enemy),
        () => G_LocationalTrace(start, end, botNum, 0x280e823, priorityMap: true, allowChildren: true), enemyNum);
    }

    internal static bool BotSightAdmission(float visibility, Func<(bool Clear, int Hit)> pointSight,
        bool consultTargets, Func<int> targetIndex, Func<T6Trace> locationalTrace, int enemyNum)
    {
        if (visibility < 0.2f) return false; // actual client constant 00c5d35c
        (bool clear, int hit) = pointSight();
        if (clear && (!consultTargets || targetIndex() != 32))
        {
            T6Trace trace = locationalTrace();
            if (trace.Fraction >= 1f || trace.HitType == T6TraceHitType.Entity && trace.HitId == enemyNum)
                return true;
        }
        return hit == 0;
    }

    // Recovered SV_FX_GetVisibility 0068aa70 and SegmentIntersectsSphere
    // 0068a8c0. fxblocksight already populates this native 32-slot table.
    internal float SV_FX_GetVisibility(Vector3 start, Vector3 end)
    {
        if ((SessionModeStateForPmove & 0x10) != 0) return 1f;
        Vector3 delta = end - start;
        float length = delta.Length();
        if (length < 80f) return 1f; // initialized DCONSTsv_fx_blockMinDist
        Vector3 axis = delta / length;
        uint table = T6GameMemory.Level(GL.level_locals_t.fxVisibilityEnts);
        for (uint index = 0; index < 32; ++index)
        {
            uint blocker = mem.U32(table + index * 8);
            if (blocker == 0) continue;
            Vector3 center = BotVector(blocker + GE.r_currentOrigin);
            float projected = Vector3.Dot(center - start, axis);
            Vector3 nearest = projected < 0 ? start : projected <= length ? start + axis * projected : end;
            float radius = mem.F32(table + index * 8 + 4);
            if (Vector3.DistanceSquared(nearest, center) < radius * radius) return 0f;
        }
        return 1f;
    }

    readonly record struct BotThreat(uint Entity, float Dot, float DistanceSquared);
    internal uint[] TestBotGetThreats(uint bot, float fov) => BotGetThreats(bot, fov).Select(t => t.Entity).ToArray();
    List<BotThreat> BotGetThreats(uint bot, float fov)
    {
        uint client = mem.U32(bot + GE.client);
        int team = mem.I32(client + GC.sess_cs + GL.clientState_s.team);
        int botNumber = mem.I32(bot + GE.s_number);
        Vector3 origin = BotVector(bot + GE.r_currentOrigin);
        Vector3 angles = BotVector(client + GL.playerState_s.viewangles);
        Span<float> facing = stackalloc float[9];
        GscBuiltinsCommon.AnglesToAxis([angles.X, angles.Y, angles.Z], facing);
        List<T6BotThreats.Entry> result = [];
        for (int slot = 0; slot < level_num_entities; ++slot)
        {
            uint enemy = T6GameMemory.Ent(slot);
            int number = mem.I32(enemy + GE.s_number);
            if (number is 0x3ff or 0x3fe || mem.U8(enemy + GE.r_inuse) == 0 ||
                mem.U8(enemy + GL.gentity_t.takedamage) == 0 || mem.U32(enemy + GL.gentity_t.destructible) != 0 ||
                (mem.U32(enemy + GE.flags) & 0x20) != 0 ||
                mem.U16(enemy + GL.gentity_t.classname) == scr_const["trigger_damage"] || mem.I32(enemy + GE.health) <= 0)
                continue;
            uint enemyClient = mem.U32(enemy + GE.client);
            if (enemyClient != 0)
            {
                if ((uint)number >= svs_clients.Length)
                    throw Trap(0x0056fbd0, "Bot_ClientValidThreat: client entity number outside actual server client storage");
                int clientTeam = mem.I32(enemyClient + GC.sess_cs + GL.clientState_s.team);
                if (svs_clients[number].state != CS_ACTIVE || enemy == bot || clientTeam == TEAM_SPECTATOR ||
                    team != 0 && clientTeam == team) continue;
            }
            // The native producer reads actor_t.sentient (+8), not the separate
            // gentity.sentient slot or a guessed vehicle component.
            uint actor = mem.U32(enemy + GL.gentity_t.actor);
            uint sentient = actor == 0 ? 0 : mem.U32(actor + 8);
            if (sentient != 0)
            {
                ushort scriptOwner = mem.U16(sentient + 8); // EntHandle.number, one based
                if (scriptOwner != 0 && mem.I32(T6GameMemory.Ent(scriptOwner - 1) + GE.s_number) == botNumber) continue;
                if (team != 0 && mem.I32(sentient + 4) == team) continue;
            }
            else
            {
                short faction = mem.I16(enemy + GE.s_lerp + GL.LerpEntityState.faction);
                if ((faction >> 4) == botNumber || team != 0 && (faction & 15) == team) continue;
            }
            Vector3 direction = BotVector(enemy + GE.r_currentOrigin) - origin;
            float horizontal = MathF.Sqrt(direction.Y * direction.Y + direction.X * direction.X);
            float inverse = 1f / (horizontal > 0f ? horizontal : 1f);
            float dot = (direction.Y * inverse) * facing[1] + (direction.X * inverse) * facing[0];
            float distance = (direction.Y * direction.Y + direction.X * direction.X) + direction.Z * direction.Z;
            if (dot > (distance < 3025f ? BitConverter.Int32BitsToSingle(0x3f333333) : fov))
                result.Add(new(enemy, mem.U16(enemy + GE.s_eType), dot, distance));
            if (result.Count == 1024) break;
        }
        T6BotThreats.Entry[] sorted = result.ToArray();
        T6BotThreats.Sort(sorted);
        List<BotThreat> output = new(sorted.Length);
        foreach (var threat in sorted) output.Add(new(threat.Entity, threat.Dot, threat.DistanceSquared));
        return output;
    }
}
