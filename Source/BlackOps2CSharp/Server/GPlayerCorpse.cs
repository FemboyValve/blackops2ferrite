using System.Numerics;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    sealed class PlayerCorpse
    {
        public int Entity = -1, Time, Legs, Torso, LastMotionTime;
        public bool Falling;
        public T6PlayerAnimTreeIdentity? Tree;
    }
    readonly PlayerCorpse[] playerCorpses = [new(), new(), new(), new()];

    void RegisterPlayerCorpseBuiltins()
    {
        Method(0x00827040, (g, e) => g.PlayerCmd_ClonePlayer(e));
        Method(0x00678460, (g, e) => g.GScr_StartRagdoll(e));
        Method(0x005c4590, (g, e) => g.GScr_GetCorpseAnim(e));
        Method(0x004dbd70, (g, e) => g.GScr_IsRagdoll(e));
        Method(0x00473bb0, (g, e) => g.GScr_LaunchRagdoll(e));
        Fn(0x008514b0, g => g.Scr_PhysicsExplosionSphere());
        Fn(0x00848070, g => g.GScr_AnimHasNotetrack());
        Fn(0x00848010, g => g.GScr_GetAnimLength());
        Fn(0x008480c0, g => g.GScr_GetNotetrackTimes());
    }

    void ResetPlayerCorpses()
    {
        foreach (var corpse in playerCorpses) { corpse.Entity = -1; corpse.Tree = null; }
        LevelI32(GL.level_locals_t.currentPlayerClone) = 0;
    }

    void FreePlayerCorpse(uint ent)
    {
        int number = T6GameMemory.EntNum(ent);
        foreach (var corpse in playerCorpses)
            if (corpse.Entity == number)
            {
                if (mem.U8(ent + GE.r_linked) != 0) SV_UnlinkEntity(ent);
                corpse.Entity = -1; corpse.Tree = null;
            }
    }

    int G_GetFreePlayerCorpseIndex()
    {
        int farthest = 0;
        float distance = -1;
        Vector3 origin = Vector3.Zero;
        for (int n = 0; n < level_maxclients; ++n)
            if (mem.U8(T6GameMemory.Ent(n) + GE.r_inuse) != 0) { origin = EntOrigin(T6GameMemory.Ent(n)); break; }
        for (int i = 0; i < playerCorpses.Length; ++i)
        {
            if (playerCorpses[i].Entity == -1) return i;
            float candidate = Vector3.DistanceSquared(origin, EntOrigin(T6GameMemory.Ent(playerCorpses[i].Entity)));
            if (candidate > distance) { distance = candidate; farthest = i; }
        }
        G_FreeEntity(T6GameMemory.Ent(playerCorpses[farthest].Entity));
        return farthest;
    }

    // G_SpawnPlayerClone 00602b00: four reserved entities, initialized before map entity spawning (num_entities=0x6e).
    uint G_SpawnPlayerClone()
    {
        int index = LevelI32(GL.level_locals_t.currentPlayerClone) & 3;
        LevelI32(GL.level_locals_t.currentPlayerClone) = (index + 1) & 3;
        uint ent = T6GameMemory.Ent(18 + index);
        uint previousFlags = mem.U32(ent + GE.s_eFlags);
        if (mem.U8(ent + GE.r_inuse) != 0) G_FreeEntity(ent);
        G_InitGentity(ent);
        mem.U32(ent + GE.s_eFlags) = ~previousFlags & 2;
        mem.I16(ent + GL.entityState_s.lerp + GL.LerpEntityState.useCount) = (short)(mem.I32(ent + GE.useCount) + 1);
        return ent;
    }

    // PlayerCmd_ClonePlayer 00586af0, t6mp method 00827040.
    void PlayerCmd_ClonePlayer(scr_entref_t entref)
    {
        uint player = PlayerOfEntref(entref), client = mem.U32(player + GE.client);
        int duration = GscVm.Scr_GetInt(inst, 0);
        T6ServerDObj? original = Com_GetServerDObj(mem.I32(player + GE.s_number));
        if (original is null) { GscVm.Scr_AddUndefined(inst); return; }
        uint ent = G_SpawnPlayerClone();
        int number = T6GameMemory.EntNum(ent);
        var ps = LoadPlayerState(player);
        mem.U8(ent + GL.entityState_s.clientNum) = (byte)ps.ClientNum;
        mem.U32(ent + GE.s_eFlags) = (ps.EFlags & 0xfffffffd) | (mem.U32(ent + GE.s_eFlags) & 2) | 0x40010;
        mem.U32(ent + GE.s_lerp + GL.LerpEntityState.eFlags2) = ps.EFlags2 & 0x200000;
        mem.I16(ent + GE.s_eType) = 2;
        mem.U8(ent + GL.gentity_t.physicsObject) = 1;
        mem.U16(ent + GE.model) = mem.U16(player + GE.model);
        mem.U32(ent + GL.entityState_s.renderOptions) = mem.U32(player + GL.entityState_s.renderOptions);
        Vector3 origin = ps.Origin, angles = ItemVector(player + GE.r_currentAngles);
        Vector3 velocity = ps.Velocity;
        velocity.X = MathF.Min(velocity.X, 80); velocity.Y = MathF.Min(velocity.Y, 80);
        CorpseTrajectory(ent + GE.s_pos, 6, origin, velocity, level_time);
        CorpseTrajectory(ent + GE.s_apos, 0, angles, Vector3.Zero, 0);
        ItemVector(ent + GE.r_currentOrigin, origin); ItemVector(ent + GE.r_currentAngles, angles);
        bool hideShield = (ps.WeaponData & 0xff) != 0 && (ps.StowedWeapon & 0xff) != 0 &&
            WeaponDefs.Def(ps.WeaponData).offhandSlot == T6OffhandSlot.OFFHAND_SLOT_SPECIFIC_USE &&
            WeaponDefs.Def(ps.StowedWeapon).weapType == T6WeapType.WEAPTYPE_RIOTSHIELD;
        mem.U32(ent + GL.entityState_s.lerp + GL.LerpEntityState.u + 16) = hideShield ? 0 : ps.StowedWeapon;
        mem.U8(ent + GL.entityState_s.lerp + GL.LerpEntityState.u + 33) = hideShield ? (byte)0 : mem.U8(player + GL.entityState_s.lerp + GL.LerpEntityState.u + 33);
        mem.I32(ent + GL.gentity_t.field36_0x22c) = level_time;
        int index = G_GetFreePlayerCorpseIndex();
        var corpse = playerCorpses[index];
        corpse.Entity = number; corpse.Time = corpse.LastMotionTime = level_time;
        corpse.Tree = original.AnimationTree ?? playerAnimTree_ ?? throw Trap(0x00827040, "cloneplayer: player animation tree is not initialized");
        corpse.Falling = true; corpse.Legs = ps.LegsAnim; corpse.Torso = ps.TorsoAnim;
        mem.I32(client + GL.playerState_s.corpseIndex) = index;
        mem.I32(ent + GL.entityState_s.un2) = ps.LegsAnim;
        mem.I32(ent + GL.entityState_s.un2 + 4) = ps.TorsoAnim;
        mem.U8(ent + GE.r_svFlags) = 2;
        mem.I16(ent + GE.s_groundEntityNum) = EntityNone;
        mem.Bytes(player + GE.r_mins, 24).CopyTo(mem.Bytes(ent + GE.r_mins, 24));
        mem.U32(ent + GE.clipmask) = 0x10001;
        mem.U32(ent + GE.r_contents) = 0x4004000;
        mem.I32(ent + GE.nextthink) = level_time + duration;
        mem.U8(ent + GE.handler) = 16;
        serverDObjs_[number] = new T6ServerDObj
        {
            AnimationTree = corpse.Tree,
            Entity = number, Models = original.Models, Shapes = original.Shapes, ParentTags = original.ParentTags,
            ParentModels = original.ParentModels, IgnoreCollision = original.IgnoreCollision,
            AttachmentTranslations = original.AttachmentTranslations, AttachmentRotations = original.AttachmentRotations,
            Radius = original.Radius,
            Playback = original.Playback.Select(p => new T6PlayerPoseSampler.Playback
            {
                Legs = p.Legs, Torso = p.Torso, LegsStart = p.LegsStart, TorsoStart = p.TorsoStart,
                LastTime = p.LastTime, Pose = (T6BoneSample[])p.Pose.Clone(),
                LocalPose = (T6BoneSample[])p.LocalPose.Clone(),
            }).ToArray(),
        };
        SV_LinkEntity(ent);
        Scr_AddEntity(ent);
    }

    void CorpseTrajectory(uint tr, byte type, Vector3 origin, Vector3 velocity, int time)
    {
        mem.U8(tr) = type; mem.I32(tr + 4) = time; mem.I32(tr + 8) = 0;
        ItemVector(tr + 12, origin); ItemVector(tr + 24, velocity);
    }

    // GScr_StartRagdoll 005e6440: the server marks trajectories; client skeletal physics consumes these types.
    void GScr_StartRagdoll(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        if (GscVm.Scr_GetNumParam(inst) != 0) _ = GscVm.Scr_GetInt(inst, 0);
        foreach (uint tr in new[] { ent + GE.s_pos, ent + GE.s_apos })
            mem.U8(tr) = mem.U8(tr) switch { 1 => 14, 6 => 13, _ => 12 };
    }

    // G_RunCorpse 005b7c70 / G_RunCorpseMove 005b7270 / G_RunCorpseAnimate 005b7bb0.
    void G_RunCorpse(uint ent)
    {
        var corpse = playerCorpses.FirstOrDefault(c => c.Entity == T6GameMemory.EntNum(ent));
        if (corpse is null) { G_RunThink(ent); return; }
        G_RunCorpseMove(ent, corpse);
        if (mem.U8(ent + GE.r_inuse) == 0) return;
        if (Com_GetServerDObj(corpse.Entity) is { } dobj)
            for (int i = 0; i < dobj.Models.Length; ++i)
                PoseSampler.Sample(dobj.Models[i], corpse.Legs, corpse.Torso, level_time, dobj.Playback[i]);
        G_RunThink(ent);
    }

    void G_RunCorpseMove(uint ent, PlayerCorpse corpse)
    {
        uint tr = ent + GE.s_pos;
        bool ragdoll = mem.U8(tr) is >= 12 and <= 14;
        var dobj = Com_GetServerDObj(corpse.Entity);
        Vector3 delta = dobj is { Playback.Length: > 0 }
            ? CorpseRootTranslation(corpse.Legs, corpse.LastMotionTime, level_time, dobj.Playback[0].LegsStart) : Vector3.Zero;
        corpse.LastMotionTime = level_time;
        bool moving = delta.LengthSquared() > 1;
        if (!corpse.Falling && !moving) return;
        mem.U8(tr) = corpse.Falling ? ragdoll ? (byte)13 : (byte)6 : ragdoll ? (byte)14 : (byte)1;
        Span<float> evaluated = stackalloc float[3];
        if (mem.U8(tr) is 1 or 14) ItemVector(tr + 12).CopyTo(evaluated);
        else BG_EvaluateTrajectory(tr, level_time, evaluated);
        Vector3 start = EntOrigin(ent), end = new(evaluated[0], evaluated[1], evaluated[2]);
        Vector3 worldDelta = Vector3.Zero;
        if (moving)
        {
            T6View.AngleVectors(ItemVector(ent + GE.r_currentAngles), out var forward, out var right, out _);
            worldDelta = forward * delta.X - right * delta.Y;
            end += worldDelta;
        }
        int owner = mem.U16(ent + GE.r_ownerNum);
        int pass = owner == 0 ? EntityNone : owner - 1;
        Vector3 mins = ItemVector(ent + GE.r_mins), maxs = ItemVector(ent + GE.r_maxs);
        uint mask = mem.U32(ent + GE.clipmask);
        T6Trace trace = GTraceWorld.HandlerTrace(start, mins, maxs, end, pass, mask);
        Vector3 at = Vector3.Lerp(start, end, trace.Fraction);
        ItemVector(ent + GE.r_currentOrigin, at);
        SV_LinkEntity(ent); G_RunThink(ent);
        if (mem.U8(ent + GE.r_inuse) == 0) return;
        float fraction = trace.StartSolid ? 0 : trace.Fraction;
        if (fraction == 1)
        {
            if (!corpse.Falling || moving)
            {
                CorpseTrajectory(tr, ragdoll ? (byte)14 : (byte)1, at, Vector3.Zero, 0);
                var support = GTraceWorld.HandlerTrace(at, mins, maxs, end - Vector3.UnitZ, pass, mask);
                if (support.Fraction == 1 && !support.StartSolid)
                {
                    corpse.Falling = true;
                    CorpseTrajectory(tr, ragdoll ? (byte)13 : (byte)6, at, worldDelta, level_time);
                }
            }
        }
        else
        {
            if (SV_PointContents(at, -1, 0x80000000) != 0) { G_FreeEntity(ent); return; }
            if (!corpse.Falling) return;
            if (trace.AllSolid)
            {
                var raised = at + Vector3.UnitZ * 32; // TEST_bullet_wh[0], decoded retail data.
                var correction = GTraceWorld.HandlerTrace(raised, mins, maxs, end, pass, mask & 0xfffeffff);
                trace = correction;
                if (!correction.AllSolid) { at = Vector3.Lerp(raised, at, correction.Fraction); ItemVector(ent + GE.r_currentOrigin, at); }
            }
            G_BounceCorpse(ent, corpse, trace, at, ragdoll);
        }
    }

    void G_BounceCorpse(uint ent, PlayerCorpse corpse, T6Trace trace, Vector3 at, bool ragdoll)
    {
        uint tr = ent + GE.s_pos;
        ItemVector(tr + 24, Vector3.Zero);
        if (!trace.AllSolid && trace.Normal.Z <= 0)
        {
            at += trace.Normal;
            ItemVector(ent + GE.r_currentOrigin, at); ItemVector(tr + 12, at); mem.I32(tr + 4) = level_time;
            return;
        }
        corpse.Falling = false;
        CorpseTrajectory(tr, ragdoll ? (byte)14 : (byte)1, at, Vector3.Zero, 0);
        int ground = TraceEntityHitId(trace);
        mem.I16(ent + GE.s_groundEntityNum) = (short)ground;
        mem.U32(T6GameMemory.Ent(ground) + GE.flags) |= 0x100000;
        if (!trace.AllSolid) OrientItemToGround(ent, trace.Normal, false);
        else CorpseTrajectory(ent + GE.s_apos, 0, ItemVector(ent + GE.r_currentAngles), Vector3.Zero, 0);
        SV_LinkEntity(ent);
    }

    // XAnim delta translation: compressed key values already contain their quantization factor in size.xyz.
    Vector3 CorpseRootTranslation(int animation, int from, int to, int start)
    {
        string? name = PoseSampler.AnimationName(animation);
        if (name is null || Database.Find(XAssetType.XAnimParts, name) is not { } asset) return Vector3.Zero;
        var zone = Database.Memory;
        uint parts = asset.Header, delta = zone.U32(parts + L.XAnimParts.deltaPart);
        if (delta == 0 || (zone.U8(parts + L.XAnimParts.bDelta) == 0 && zone.U8(parts + L.XAnimParts.bDelta3D) == 0)) return Vector3.Zero;
        uint trans = zone.U32(delta + L.XAnimDeltaPart.trans);
        if (trans == 0) return Vector3.Zero;
        int size = zone.U16(trans), frames = zone.U16(parts + L.XAnimParts.numframes);
        if (size == 0 || frames == 0) return Vector3.Zero;
        uint data = trans + L.XAnimPartTrans.u;
        uint values = zone.U32(data + L.XAnimPartTransFrames.frames), indices = data + L.XAnimPartTransFrames.indices;
        bool small = zone.U8(trans + L.XAnimPartTrans.smallTrans) != 0;
        Vector3 minimum = new(zone.F32(data), zone.F32(data + 4), zone.F32(data + 8));
        Vector3 scale = new(zone.F32(data + 12), zone.F32(data + 16), zone.F32(data + 20));
        int Key(int index) => frames < 256 ? zone.U8(indices + (uint)index) : zone.U16(indices + (uint)index * 2);
        Vector3 Value(int index)
        {
            uint address = values + (uint)(index * (small ? 3 : 6));
            Vector3 encoded = small ? new(zone.U8(address), zone.U8(address + 1), zone.U8(address + 2))
                : new(zone.U16(address), zone.U16(address + 2), zone.U16(address + 4));
            return minimum + encoded * scale;
        }
        Vector3 Sample(int time)
        {
            float frame = MathF.Max(0, (time - start) * .001f * zone.F32(parts + L.XAnimParts.framerate));
            bool loop = zone.U8(parts + L.XAnimParts.bLoop) != 0;
            int cycles = loop ? (int)(frame / frames) : 0;
            frame = loop ? frame % frames : MathF.Min(frame, frames);
            int i = 0;
            while (i < size && Key(i + 1) <= frame) ++i;
            int j = Math.Min(i + 1, size), left = Key(i), right = Key(j);
            float weight = right == left ? 0 : (frame - left) / (right - left);
            return Vector3.Lerp(Value(i), Value(j), Math.Clamp(weight, 0, 1)) + (Value(size) - Value(0)) * cycles;
        }
        return Sample(to) - Sample(from);
    }
}
