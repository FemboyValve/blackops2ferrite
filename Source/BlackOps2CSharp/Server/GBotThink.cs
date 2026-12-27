using System.Numerics;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Recovered Path_InitNodesDynamic 007b84a0 / Path_InitLinkCounts 007b8310.
    // Reset per-map mutable claims/search/link state while keeping authored nodes.
    void Path_InitBotNodes()
    {
        XMemory zone = Database.Memory;
        for (int i = 0; i < PathStaticNodeCount; ++i)
        {
            uint node = PathNodeAt(PathNodes, i);
            zone.Span(node + (uint)L.pathnode_t.dynamic, 0x30).Clear();
            zone.Span(node + (uint)L.pathnode_t.transient, 0x1c).Clear();
            float angle = zone.F32(node + (uint)L.pathnode_constant_t.fAngle) * GscBuiltinsCommon.DEG2RAD;
            GscBuiltinsCommon.X87SinCos(angle, out float sin, out float cos);
            BitConverter.TryWriteBytes(zone.Span(node + (uint)L.pathnode_constant_t.forward, 4), cos);
            BitConverter.TryWriteBytes(zone.Span(node + (uint)L.pathnode_constant_t.forward + 4, 4), sin);
            BitConverter.TryWriteBytes(zone.Span(node + (uint)L.pathnode_t.dynamic + 0x28, 2), (ushort)0xffff);
            ushort count = zone.U16(node + (uint)L.pathnode_constant_t.totalLinkCount);
            BitConverter.TryWriteBytes(zone.Span(node + (uint)L.pathnode_t.dynamic + 0x24, 2), count);
            uint links = zone.U32(node + (uint)L.pathnode_constant_t.Links);
            for (int linkIndex = 0; linkIndex < count && links != 0; ++linkIndex)
            {
                uint link = links + (uint)(linkIndex * L.pathlink_s.Size);
                zone.Span(link + (uint)L.pathlink_s.disconnectCount, 1).Clear();
                zone.Span(link + (uint)L.pathlink_s.ubBadPlaceCount, 5).Clear();
            }
        }
    }

    // Source BotSearchInfo reads the loaded directed graph; reverse path_t
    // publication gives claims, smoothing, negotiation and trimming one owner.
    Vector3 BotNodePosition(uint node) => new(Database.Memory.F32(node + (uint)L.pathnode_constant_t.vOrigin),
        Database.Memory.F32(node + (uint)L.pathnode_constant_t.vOrigin + 4),
        Database.Memory.F32(node + (uint)L.pathnode_constant_t.vOrigin + 8));

    uint BotNearestNode(Vector3 position)
    {
        PathSortEntry[] candidates = new PathSortEntry[64];
        return Path_NearestNodeNotCrossPlanes([position.X, position.Y, position.Z], candidates,
            0xfffffffeu, 192f, null, out _, 64, true, 0x3ff, 0f, 0f, 0);
    }

    T6BotRoute.Node[] routeNodes_ = [];
    int[] routeNodeStamps_ = [];
    int routeStamp_;

    bool BotBuildRoute(uint record, Vector3 goal, uint goalNode, uint fromNode = 0)
    {
        if (level_time - mem.I32(record + 0x490) < 500) return false;
        uint ent = mem.U32(record);
        Vector3 origin = BotVector(ent + GE.r_currentOrigin);
        uint startNode = fromNode != 0 ? fromNode : BotNearestNode(origin);
        uint endNode = goalNode != 0 ? goalNode : BotNearestNode(goal);
        if (startNode == 0 || endNode == 0) return false;
        int count = PathStaticNodeCount;
        int team = mem.I32(mem.U32(ent + GE.client) + GC.sess_cs + GL.clientState_s.team);
        int start = (int)((startNode - PathNodes) / L.pathnode_t.Size);
        int end = (int)((endNode - PathNodes) / L.pathnode_t.Size);
        if ((uint)start >= count || (uint)end >= count) return false;
        // Bot_GetPathToGoal clears the previous ownership before search, including failure.
        BotClearPath(record);
        mem.Clear(record + 0xb8, 0x414);
        mem.F32(record + 0x47c) = 32768f;
        mem.U32(record + 0x488) = 0x80380;
        mem.U16(record + 0x444) = 0x3ff;
        mem.I32(record + 0x4c0) = mem.I32(ent + GE.s_number);
        XMemory zone = Database.Memory;
        // The search, the smoothing and the route's generation read a node many times and write none: each node is
        // read once per route (routeNodes_, valid for the stamp of this call).
        uint nodes = PathNodes;
        if (routeNodes_.Length < count) { routeNodes_ = new T6BotRoute.Node[count]; routeNodeStamps_ = new int[count]; }
        if (++routeStamp_ == int.MaxValue) { Array.Clear(routeNodeStamps_); routeStamp_ = 1; }
        T6BotRoute.Node[] cachedNodes = routeNodes_;
        int[] cachedStamps = routeNodeStamps_;
        int stamp = routeStamp_;
        T6BotRoute.Node NodeAt(int index)
        {
            if (cachedStamps[index] == stamp) return cachedNodes[index];
            uint node = PathNodeAt(nodes, index);
            cachedStamps[index] = stamp;
            return cachedNodes[index] = new(BotNodePosition(node), zone.I32(node), zone.U32(node + 4), zone.U16(node + 14),
                zone.U16(node + 8), NodeString(node, L.pathnode_constant_t.script_noteworthy) == "nopatrol",
                zone.U32(node + 0x4c), zone.U32(node + 0x58), zone.U16(node + 0x3c), zone.I16(node + 0x68));
        }
        T6BotRoute.Link LinkAt(int index, int offset)
        {
            uint node = PathNodeAt(nodes, index), links = zone.U32(node + 0x40);
            if (links == 0) throw new InvalidDataException("Active path links have no loaded storage");
            uint link = links + (uint)(offset * L.pathlink_s.Size);
            return new(zone.U16(link + 4), zone.F32(link), zone.U8(link + 8), zone.U8(link + 9 + (uint)team));
        }
        int[]? parent;
        using (T6Profile.Scope(T6ProfileScopes.BotRoute)) parent = T6BotRoute.Search(count, start, end, goal, team, 0x80380, NodeAt, LinkAt);
        if (parent == null) return false;
        T6BotRoute.Smooth(parent, start, end, team, NodeAt, LinkAt, BotNodesSmoothIndices);
        var route = T6BotRoute.Generate(parent, start, end, goal, NodeAt);
        for (int i = 0; i < route.Points.Length; ++i)
        {
            uint point = record + 0xb8 + (uint)(i * 28);
            BotWriteVector(point, route.Points[i].Position);
            mem.I32(point + 24) = route.Points[i].Node;
        }
        mem.U16(record + 0x438) = (ushort)route.Points.Length;
        mem.U16(record + 0x43a) = (ushort)route.Points.Length;
        mem.U16(record + 0x43e) = (ushort)route.Negotiation;
        if (route.Negotiation > 0)
        {
            uint node = PathNodeAt(PathNodes, route.Points[route.Negotiation].Node);
            BitConverter.TryWriteBytes(zone.Span(node + 0x6e, 2), unchecked((short)(zone.I16(node + 0x6e) + 1)));
        }
        mem.U16(record + 0x442) = 0xffff;
        BotWriteVector(record + 0x448, goal);
        BotWriteVector(record + 0x454, origin);
        mem.I32(record + 0x48c) = level_time;
        mem.I32(record + 0x494) = team;
        mem.U32(record + 0x488) = 0x80000u | (route.Truncated ? 4u : 0u);
        BotInitializeLookahead(record);
        // Bot_ClaimPath uses wOrigPathLen, including points initial lookahead trimmed.
        BotClaimPath(record);
        return true;
    }

    static float BotWrapped(float angle) => angle - MathF.Floor(angle / 360f + 0.5f) * 360f;

    // Bot_FireRecoil 0056ff00. Recoil production belongs to the weapon/view layer;
    // callers supply the actual kick velocity instead of synthesizing weapon events.
    internal void Bot_FireRecoil(int clientNum, Vector3 kick)
    {
        if ((uint)clientNum >= level_maxclients || !SV_IsBot(clientNum)) return;
        uint record = BotRecordOfClient(clientNum);
        uint ent = mem.U32(record);
        if (ent != 0 && mem.I32(ent + GE.health) > 0) BotWriteVector(record + 0x500, kick);
    }

    // Bot_KickAngles0056f5d0 selects the model actually in hand, including
    // offhand/melee states, and centers only the dual-wield hands firing now.
    internal static float BotRecoilCenter(IT6WeaponDefs defs, T6PlayerState ps)
    {
        uint weapon = T6BgWeaponsPs.GetViewmodelWeapon(defs, ps);
        if ((weapon & 0xff) == 0) return 2400f;
        T6WeaponVariantDef variant = defs.Variant(weapon);
        if (ps.FWeaponPosFrac > 0.5f)
        {
            T6WeaponDef def = defs.Def(weapon);
            return T6Prone.EffectiveStance(ps.ViewHeightTarget, ps.Waterlevel) switch
            {
                1 => variant.fAdsViewKickCenterSpeed * def.fAdsViewKickCenterProneScale,
                2 => variant.fAdsViewKickCenterSpeed * def.fAdsViewKickCenterDuckedScale,
                _ => variant.fAdsViewKickCenterSpeed
            };
        }
        if (T6BgWeapons.IsDualWield(defs, weapon))
        {
            T6WeaponVariantDef dual = defs.Variant(T6BgWeapons.GetDualWieldWeapon(defs, weapon));
            bool left = ps.WeaponstateLeft is 6 or 0x28, right = ps.Weaponstate is 6 or 0x28;
            if (left) return right ? variant.fHipViewKickCenterSpeed + dual.fHipViewKickCenterSpeed
                : dual.fHipViewKickCenterSpeed;
        }
        return variant.fHipViewKickCenterSpeed;
    }

    internal void Bot_KickAngles(uint record, uint client)
    {
        T6PlayerState ps = LoadPlayerState(mem.U32(record));
        float center = BotRecoilCenter(WeaponDefs, ps);
        for (int slice = 0; slice < 10; ++slice)
            for (uint axis = 0; axis < 3; ++axis)
            {
                uint angleAddress = record + 0x4f4 + axis * 4, velocityAddress = record + 0x500 + axis * 4;
                float angle = mem.F32(angleAddress), velocity = mem.F32(velocityAddress);
                if (angle == 0 && velocity == 0) continue;
                if (angle != 0) velocity += (angle > 0 ? -center : center) * 0.005f;
                float delta = velocity * 0.005f;
                if (angle * delta < 0) delta *= 0.06f;
                float next = angle + delta;
                if (next * angle < 0) next = 0;
                if (next == 0 || MathF.Abs(next) > 10f) velocity = 0;
                mem.F32(angleAddress) = Math.Clamp(next, -10f, 10f);
                mem.F32(velocityAddress) = velocity;
            }
        // Source tail intentionally ignores roll. Once pitch and yaw settle,
        // Pmove's authoritative view angles become the steering basis again.
        if (mem.F32(record + 0x4f4) == 0 && mem.F32(record + 0x4f8) == 0)
        {
            mem.F32(record + 0xa8) = mem.F32(client + GL.playerState_s.viewangles);
            mem.F32(record + 0xac) = mem.F32(client + GL.playerState_s.viewangles + 4);
        }
    }
    void BotSteer(uint record, uint client, Vector3 direction, T6UserCmd cmd, int smoothing = 4)
    {
        Vector3 desired = T6Angles.VecToAngles(direction);
        float desiredYaw = desired.Y, desiredPitch = desired.X;
        // Bot_UpdateSteering00572e10 consumes retained anglesBase. Pmove owns
        // clamped viewangles/delta_angles; they are not the steering integrator.
        float pitch = mem.F32(record + 0xa8);
        float yaw = mem.F32(record + 0xac);
        float ads = mem.F32(client + GL.playerState_s.fWeaponPosFrac);
        float yawRate = T6BotSteering.Rate(DvarFloat("aim_turnrate_yaw"), DvarFloat("aim_turnrate_yaw_ads"), ads);
        float pitchRate = T6BotSteering.Rate(DvarFloat("aim_turnrate_pitch"), DvarFloat("aim_turnrate_pitch_ads"), ads);
        float averagePitch = mem.F32(record + 0xa0), averageYaw = mem.F32(record + 0xa4);
        T6BotSteering.WrapAverage(desiredPitch, desiredYaw, ref averagePitch, ref averageYaw);
        averagePitch = (averagePitch * (smoothing * 2f - 1f) + desiredPitch) / (smoothing * 2f);
        averageYaw = (averageYaw * (smoothing - 1f) + desiredYaw) / smoothing;
        float pitchVelocity = mem.F32(record + 0xb4), yawVelocity = mem.F32(record + 0xb0);
        T6BotSteering.Update(averagePitch, averageYaw, ads, pitchRate, yawRate, DvarFloat("bot_YawSpeed"),
            DvarBool("aim_scale_view_axis"), DvarBool("aim_accel_turnrate_enabled") && !DvarBool("aim_assist_script_disable"),
            DvarFloat("aim_accel_turnrate_lerp"), ref pitchVelocity, ref yawVelocity, ref pitch, ref yaw);
        mem.F32(record + 0xb4) = pitchVelocity;
        mem.F32(record + 0xb0) = yawVelocity;
        mem.F32(record + 0x98) = desiredPitch;
        mem.F32(record + 0x9c) = desiredYaw;
        mem.F32(record + 0xa0) = averagePitch;
        mem.F32(record + 0xa4) = averageYaw;
        mem.F32(record + 0xa8) = pitch;
        mem.F32(record + 0xac) = yaw;
        cmd.AnglesPitch = T6Angles.AngleToUserCmd(pitch - mem.F32(client + GL.playerState_s.delta_angles) + mem.F32(record + 0x4f4));
        cmd.AnglesYaw = T6Angles.AngleToUserCmd(yaw - mem.F32(client + GL.playerState_s.delta_angles + 4) + mem.F32(record + 0x4f8));
        cmd.AnglesRoll = T6Angles.AngleToUserCmd(mem.F32(record + 0x4fc) + mem.F32(client + GL.playerState_s.delta_angles + 8));
    }

    void BotReleasePassedNegotiation(uint record, int index)
    {
        int active = mem.I16(record + 0x43e);
        if (active <= 0 || active == index) return;
        int nodeIndex = mem.I32(record + 0xb8 + (uint)(active * 0x1c) + 0x18);
        uint node = PathNodeAt(PathNodes, nodeIndex);
        XMemory zone = Database.Memory;
        BitConverter.TryWriteBytes(zone.Span(node + 0x6e, 2), unchecked((short)(zone.I16(node + 0x6e) - 1)));
        mem.U16(record + 0x43e) = 0;
        mem.U16(record + 0x442) = 0xffff;
        mem.U16(record + BotRecordButtons) &= unchecked((ushort)~0x10);
    }

    // ===== server 00572e10: Bot_UpdateSteering(bot, cmd) =====
    // Runs steering integration on the already-computed anglesAverage without modifying anglesDesired/anglesAverage.
    void BotUpdateSteeringOnly(uint record, uint client, T6UserCmd cmd)
    {
        float pitch = mem.F32(record + 0xa8);
        float yaw = mem.F32(record + 0xac);
        float ads = mem.F32(client + GL.playerState_s.fWeaponPosFrac);
        float yawRate = T6BotSteering.Rate(DvarFloat("aim_turnrate_yaw"), DvarFloat("aim_turnrate_yaw_ads"), ads);
        float pitchRate = T6BotSteering.Rate(DvarFloat("aim_turnrate_pitch"), DvarFloat("aim_turnrate_pitch_ads"), ads);
        float averagePitch = mem.F32(record + 0xa0), averageYaw = mem.F32(record + 0xa4);
        float pitchVelocity = mem.F32(record + 0xb4), yawVelocity = mem.F32(record + 0xb0);
        T6BotSteering.Update(averagePitch, averageYaw, ads, pitchRate, yawRate, DvarFloat("bot_YawSpeed"),
            DvarBool("aim_scale_view_axis"), DvarBool("aim_accel_turnrate_enabled") && !DvarBool("aim_assist_script_disable"),
            DvarFloat("aim_accel_turnrate_lerp"), ref pitchVelocity, ref yawVelocity, ref pitch, ref yaw);
        mem.F32(record + 0xb4) = pitchVelocity;
        mem.F32(record + 0xb0) = yawVelocity;
        mem.F32(record + 0xa8) = pitch;
        mem.F32(record + 0xac) = yaw;
        cmd.AnglesPitch = T6Angles.AngleToUserCmd(pitch - mem.F32(client + GL.playerState_s.delta_angles) + mem.F32(record + 0x4f4));
        cmd.AnglesYaw = T6Angles.AngleToUserCmd(yaw - mem.F32(client + GL.playerState_s.delta_angles + 4) + mem.F32(record + 0x4f8));
        cmd.AnglesRoll = T6Angles.AngleToUserCmd(mem.F32(record + 0x4fc) + mem.F32(client + GL.playerState_s.delta_angles + 8));
    }

    // ===== server 005739e0: Bot_InvalidatePath(bot) =====
    // Scans active path points from start to goal; if any owned node has a disconnected link, clears the path.
    internal void Bot_InvalidatePath(uint record)
    {
        int length = mem.I16(record + 0x438);
        if (length <= 0) return;
        XMemory zone = Database.Memory;
        for (int i = length - 1; i >= 0; --i)
        {
            int nodeIndex = mem.I32(record + 0xb8 + (uint)(i * 28) + 24);
            if (nodeIndex < 0) continue;
            uint node = PathNodeAt(PathNodes, nodeIndex);
            uint totalLinks = zone.U16(node + (uint)L.pathnode_constant_t.totalLinkCount);
            uint links = zone.U32(node + (uint)L.pathnode_constant_t.Links);
            if (links == 0) continue;
            for (uint linkIndex = 0; linkIndex < totalLinks; ++linkIndex)
            {
                uint link = links + linkIndex * (uint)L.pathlink_s.Size;
                if (zone.U8(link + (uint)L.pathlink_s.disconnectCount) != 0)
                {
                    BotClearPath(record);
                    return;
                }
            }
        }
    }

    // ===== server 0056e2e0: Bot_InvalidatePaths() =====
    internal void Bot_InvalidatePaths()
    {
        int maxClients = Math.Min(Math.Max(DvarInt("com_maxclients"), 0), svs_clients.Length);
        for (int slot = 0; slot < maxClients; ++slot)
        {
            client_t cl = svs_clients[slot];
            if (cl.state == CS_ACTIVE && cl.bIsTestClient)
                Bot_InvalidatePath(BotRecordOfClient(slot));
        }
    }

    // Bot_Think 0056db70 (source_part14:2608): failsafe, throwback grenade, pending grenade,
    // weapon, current goal, ladder override, script look-at. Fire decisions remain owned by retail bot GSC.
    internal void Bot_Think(uint record, uint client, T6UserCmd cmd)
    {
        uint ent = mem.U32(record);
        Vector3 origin = BotVector(ent + GE.r_currentOrigin);
        uint failsafe = mem.U32(record + BotFailsafe);
        if (failsafe != 0)
        {
            if ((mem.U32(client + GL.playerState_s.pm_flags) & 8) != 0) { cmd.Forwardmove = 127; cmd.Rightmove = 0; return; }
            Vector3 direction = BotNodePosition(failsafe) - origin;
            if (direction.LengthSquared() >= 225f)
            {
                float[] body = G_GetPlayerBodyViewOrigin(client);
                BotProjectMovement(ent, BotNormalized(BotNodePosition(failsafe) - new Vector3(body[0], body[1], body[2])), 127, cmd);
            }
            else
            {
                cmd.Forwardmove = 0;
                cmd.Rightmove = 0;
                Scr_AddNode((int)((failsafe - PathNodes) / L.pathnode_t.Size));
                GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["goal"], 1);
            }
            return;
        }
        // Retail 0056dba9..0056dbe0: grenade throwback once per second when a live grenade is in range.
        if (mem.I32(client + GL.playerState_s.throwBackGrenadeTimeLeft) > 0 && level_time == (level_time / 1000) * 1000)
            cmd.ButtonBits0 = (cmd.ButtonBits0 & 0x3fedffffu) | CmdFrag;
        if ((mem.U32(record + 0x84) & 0xff) != 0)
        {
            if (!BotTossGrenade(record, client, cmd))
                mem.U32(record + 0x84) = 0;
            if (mem.I32(client + GL.playerState_s.weaponstate) == 0x1d)
                mem.U32(record + 0x84) = 0;
            return;
        }
        int state = mem.I32(client + GL.playerState_s.weaponstate);
        if ((state == 0 || state is >= 0x24 and <= 0x26 || state is >= 0xb and <= 0x12)
            && (mem.U32(client + GL.playerState_s.weapFlags) & 0x200) == 0)
            cmd.WeaponData = mem.U32(record + BotRecordWeapon);
        int goalOffset = T6BotGoals.Current(mem.Bytes(record, (int)BotRecordSize));
        if (goalOffset >= 0) BotSeek(record, client, record + (uint)goalOffset, cmd);
        if ((mem.U32(client + GL.playerState_s.pm_flags) & 8) != 0) { cmd.Forwardmove = 127; cmd.Rightmove = 0; return; }
        if (BotHasLookAt(record)) BotSteer(record, client, BotNormalized(BotVector(record + BotLookAt) - BotEye(ent)), cmd);
    }
}
