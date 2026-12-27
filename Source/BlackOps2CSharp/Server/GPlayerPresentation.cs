using System.Numerics;
using T6.Content.Loader;
using T6.Content;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    internal const string PlayerPresentationExtension = "t6.player-models";
    internal const string MissileStateExtension = "t6.missile-states";

    // How the pose of a live player (eType 1) reaches a recipient (Docs/T6ClientAnimation.md).
    //  Wire:    every bone pose of every model rides the snapshot (the original lane; the model record has no flags).
    //  Derived: the record carries only the replicated animation numbers (legsAnim / torsoAnim) and the attachment transform; the
    //           recipient animates the models itself (T6DerivedPlayerPoses) and the server does not compose the pose at all.
    //  Compare: both, so a recipient can measure its own result against the server's (T6DerivedPlayerPoses.Comparison).
    // T6_PLAYER_POSES=wire|derived|compare chooses for every recipient. Without it the host's own (in-process) client keeps Wire and a
    // remote client (IsRemoteRecipient) gets Derived. Corpses (2), items (3) and missiles (4) always keep Wire: their
    // client-side animation is the next step of the document.
    internal enum PlayerPoseWire { Wire, Derived, Compare }
    static PlayerPoseWire ParsePoseWire(PlayerPoseWire fallback) => Environment.GetEnvironmentVariable("T6_PLAYER_POSES")?.Trim().ToLowerInvariant() switch
    {
        "wire" => PlayerPoseWire.Wire, "derived" => PlayerPoseWire.Derived, "compare" => PlayerPoseWire.Compare, _ => fallback,
    };
    internal static readonly PlayerPoseWire PlayerPoseWireDefault = ParsePoseWire(PlayerPoseWire.Wire);
    internal static readonly PlayerPoseWire PlayerPoseWireRemote = ParsePoseWire(PlayerPoseWire.Derived); // compare clean 2026-12-02: two_matches_tdm_raid, 17400 entity snapshots, 0 bones over tolerance (max 0.08 deg)
    /// <summary>True for a slot whose snapshots leave the process (set by the network endpoint's owner); null: every recipient is local.</summary>
    internal Func<int, bool>? IsRemoteRecipient { get; set; }
    PlayerPoseWire PoseWireFor(int client) => IsRemoteRecipient?.Invoke(client) == true ? PlayerPoseWireRemote : PlayerPoseWireDefault;

    // The extension builders write into one retained stream (they do not nest); the blob is its copy.
    readonly MemoryStream extensionStream_ = new();
    BinaryWriter? extensionWriter_;
    BinaryWriter ExtensionWriter()
    {
        extensionStream_.SetLength(0);
        return extensionWriter_ ??= new BinaryWriter(extensionStream_);
    }

    // Snapshot-owned retail entity images; hidden/future missiles remain available for client state transitions.
    internal byte[] BuildMissileStates(int localClient) => BuildMissileStates(localClient, false);

    internal byte[] BuildMissileStates(int localClient, bool includeSelf)
    {
        BinaryWriter output = ExtensionWriter();
        MemoryStream bytes = extensionStream_;
        output.Write(2);
        var slots = new SortedSet<int>();
        for (int slot = 0; slot < T6GameMemory.MAX_GENTITIES; ++slot)
        {
            uint ent = T6GameMemory.Ent(slot);
            if (PresentationVisibleTo(ent, localClient, includeSelf) && mem.I16(ent + GE.s_eType) == 4)
                slots.Add(slot);
        }
        var pending = new Queue<int>(slots);
        while (pending.TryDequeue(out int child))
        {
            int parent = mem.U16(T6GameMemory.Ent(child) + GL.entityState_s.clientLinkInfo) - 1;
            if (parent is >= 0 and < 1023 && PresentationVisibleTo(T6GameMemory.Ent(parent), localClient, includeSelf) && slots.Add(parent))
                pending.Enqueue(parent);
        }
        output.Write(slots.Count);
        foreach (int slot in slots)
        {
            uint ent = T6GameMemory.Ent(slot);
            output.Write(slot); output.Write(mem.I32(ent + GL.gentity_t.useCount));
            output.Write(GL.entityState_s.Size);
            output.Write(mem.Bytes(ent + GL.gentity_t.s, GL.entityState_s.Size));
            int parent = mem.U16(ent + GL.entityState_s.clientLinkInfo) - 1;
            bool valid = parent is >= 0 and < 1023 && slots.Contains(parent);
            output.Write(valid);
            output.Write(valid ? mem.I32(T6GameMemory.Ent(parent) + GL.gentity_t.useCount) : -1);
            uint tagInfo = mem.U32(ent + GL.gentity_t.tagInfo);
            bool tagged = valid && (mem.U8(ent + GL.entityState_s.clientLinkInfo + 3) & 2) == 0;
            output.Write(tagged);
            if (tagged)
            {
                if (tagInfo == 0) throw new InvalidDataException("Linked snapshot entity has no source tagInfo.");
                ushort name = mem.U16(tagInfo + TagName);
                int index = SV_DObjGetBoneIndex(T6GameMemory.Ent(parent), name);
                if (name == 0 || index < 0) throw new InvalidDataException("Linked snapshot entity has no authored parent tag.");
                var bone = ServerDObjBoneSample(T6GameMemory.Ent(parent), index);
                output.Write(bone.Rotation.X); output.Write(bone.Rotation.Y); output.Write(bone.Rotation.Z); output.Write(bone.Rotation.W);
                output.Write(bone.Translation.X); output.Write(bone.Translation.Y); output.Write(bone.Translation.Z); output.Write(bone.TransWeight);
            }
        }
        return bytes.ToArray();
    }

    bool PresentationVisibleTo(uint ent, int client, bool includeSelf = false)
    {
        if ((!includeSelf && mem.I32(ent + GE.s_number) == client) || mem.U8(ent + GE.r_inuse) == 0 ||
            (mem.U8(ent + GE.r_svFlags) & 1) != 0 ||
            (mem.U32(ent + GL.entityState_s.clientMask) & (1u << (client & 31))) != 0) return false;
        // SV packet source_part125: locally linked objects are omitted except
        // entity types 4/11 and entities carrying a loop sound.
        short type = mem.I16(ent + GE.s_eType);
        if (includeSelf || type is 4 or 11 || mem.U32(ent + GL.entityState_s.loopSoundId) != 0) return true;
        HashSet<int>? seen = null;                              // only a linked entity has ancestors to remember
        int parent = mem.U16(ent + GL.entityState_s.clientLinkInfo) - 1;
        while (parent is >= 0 and < 1023)
        {
            if (parent == client) return false;
            if (!(seen ??= []).Add(parent)) throw new InvalidDataException("Cyclic snapshot entity ancestry.");
            uint ancestor = T6GameMemory.Ent(parent);
            if (mem.U8(ancestor + GE.r_inuse) == 0 || (mem.U8(ancestor + GE.r_svFlags) & 1) != 0) break;
            parent = mem.U16(ancestor + GL.entityState_s.clientLinkInfo) - 1;
        }
        return true;
    }


    // Full loopback snapshot extension for the player models. All choices come from the authoritative entity,
    // client state and weapon registry; the presentation never creates bot clients or chooses their loadouts.
    // Snapshot transport: the model name and bone-name table of each model is sent once per client (and refreshed once
    // per second of server time), after which a snapshot carries only model ids and bone poses; see T6PresentationWireWriter.
    readonly List<int> presentationPlayers_ = new(64);
    readonly T6PresentationWireWriter presentationWire_ = new(T6GameMemory.MAX_CLIENTS, 1000);
    /// <summary>Counters: lanes rebuilt because the blob did not fit the message room, the live players that went out derived because of it, and
    /// the lanes left out of a snapshot because even that did not fit.</summary>
    internal int PresentationLaneTrims, PresentationPlayersDemoted, PresentationLanesOmitted;

    // The bone poses are 28 bytes per bone per snapshot and change every tick, so they are what can push a 64 KiB message over its limit
    // (issue 1213). A transport with a message limit says how large the lane may be (ISnapshotTransport.SnapshotLaneRoom: the limit minus what
    // the other sections need, a margin, and what recent overflows taught). The lane is built as usual; only when the finished blob (the model
    // definitions of the packet included) does not fit are the farthest live players of the recipient sent derived, which the recipient animates
    // itself (compare-clean), until it does. Nothing is demoted under a transport without a limit, nor in compare mode. Retail has no pose lane.
    // What cannot be demoted (corpses, items, missiles, players an entity controller poses or whose pose is not ready, and the model
    // definitions) may still not fit once every live player is derived: the lane is then omitted from this snapshot (null), so the retail
    // snapshot always fits. The recipient keeps the last state it holds for the lane (a snapshot without the lane changes nothing there) and the
    // definitions this blob would have carried are taken back (UndoFinish), so the first snapshot that carries the lane again defines them.
    internal byte[]? BuildPlayerPresentation(int localClient)
    {
        byte[] blob = BuildPlayerPresentationCore(localClient, null);
        int room = PoseWireFor(localClient) == PlayerPoseWire.Wire ? Transport?.SnapshotLaneRoom(localClient) ?? -1 : -1;
        if (room < 0 || blob.Length <= room) return blob;

        // live players that can be animated by the recipient, nearest to the recipient's own entity first (slot order breaks ties): the
        // blob keeps its slot order, so the delta against the previous frame stays small
        uint self = T6GameMemory.Ent(localClient);
        var ranked = new List<(int Slot, float Distance, int Cost)>();
        foreach (int slot in presentationPlayers_)
        {
            uint ent = T6GameMemory.Ent(slot);
            if (mem.I16(ent + GE.s_eType) != 1 || Com_GetServerDObj(slot) is not { } dobj || !IsDerivable(ent, dobj, dobj.Models.Length)) continue;
            float distance = 0;
            for (uint axis = 0; axis < 3; ++axis)
            {
                float d = mem.F32(ent + GE.r_currentOrigin + axis * 4) - mem.F32(self + GE.r_currentOrigin + axis * 4);
                distance += d * d;
            }
            int bones = 0;
            foreach (uint header in dobj.Models) bones += PoseSampler.Model(header).Bones.Count;
            ranked.Add((slot, distance, bones * 28));
        }
        ranked.Sort((a, b) => a.Distance != b.Distance ? a.Distance.CompareTo(b.Distance) : a.Slot.CompareTo(b.Slot));
        long allowed = ranked.Sum(r => (long)r.Cost) - (blob.Length - room);
        for (int attempt = 0; ; ++attempt)
        {
            presentationWire_.UndoFinish();          // the dropped blob never reached the recipient: its definitions are still owed
            var kept = new HashSet<int>();
            long used = 0;
            if (attempt < 3)
                foreach (var r in ranked)
                {
                    if (used + r.Cost > allowed) break;
                    kept.Add(r.Slot);
                    used += r.Cost;
                }
            blob = BuildPlayerPresentationCore(localClient, kept);
            ++PresentationLaneTrims;
            PresentationPlayersDemoted += ranked.Count - kept.Count;
            if (blob.Length <= room) return blob;
            if (kept.Count == 0)
            {
                // nothing is left to demote and the rest still does not fit: no lane this snapshot rather than an overflow of the whole message
                presentationWire_.UndoFinish();
                ++PresentationLanesOmitted;
                return null;
            }
            allowed = used - (blob.Length - room);
        }
    }

    // A live player's models are posed by its animation numbers alone (UpdatePlayerPose: no entity controller); only then can the recipient
    // animate them itself. The pose is what UpdatePlayerPose last sampled: the Playback's own animation numbers and clip clocks, which are
    // what the client needs (not the playerState read now, nor the snapshot time: the sample may be older than either).
    bool IsDerivable(uint ent, T6ServerDObj dobj, int modelCount) =>
        mem.I16(ent + GE.s_eType) == 1 && mem.U32(ent + GE.client) != 0 && modelCount != 0 &&
        dobj.Playback.Length == modelCount && dobj.Playback[0].LastTime != int.MinValue && dobj.Playback[0].Legs != -1 &&
        dobj.Playback[0].Torso != -1 && ServerDObjControllers(dobj) == null;

    internal byte[] BuildArchivedPlayerPresentation(int localClient) =>
        BuildPlayerPresentationCore(localClient, null, includeSelf: true, selfContained: true);

    /// <param name="wireKept">Null: every player takes the recipient's pose mode. Else (a Wire recipient that is short of room): only these
    /// live players keep their wire poses, the others go out derived.</param>
    byte[] BuildPlayerPresentationCore(int localClient, HashSet<int>? wireKept, bool includeSelf = false, bool selfContained = false)
    {
        BinaryWriter output = ExtensionWriter();
        MemoryStream bytes = extensionStream_;
        var wire = presentationWire_;
        BinaryWriter body = wire.Begin(localClient, archiveClientGenerations[localClient], Transport, Database, svs_time, selfContained);
        var poseWire = PoseWireFor(localClient);
        var players = presentationPlayers_;
        players.Clear();
        for (int slot = 0; slot < T6GameMemory.MAX_GENTITIES; ++slot)
        {
            uint ent = T6GameMemory.Ent(slot);
            short type = mem.I16(ent + GE.s_eType);
            if ((!includeSelf && slot == localClient) || !PresentationVisibleTo(ent, localClient, includeSelf)) continue;
            // CG_Missile (t6mp 007a1450): hidden and not-yet-launched missiles have no scene submission.
            if (type == 4 && ((mem.U32(ent + GE.s_eFlags) & 0x20) != 0 || level_time < mem.I32(ent + GrenadeStateLaunchTime))) continue;
            if (type is 2 or 3 or 4 || type == 1 && slot < level_maxclients &&
                mem.I32(T6GameMemory.Client(slot) + GC.sess_connected) == CON_CONNECTED)
                players.Add(slot);
        }
        body.Write(players.Count);
        foreach (int slot in players)
        {
            uint ent = T6GameMemory.Ent(slot);
            body.Write(slot);
            body.Write(mem.I32(ent + GL.gentity_t.useCount));
            for (uint axis = 0; axis < 3; ++axis)
                body.Write(mem.F32(ent + GE.r_currentOrigin + axis * 4));
            T6View.AngleVectors(new(mem.F32(ent + GE.r_currentAngles), mem.F32(ent + GE.r_currentAngles + 4),
                mem.F32(ent + GE.r_currentAngles + 8)), out var forward, out var right, out var up);
            var basis = new Matrix4x4(forward.X,forward.Y,forward.Z,0,-right.X,-right.Y,-right.Z,0,
                up.X,up.Y,up.Z,0,0,0,0,1);
            var rotation = Quaternion.CreateFromRotationMatrix(basis);
            body.Write(rotation.X); body.Write(rotation.Y); body.Write(rotation.Z); body.Write(rotation.W);
            PmoveEntityVelocity(slot, out var velocity);
            body.Write(velocity.X); body.Write(velocity.Y); body.Write(velocity.Z);
            body.Write(mem.U32(ent + GE.s_eFlags));
            body.Write((int)mem.I16(ent + GE.s_eType));
            var dobj = Com_GetServerDObj(slot);
            for (int w = 0; w < 5; ++w) body.Write(dobj is not null ? dobj.HidePartBits[w] : 0u);
            int modelCount = dobj?.Models.Length ?? 0;
            body.Write(modelCount);
            if (dobj is null) continue;
            var entityPoseWire = wireKept is not null && poseWire == PlayerPoseWire.Wire && !wireKept.Contains(slot) ? PlayerPoseWire.Derived : poseWire;
            bool derivable = entityPoseWire != PlayerPoseWire.Wire && IsDerivable(ent, dobj, modelCount);
            bool omitPoses = derivable && entityPoseWire == PlayerPoseWire.Derived;
            int legsAnim = derivable ? dobj.Playback[0].Legs : 0;
            int torsoAnim = derivable ? dobj.Playback[0].Torso : 0;
            int legsElapsed = derivable ? Math.Max(0, dobj.Playback[0].LastTime - dobj.Playback[0].LegsStart) : 0;
            int torsoElapsed = derivable ? Math.Max(0, dobj.Playback[0].LastTime - dobj.Playback[0].TorsoStart) : 0;
            var poses = omitPoses ? null : dobj.Playback.Length == modelCount ? PlayerDObjPoses(dobj) : DObjBindPoses(dobj);
            // The DObj's composition (DObjCreate's modelParents byte, the ignore-collision bit): what the client's own DObj of
            // this entity holds for DObjTraceline (T6ClientDObjTrace.cs), the parents' DObj-wide bone index or 0xff.
            byte[] wideParents = dobj.ParentTags.Length == modelCount && dobj.ParentModels.Length == modelCount
                ? dobj.WideParents() : Enumerable.Repeat((byte)0xff, modelCount).ToArray();
            for (int model = 0; model < modelCount; ++model)
            {
                uint header = dobj.Models[model];
                var pose = poses?[model];
                int boneCount = pose?.Length ?? PoseSampler.Model(header).Bones.Count;
                if (!wire.TryModel(header, boneCount, out int id))
                {
                    var skeleton = PoseSampler.Model(header);
                    string[] boneNames = new string[boneCount];
                    for (int bone = 0; bone < boneNames.Length; ++bone) boneNames[bone] = skeleton.Bones[bone].Name;
                    id = wire.Define(header, Database.Memory.CString(Database.Memory.U32(header + L.XModel.name)), boneNames);
                }
                body.Write(id);
                body.Write(wideParents[model]);
                body.Write(model < dobj.IgnoreCollision.Length && dobj.IgnoreCollision[model]);
                bool explicitAttach = derivable && wideParents[model] != 0xff && model < dobj.AttachmentRotations.Length &&
                    (dobj.AttachmentRotations[model] != Quaternion.Identity || dobj.AttachmentTranslations[model] != Vector3.Zero);
                body.Write(boneCount | (derivable ? T6PresentationWire.DerivedInfo : 0) | (omitPoses ? T6PresentationWire.PoseOmitted : 0) |
                    (explicitAttach ? T6PresentationWire.ExplicitAttach : 0) | (derivable && model == 0 ? T6PresentationWire.ElapsedInfo : 0));
                if (derivable)
                {
                    body.Write((short)legsAnim); body.Write((short)torsoAnim);
                    if (explicitAttach)
                    {
                        var attachRotation = dobj.AttachmentRotations[model]; var translation = dobj.AttachmentTranslations[model];
                        body.Write(attachRotation.X); body.Write(attachRotation.Y); body.Write(attachRotation.Z); body.Write(attachRotation.W);
                        body.Write(translation.X); body.Write(translation.Y); body.Write(translation.Z);
                    }
                    if (model == 0) { body.Write(legsElapsed); body.Write(torsoElapsed); }
                }
                for (int bone = 0; pose is not null && bone < pose.Length; ++bone)
                {
                    var transform = pose[bone];
                    body.Write(transform.Translation.X); body.Write(transform.Translation.Y); body.Write(transform.Translation.Z);
                    body.Write(transform.Rotation.X); body.Write(transform.Rotation.Y); body.Write(transform.Rotation.Z); body.Write(transform.Rotation.W);
                }
            }
        }
        wire.Finish(output);
        return bytes.ToArray();
    }
    [HudSuite("player-presentation")]
    static void CheckAuthoredMissilePresentation(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        typeof(T6ServerGame).GetMethod("G_SetupWeaponDef", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(game, null);
        rig.ConnectPlayer(0, 1);
        uint frag = game.G_GetWeaponForFullName("frag_grenade_mp");
        var def = game.WeaponDefs.Def(frag);
        uint missile = game.G_FireGrenade(T6GameMemory.Ent(0), [1644.5f, 1414.72f, 300f], [0f, 0f, -100f], frag, 0, false, 3000);
        int slot = game.mem.I32(missile + GE.s_number);
        var wire = new T6PresentationWireReader(); // packets are read in the order they were built, as a client receives them
        Dictionary<int, (int Type, string[] Models, int Bones)> ReadPacket(byte[] packet)
        {
            using var reader = new BinaryReader(new MemoryStream(packet, writable: false));
            rig.Check(wire.ReadPreamble(reader), "authored missile packet retains coherent presentation schema");
            int count = reader.ReadInt32();
            var entities = new Dictionary<int, (int, string[], int)>();
            for (int i = 0; i < count; ++i)
            {
                int number = reader.ReadInt32(); _ = reader.ReadInt32();
                for (int n = 0; n < 10; ++n) _ = reader.ReadSingle(); // origin, quaternion, trajectory delta
                _ = reader.ReadUInt32(); int type = reader.ReadInt32();
                for (int w = 0; w < 5; ++w) _ = reader.ReadUInt32(); // hidePartBits
                int models = reader.ReadInt32(), bones = 0;
                rig.Check(wire.ReadModels(reader, models), "authored missile packet models resolve through the received table");
                var names = new string[models];
                for (int m = 0; m < models; ++m) { names[m] = wire.At(m).Name; bones += wire.At(m).Count; }
                entities.Add(number, (type, names, bones));
            }
            rig.Check(reader.BaseStream.Position == reader.BaseStream.Length, "authored missile packet has no trailing bytes");
            return entities;
        }
        int launch = game.mem.I32(missile + GrenadeStateLaunchTime);
        game.level_time = launch - 1;
        rig.Check(!ReadPacket(game.BuildPlayerPresentation(0)!).ContainsKey(slot), "CG_Missile does not submit before launch time");
        game.level_time = launch;
        byte[] packet = game.BuildPlayerPresentation(0)!;
        var entry = ReadPacket(packet)[slot];
        rig.Check(entry.Type == 4 && entry.Models.Length == 1 && def.projectileModel != 0 &&
            entry.Models[0] == game.Database.Memory.CString(game.Database.Memory.U32(def.projectileModel)) && entry.Bones > 0,
            "actual G_FireGrenade authored projectile DObj and complete bind pose reach render packet at launch");
        var origin = new Vector3(game.mem.F32(missile + GE.r_currentOrigin), game.mem.F32(missile + GE.r_currentOrigin + 4), game.mem.F32(missile + GE.r_currentOrigin + 8));
        game.PmoveEntityVelocity(slot, out var velocity);
        var snapshot = new ServerSnapshot { ServerTime = launch, PlayerState = [], MatchState = [], ClientStates = [],
            Extensions = new Dictionary<string, byte[]> { [PlayerPresentationExtension] = packet } };
        T6ListenServer.CheckPresentationPacket(rig, snapshot, [(slot, origin, velocity)]);
        game.mem.U32(missile + GE.s_eFlags) |= 0x20;
        rig.Check(!ReadPacket(game.BuildPlayerPresentation(0)!).ContainsKey(slot), "CG_Missile hidden eFlags0x20 suppresses authored model submission");
        game.mem.U32(missile + GE.s_eFlags) &= ~0x20u;
        game.G_FreeEntity(missile);
        rig.Check(!ReadPacket(game.BuildPlayerPresentation(0)!).ContainsKey(slot), "freed missile leaves presentation packet without stale models");
    }

    sealed class LaneRoomTransport : LoopbackSnapshotTransport
    {
        public int Room = -1;
        public override int SnapshotLaneRoom(int slot) => Room;
    }

    // Issue 1213: the presentation lane inside the room the transport states. Real server DObjs of five live players (the authored frag
    // model, the only model the suite is sure to hold) go through the real BuildPlayerPresentation:
    //  * a room nothing fits in omits the lane (null) and takes back the definitions it counted as sent, so the next lane defines them again;
    //  * a room one byte short of the full lane derives the farthest players, keeps the nearest on wire poses and still decodes whole.
    [HudSuite("player-presentation-lane-room")]
    static void CheckPresentationLaneRoom(T6HudRig rig)
    {
        if (PlayerPoseWireDefault != PlayerPoseWire.Wire)
        {
            rig.Check(true, "lane room: T6_PLAYER_POSES overrides the pose mode, the wire pose lane is not under test");
            return;
        }
        using var isolation = rig.Isolate();
        var game = rig.Game;
        typeof(T6ServerGame).GetMethod("G_SetupWeaponDef", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(game, null);
        uint header = game.WeaponDefs.Def(game.G_GetWeaponForFullName("frag_grenade_mp")).projectileModel;
        const int Players = 5;
        rig.ConnectPlayer(0, 1);
        for (int slot = 1; slot <= Players; ++slot)
        {
            rig.ConnectPlayer(slot, 2);
            uint ent = T6GameMemory.Ent(slot);
            game.mem.U32(ent + GE.client) = T6GameMemory.Client(slot);
            for (uint axis = 0; axis < 3; ++axis)
                game.mem.F32(ent + GE.r_currentOrigin + axis * 4) = axis == 0 ? slot * 100f : 0f;     // the farther the slot, the farther the player
            game.Com_ServerDObjCreate(slot, [header], [(byte)0xff]);
            game.Com_GetServerDObj(slot)!.Playback = [new T6PlayerPoseSampler.Playback { Legs = 1, Torso = 1, LastTime = 0, LocalPose = game.PoseSampler.BaseLocals(header) }];
        }
        for (uint axis = 0; axis < 3; ++axis) game.mem.F32(T6GameMemory.Ent(0) + GE.r_currentOrigin + axis * 4) = 0f;

        Dictionary<int, (bool Known, bool Derived)> ReadLane(T6PresentationWireReader wire, byte[] packet)
        {
            using var reader = new BinaryReader(new MemoryStream(packet, writable: false));
            rig.Check(wire.ReadPreamble(reader), "lane room: the lane's preamble reads");
            int count = reader.ReadInt32();
            var entities = new Dictionary<int, (bool, bool)>();
            for (int i = 0; i < count; ++i)
            {
                int slot = reader.ReadInt32(); _ = reader.ReadInt32();
                for (int n = 0; n < 10; ++n) _ = reader.ReadSingle();     // origin, quaternion, trajectory delta
                _ = reader.ReadUInt32(); _ = reader.ReadInt32();
                for (int w = 0; w < 5; ++w) _ = reader.ReadUInt32();     // hidePartBits
                int models = reader.ReadInt32();
                bool known = wire.ReadModels(reader, models);
                entities[slot] = (known, known && models != 0 && wire.At(0).Derived);
            }
            rig.Check(reader.BaseStream.Position == reader.BaseStream.Length, "lane room: the lane has no trailing bytes");
            return entities;
        }

        int savedTime = game.svs_time;
        var savedTransport = game.Transport;
        var transport = new LaneRoomTransport();
        game.Transport = transport;
        try
        {
            int trims = game.PresentationLaneTrims, demoted = game.PresentationPlayersDemoted, omitted = game.PresentationLanesOmitted;

            // nothing fits: the lane is left out of the snapshot (the retail snapshot always fits), after every player was tried derived
            game.svs_time = 10000;
            transport.Room = 1;
            rig.Check(game.BuildPlayerPresentation(0) is null && game.PresentationLanesOmitted == omitted + 1 && game.PresentationLaneTrims == trims + 1 &&
                game.PresentationPlayersDemoted >= demoted + Players, "lane room: a lane nothing fits in is omitted, counted as trimmed and omitted");

            // the omitted lane's definitions are owed again: past the repeat window (and before a refresh) a lane without the take-back would not
            // carry them, and a reader that holds none could not resolve a model
            game.svs_time = 10600;
            transport.Room = -1;
            byte[] full = game.BuildPlayerPresentation(0)!;
            var all = ReadLane(new T6PresentationWireReader(), full);
            rig.Check(Enumerable.Range(1, Players).All(slot => all.TryGetValue(slot, out var e) && e.Known && !e.Derived),
                "lane room: the lane after an omitted one defines the models again and carries wire poses");
            rig.Check(game.PresentationLaneTrims == trims + 1, "lane room: a transport without a limit never trims");

            // one byte short: the farthest players go out derived, the nearest keep their wire poses, and the lane decodes whole
            game.svs_time = 11600;
            transport.Room = full.Length - 1;
            int trimsBefore = game.PresentationLaneTrims, demotedBefore = game.PresentationPlayersDemoted;
            byte[]? trimmed = game.BuildPlayerPresentation(0);
            rig.Check(trimmed is not null && trimmed.Length <= transport.Room && game.PresentationLaneTrims > trimsBefore &&
                game.PresentationPlayersDemoted > demotedBefore, $"lane room: a lane one byte over is trimmed to fit ({trimmed?.Length} of {transport.Room})");
            if (trimmed is null) return;
            var parsed = ReadLane(new T6PresentationWireReader(), trimmed);
            rig.Check(Enumerable.Range(1, Players).All(slot => parsed.TryGetValue(slot, out var e) && e.Known),
                "lane room: a trimmed lane decodes whole with its definitions on a reader that held none");
            rig.Check(parsed[Players].Derived && !parsed[1].Derived,
                "lane room: the farthest player is derived and the nearest keeps wire poses");
        }
        finally
        {
            game.Transport = savedTransport;
            game.svs_time = savedTime;
        }
    }

}
