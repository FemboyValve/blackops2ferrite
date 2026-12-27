using System.Buffers.Binary;
using System.Text;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

// The XAnim trees of the client entities: cent->tree (CScr_UseAnimTree, t6mp 007c4f70) and the DObj the animation
// builtins reach through Com_GetClientDObj, over the general tree runtime (T6XAnimTree*.cs, Docs/T6XAnimTreePort.md).
//
//  * The XAnim_s of a script tree. Scr_LoadAnimTreeAtIndex (0076f2c0) gives the client scripts the XAnim_s of the tree
//    of that name. The port's client script trees are the typed tables LoadAnimationTrees keeps (root 0, the children
//    of a group consecutive, Scr_CreateAllAnimTreeData 0076ef40); the XAnim_s is made from that table on first use:
//    XAnimBlend for a group, XAnimCreate over the zones' XAnimParts for a leaf (the default asset for an animation no
//    zone has, as DB_FindXAssetHeader gives), then XAnimSetupSyncNodes_r from the root.
//  * g_xAnimInfo: one pool for the client's trees. Its strings (the animToModel maps, the notify names, the bone and
//    notetrack names of the animations and models) are the process script strings.
//  * The DObj. Com_GetClientDObj answers from the presentation that owns the entity's DObj (T6ClientDObjDispatch); what
//    XAnim reads of it (the models' bone names, counts and rotations, its tree) is kept here per entity for as long as
//    that DObj lives. CG_PreProcess_GetDObj (0043aaa0) keeps a DObj while the entity type and the base model do not
//    change, and CG_SafeDObjFree (004174d0) frees cent->tree with the DObj of every entity above 0x11: a tree does not
//    outlive the DObj useanimtree put it into, and a new DObj starts without one (CG_GetAnimations 0043a670 names a
//    tree for a turret or an actor only).
//  * Players and corpses. CG_LoadAnimTreeInstances (00456a00) gives every client and every corpse slot one tree over
//    the player XAnim_s ("multiplayer"), for the whole level; CG_UpdatePlayerDObj makes the DObj with it and CG_Player
//    (0046aad0) makes it cent->tree. The port's player bodies are posed from the server's bones, so of that tree only
//    what the client scripts play exists here: the "head" group, which the animtree marks client and separate (a knob
//    or a clear on the body side does not reach it, nor the reverse). The events that reach the whole tree are kept:
//    CG_ResetPlayerEntity's clear, the corpse's clone of its player's tree, and the free when a client leaves.
internal sealed partial class T6ClientScriptWorld
{
    // The script-string table as the XAnim runtime uses it. An animToModel map is a binary string of
    // boneCount + 0x15 bytes with no terminator: XAnimGetAnimMap (0042ec60) makes it with SL_GetStringOfSize(map, 0,
    // size, 0xb) and XAnimFreeInfo (008dcce0) releases it with SL_RemoveRefToStringOfSize(map, map[0x14] + 0x15). A
    // notify name is an ordinary string, released by its own length (00536580).
    sealed class XAnimStrings(GscStringList sl, uint end, uint jumpcut) : IT6XAnimStrings
    {
        readonly Dictionary<uint, (uint Size, int References)> maps = [];
        public uint EndNotetrackName { get; } = end;
        public uint JumpcutName { get; } = jumpcut;
        public uint GetStringOfSize(ReadOnlySpan<byte> bytes)
        {
            uint handle = sl.SL_GetStringOfSize(bytes, 0, (uint)bytes.Length, 0xb);
            maps[handle] = ((uint)bytes.Length, maps.TryGetValue(handle, out var map) ? map.References + 1 : 1);
            return handle;
        }
        public ReadOnlySpan<byte> Bytes(uint handle) => sl.Chars(handle);
        public void AddRef(uint handle)
        {
            sl.SL_AddRefToString(handle);
            if (maps.TryGetValue(handle, out var map)) maps[handle] = (map.Size, map.References + 1);
        }
        public void Release(uint handle)
        {
            if (!maps.TryGetValue(handle, out var map)) { sl.SL_RemoveRefToString(handle); return; }
            sl.SL_RemoveRefToStringOfSize(handle, map.Size);
            if (map.References == 1) maps.Remove(handle); else maps[handle] = (map.Size, map.References - 1);
        }
    }

    // What XAnim reads of a client DObj, and cent->tree.
    internal sealed class CentAnim(int generation, int type, uint[] models, T6XAnimDObj obj)
    {
        internal readonly int Generation = generation, Type = type;
        /// <summary>The XModels of the DObj in its order: the identity the presentation keeps the DObj by.</summary>
        internal readonly uint[] Models = models;
        internal readonly T6XAnimDObj Obj = obj;
        /// <summary>cent->tree: the tree useanimtree made for this entity; null until then.</summary>
        internal T6XAnimTree? Tree;
    }

    readonly Dictionary<uint, string> animationTreeNames = [];
    readonly Dictionary<uint, T6XAnims> xanims = [];
    readonly Dictionary<int, CentAnim> centAnims = [];
    readonly Dictionary<uint, (uint[] Names, T6XAnimModel Model, float[] Trans)> xanimModels = [];
    readonly Dictionary<string, uint> xanimNames = new(StringComparer.Ordinal);
    T6XAnimInfoPool? xanimPool;

    // XAnimInit (00410770): the pool and g_endNotetrackName.
    internal T6XAnimInfoPool XAnimPool => xanimPool ??= new(new XAnimStrings(game.sl, XAnimName("end"),
        game.clientInst.scr_const!["jumpcut"])) { DemoPlaying = () => DemoPlaying };

    // The script string of a name the trees compare by handle (a bone, a notetrack); one reference is held until the
    // level is cleared.
    uint XAnimName(string text)
    {
        if (xanimNames.TryGetValue(text, out uint handle)) return handle;
        byte[] bytes = new byte[text.Length + 1];
        Encoding.Latin1.GetBytes(text, bytes);
        handle = game.sl.SL_GetString(bytes, 0, 6);
        xanimNames.Add(text, handle);
        return handle;
    }

    // gScrAnimPub[client].xanim_lookup[0][index].anims.
    internal T6XAnims ScriptAnims(uint index)
    {
        RequireGameplayPhase();
        if (xanims.TryGetValue(index, out var existing)) return existing;
        if (!animationTrees.TryGetValue(index, out var nodes))
            throw new InvalidDataException($"Client animation tree {index} is not loaded.");
        var slots = new Dictionary<T6AnimTreeNode, int>(ReferenceEqualityComparer.Instance);
        for (int i = 1; i < nodes.Length; ++i) slots.Add(nodes[i]!, i);
        int options = nodes.Skip(1).Sum(node => node!.IsLeaf ? 0 : node.OperatorOptions.Count);
        var anims = new T6XAnims(animationTreeNames[index], nodes.Length, options);
        var children = new HashSet<T6AnimTreeNode>(ReferenceEqualityComparer.Instance);
        foreach (var node in nodes.Skip(1)) if (!node!.IsLeaf) children.UnionWith(node.Children);
        // Scr_CreateAllAnimTreeData: XAnimBlend(anims, 0, "root", 1, the top-level count, 0).
        anims.Blend(0, "root", 1, (uint)(nodes.Length - 1 - children.Count), 0);
        var database = game.Database;
        var zone = database.LevelZone ?? throw new InvalidOperationException("Client animation trees require the mounted level zone.");
        int param = 0;
        for (int i = 1; i < nodes.Length; ++i)
        {
            var node = nodes[i]!;
            if (node.IsLeaf)
            {
                // XAnimPrecache: the asset, or the type's default under the requested name.
                var asset = database.Find(XAssetType.XAnimParts, node.Name);
                bool missing = asset == null || database.IsDefault(XAssetType.XAnimParts, node.Name);
                asset ??= database.Find(XAssetType.XAnimParts, XAssetDatabase.DefaultAssetName(XAssetType.XAnimParts))
                    ?? throw new InvalidDataException($"Client animation '{node.Name}' and the default animation are both unavailable.");
                var parts = T6XAnimZoneParts.Create(zone, asset.Header, XAnimName, missing);
                parts.Name = node.Name;
                anims.Create((uint)i, parts);
                continue;
            }
            anims.Blend((uint)i, node.Name, (uint)node.Children.Min(child => slots[child]), (uint)node.Children.Count, (uint)node.Flags);
            if (node.OperatorOptions.Count == 0) continue;
            anims.Entries[i].FirstParamIxPlusOne = (ushort)(param + 1);
            anims.Entries[i].ParamCount = (ushort)node.OperatorOptions.Count;
            foreach (var option in node.OperatorOptions) anims.Params[param++] = new(option.Key, option.Value);
        }
        anims.SetupSyncNodes();
        xanims.Add(index, anims);
        return anims;
    }

    // DObjCreate's view of a model: boneNames (script strings), numBones, numRootBones and quats; and trans, the
    // local translation of each bone behind the roots, which the skeleton adds to the animation's.
    (uint[] Names, T6XAnimModel Model, float[] Trans) XAnimModel(uint header)
    {
        if (xanimModels.TryGetValue(header, out var existing)) return existing;
        var memory = game.Database.Memory;
        int bones = memory.U8(header + L.XModel.numBones), roots = memory.U8(header + L.XModel.numRootBones);
        uint names = memory.U32(header + L.XModel.field5_0x8), quats = memory.U32(header + L.XModel.field7_0x10);
        var boneNames = new uint[bones];
        for (int bone = 0; bone < bones; ++bone)
        {
            ushort name = memory.U16(names + (uint)bone * 2);
            boneNames[bone] = name == 0 ? 0 : XAnimName(game.Database.ScriptString(name));
        }
        var local = new short[(bones - roots) * 4];
        for (int i = 0; i < local.Length; ++i) local[i] = memory.I16(quats + (uint)i * 2);
        uint localTrans = memory.U32(header + L.XModel.field8_0x14);
        var trans = new float[(bones - roots) * 3];
        for (int i = 0; i < trans.Length; ++i) trans[i] = memory.F32(localTrans + (uint)i * 4);
        var model = (boneNames, new T6XAnimModel { NumBones = bones, NumRootBones = roots, LocalQuats = local }, trans);
        xanimModels.Add(header, model);
        return model;
    }

    // ===== Com_GetClientDObj (005d2590) as the animation code reads it =====
    // The DObj of clientObjMap[entnum], brought up to what its presentation holds now: a DObj that is gone, or was made
    // again for another incarnation, type or composition, went through CG_SafeDObjFree first.
    internal CentAnim? ClientAnimDObj(int number)
    {
        RequireGameplayPhase();
        centAnims.TryGetValue(number, out var cent);
        if (!HasClientDObj(number))
        {
            if (cent != null) FreeCentAnim(number, cent);
            return null;
        }
        bool predicted = number == ClientNum;
        var packet = FindCGameModelEntity(number);
        int generation = predicted || packet == null ? 0 : packet.Generation;
        int type = packet == null ? 1 : EntityType(packet.Image);
        uint[] models = DObjs.Models(new(number, generation, predicted)) ?? throw new GscTrapException(0x005d2590,
            $"The cgame DObj owner of entity {number} reports a DObj without its models.");
        // The owner's query poses the received model scene, whose pass makes the record of an actor, corpse or script
        // mover itself (CentAnimLocals): the record is read again, or the creation below would add the entity twice.
        centAnims.TryGetValue(number, out cent);
        if (cent != null && (cent.Generation != generation || cent.Type != type || !cent.Models.AsSpan().SequenceEqual(models)))
        {
            FreeCentAnim(number, cent);
            cent = null;
        }
        if (cent == null)
            cent = CreateCentAnim(number, generation, type, models, packet);
        return cent;
    }

    CentAnim CreateCentAnim(int number, int generation, int type, uint[] models, Entity? packet)
    {
        var parts = models.Select(XAnimModel).ToArray();
        var obj = new T6XAnimDObj
        {
            ModelBoneNames = parts.Select(part => part.Names).ToArray(),
            Models = parts.Select(part => part.Model).ToArray(),
            EntNum = number,
        };
        // Com_ClientDObjCreate with the tree of its type: a player's client tree (which CG_Player makes cent->tree
        // too), a corpse's own; CG_GetAnimations names none for the other types that reach here.
        T6XAnimTree? own = null;
        if (type == 1)
        {
            own = obj.Tree = PlayerAnimTree(packet == null ? number : packet.Image[GL.entityState_s.clientNum]);
            playerCentTrees.Add(number);
        }
        else if (type == 2) obj.Tree = CorpseAnimTree(number);
        // CG_UpdateActorDObj (t6zm 004e7266 004cb9c0): an actor's or actor corpse's DObj is made over its actorinfo tree.
        else if (type is ActorEntityType or ActorCorpseEntityType) obj.Tree = FindActorDObj(number)?.Tree;
        // DObjCreate: a tree that already holds instances takes the bone maps of the new object.
        if (obj.Tree is { Children: not 0 } held) held.XAnimResetAnimMap(obj, held.Children);
        var cent = new CentAnim(generation, type, models, obj) { Tree = own };
        centAnims.Add(number, cent);
        if (type is 6 or 0xe && number < T6ClientFakeEntities.FirstEntity && packet != null && IsZombiesSession)
            UpdateScriptMoverClientAnimation(packet.Image, type, cent, allowClear: false);
        NoteCGameModelMutation();
        return cent;
    }

    readonly Dictionary<int, T6XAnimTree> playerAnimTrees = [], corpseAnimTrees = [];
    readonly HashSet<int> playerCentTrees = [], animClients = [];

    internal uint FindAnimationTree(string name) => animationTreeNames.FirstOrDefault(tree => tree.Value == name).Key;

    // bgs->animData->generic_human.tree.anims: BG_FindAnimTrees (008316c0) takes "multiplayer" ("zombie_player" in
    // Zombies), the XAnim_s the client scripts receive under the same name.
    T6XAnims PlayerAnims()
    {
        if ((game.clientInst.host!.sSessionModeState & 0x10) != 0)
        {
            // BG_FindAnimTrees takes the server's XAnim_s of that name (gGScrXAnimTreesForClient). No client script loads the
            // zombie_player animtree, so the tree enters the client's table here from the server-built nodes, under a fresh index.
            uint zombie = FindAnimationTree("zombie_player");
            if (zombie == 0)
            {
                var nodes = game.ServerAnimTreeEntriesForClient("zombie_player") ?? throw new GscTrapException(0x008316c0,
                    "The Zombies player animation tree (zombie_player) was not built from the zones.");
                zombie = animationTrees.Keys.DefaultIfEmpty(0u).Max() + 1;
                animationTrees.Add(zombie, nodes);
                animationTreeNames[zombie] = "zombie_player";
            }
            return ScriptAnims(zombie);
        }
        uint index = FindAnimationTree("multiplayer");
        if (index == 0) throw new GscTrapException(0x008316c0,
            "A player's animation tree needs the multiplayer animtree, which no client script of this level loads.");
        return ScriptAnims(index);
    }

    // clientinfo[client].pXAnimTree and corpseinfo[slot].pXAnimTree (CG_LoadAnimTreeInstances 00456a00), made on first use.
    T6XAnimTree PlayerAnimTree(int client)
    {
        if (!playerAnimTrees.TryGetValue(client, out var tree))
            playerAnimTrees.Add(client, tree = new T6XAnimTree(PlayerAnims(), XAnimPool) { Inst = 1 });
        return tree;
    }

    T6XAnimTree CorpseAnimTree(int number)
    {
        if (!corpseAnimTrees.TryGetValue(number, out var tree))
            corpseAnimTrees.Add(number, tree = new T6XAnimTree(PlayerAnims(), XAnimPool) { Inst = 1 });
        return tree;
    }

    // cent->tree of a player centity that has no DObj now: CG_Player set it when the centity last had one, and
    // CG_SafeDObjFree leaves the tree of an entity below 0x12 alone. (The predicted player entity is a centity of its
    // own in retail; its tree pointer is the same client's, so one record per entity number serves both.)
    internal T6XAnimTree? PlayerCentTree(int number, int client) => playerCentTrees.Contains(number) ? PlayerAnimTree(client) : null;

    // ===== ResetEntity_Internal (00498fa0), the animation half, for a packet entity CG_SetNextSnap found new =====
    // A player: CG_ResetPlayerEntity with resetAnimation. A corpse made from a player this snapshot (eFlags 0x10):
    // XAnimCloneAnimTree of the player's tree into the corpse's, after the corpse callback; the corpse's clientinfo
    // copy is marked dirty, so its DObj is made again over the cloned tree. CG_ShutdownEntity freed the DObj, and with
    // it the tree, of every other type.
    void ResetCentAnim(int number, byte[] image)
    {
        int type = EntityType(image);
        if (type == 1)
        {
            ResetPlayerAnim(image[GL.entityState_s.clientNum], true, EFlags(image));
            return;
        }
        if (type != 2)
        {
            if (centAnims.TryGetValue(number, out var cent)) FreeCentAnim(number, cent);
            // ResetEntity_Internal (t6zm 007d1390): case 0x10, CG_ResetActorEntity; case 0x12, the corpse record copy.
            if (type == ActorEntityType) ResetActorEntity(number, image);
            else if (type == ActorCorpseEntityType) ResetActorCorpse(number, image);
            return;
        }
        if ((EFlags(image) & 0x10) == 0) return;
        playerAnimTrees.TryGetValue(image[GL.entityState_s.clientNum], out var player);
        corpseAnimTrees.TryGetValue(number, out var corpse);
        if (player == null && corpse == null) return;
        T6XAnimTree.XAnimCloneAnimTree(player ?? PlayerAnimTree(image[GL.entityState_s.clientNum]), corpse ?? CorpseAnimTree(number));
        centAnims.Remove(number);
        NoteCGameModelMutation();
    }

    // ===== CG_ResetPlayerEntity (0046b660), the tree =====
    // With resetAnimation, without eFlags 0x40000 and with a DObj: XAnimClearTreeGoalWeightsInternal from the root's
    // info at blend time 0, then XAnimSetCompleteGoalWeight of the torso, legs and turning animations at goal time 0.
    // The clear stops at a group whose "separate" property differs from the root's, so the client's head group keeps
    // playing; of the body setters this tree holds only what they leave in the root (goal weight 1, goal time 0,
    // rate 1, no notify), the root being an ancestor of the legs animation.
    internal void ResetPlayerAnim(int client, bool resetAnimation, uint eFlags)
    {
        RequireGameplayPhase();
        if (!resetAnimation || (eFlags & 0x40000) != 0 || !playerAnimTrees.TryGetValue(client, out var tree) ||
            tree.Children == 0 || !HasClientDObj(client)) return;
        tree.XAnimClearTreeGoalWeights(0, 0.0f);
        var root = tree.Pool[tree.Children];
        root.GoalWeight = 1.0f; root.GoalTime = 0.0f; root.Rate = 1.0f;
        NoteCGameModelMutation();
    }

    // ===== CG_SetNextSnap's clientinfo pass (cg_snapshot_mp.cpp 1660): a client of the snapshot being left that the
    // next one no longer lists loses its clientinfo; its tree is emptied (XAnimFreeInfo) and its DObj freed. =====
    void AdmitAnimClients(ServerSnapshot next)
    {
        var clients = next.ClientStates.Select(image => BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(GL.clientState_s.clientIndex))).ToHashSet();
        foreach (int client in animClients)
        {
            if (clients.Contains(client)) continue;
            if (playerAnimTrees.TryGetValue(client, out var tree)) tree.XAnimFreeTree();
            if (centAnims.TryGetValue(client, out var cent)) FreeCentAnim(client, cent);
        }
        animClients.Clear();
        animClients.UnionWith(clients);
        UpdateScriptMoverClientAnimations();
        NoteCGameModelMutation();
    }

    bool IsZombiesSession => game.clientInst.host is { } host && (host.sSessionModeState & 0x10) != 0;

    static bool TryReadScriptMoverAnim(byte[] image, int type, out byte treeId, out uint animIndex)
    {
        treeId = 0;
        animIndex = 0;
        if (type is not (6 or 0xe)) return false;
        if (type == 6 && BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(GL.entityState_s.solid)) == 0xffffff)
            return false;
        if (type == 0xe)
        {
            treeId = image[GL.entityState_s.un2 + 3];
            animIndex = BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(GL.entityState_s.un2 + 4));
        }
        else
        {
            treeId = image[GL.entityState_s.un2 + 1];
            animIndex = BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(GL.entityState_s.un2 + 2));
        }
        return true;
    }

    // ===== BG_ScriptMoverAnim_UpdateClientAnimation (retail 0040c190; cg_snapshot_mp.cpp 1363) =====
    // Zombies script_mover (eType 6, non-brush) and vehicle (eType 0xe) packet entities replicate their
    // 1-based scriptModelAnimTrees index and animId in entityState_s.un2.
    void UpdateScriptMoverClientAnimations()
    {
        if (!IsZombiesSession) return;
        foreach (var (number, entity) in entities)
        {
            int type = EntityType(entity.Image);
            if (type is not (6 or 0xe)) continue;
            if (centAnims.TryGetValue(number, out var cent) &&
                cent.Generation == entity.Generation && cent.Type == type)
            {
                UpdateScriptMoverClientAnimation(entity.Image, type, cent, allowClear: true);
            }
        }
    }

    // Retail 0040c190: clears cent->tree when treeId and animId are both 0 (on snapshot admission);
    // otherwise resolves scriptModelAnimTrees[treeId - 1], replaces cent->tree if animIndex is not
    // already playing in that tree, and starts it with XAnimSetCompleteGoalWeight(..., 1.0f, 0.2f, 1.0f, 0, 2, false, -1).
    void UpdateScriptMoverClientAnimation(byte[] image, int type, CentAnim cent, bool allowClear)
    {
        if (!IsZombiesSession || !TryReadScriptMoverAnim(image, type, out byte treeId, out uint animIndex))
            return;
        if (treeId == 0 && animIndex == 0)
        {
            if (allowClear && cent.Tree != null)
            {
                cent.Tree.XAnimFreeTree();
                cent.Tree = null;
                cent.Obj.Tree = null;
                NoteCGameModelMutation();
            }
            return;
        }
        if (treeId == 0 || treeId > scriptModelAnimTrees.Count) return;
        uint scriptTreeIndex = scriptModelAnimTrees[treeId - 1];
        if (scriptTreeIndex == 0 || !animationTrees.ContainsKey(scriptTreeIndex)) return;
        var anims = ScriptAnims(scriptTreeIndex);
        if (animIndex >= anims.Size) return;
        if (cent.Tree is { } existing)
        {
            if (ReferenceEquals(existing.Anims, anims) && existing.XAnimGetInfoIndex(animIndex) != 0)
                return;
            existing.XAnimFreeTree();
        }
        var tree = new T6XAnimTree(anims, XAnimPool) { Inst = 1 };
        cent.Tree = cent.Obj.Tree = tree;
        tree.XAnimSetCompleteGoalWeight(cent.Obj, animIndex, 1.0f, 0.2f, 1.0f, 0, 2, false, -1);
        NoteCGameModelMutation();
    }

    // ===== CG_DrawActiveFrame (cg_view_mp.cpp 349), after CG_PredictPlayerState: the DObj of the snapshot's client =====
    // While its player state has otherFlags & 6 the tree is stepped like an entity's; its notetracks are processed
    // only for a followed client (otherFlags & 2) or while the own model is drawn (renderingThirdPerson TP_FOR_MODEL).
    public void UpdatePredictedPlayerAnim(T6ClientScriptRuntime runtime)
    {
        RequireGameplayPhase();
        var cg = engine.cgArray;
        if (snapshot == null || cg?.nextSnap?.ps is not { } ps || (ps.otherFlags & 6) == 0) return;
        UpdateCentAnim(runtime, ps.clientNum, (float)xanimFrametime * T6XAnimTree.DeltaMin,
            (ps.otherFlags & 2) != 0 || cg.renderingThirdPerson == 1);
    }

    // ===== The tail of CScr_UseAnimTree (007c4f70): XAnimCreateTree (00423e10), cent->tree, DObjSetTree (00515060) =====
    // The tree cent->tree held is not freed (nothing reaches its infos again; the level's end releases them here). A
    // client DObj's tree has instance word 1; a new tree has no info whose bone map DObjSetTree would rebuild.
    internal void SetCentAnimTree(CentAnim cent, T6XAnims anims)
    {
        if (cent.Tree != null) orphanedTrees.Add(cent.Tree);
        cent.Tree = cent.Obj.Tree = new T6XAnimTree(anims, XAnimPool) { Inst = 1 };
        NoteCGameModelMutation();
    }
    readonly List<T6XAnimTree> orphanedTrees = [];

    // ===== CG_SafeDObjFree (004174d0), the tree half =====
    void FreeCentAnim(int number, CentAnim cent)
    {
        if (cent.Tree != null && number > 0x11) cent.Tree.XAnimFreeTree();
        cent.Tree = null;
        centAnims.Remove(number);
        NoteCGameModelMutation();
    }

    // The record of an entity for the per-frame work, which may not ask the DObj owners (the received model scene
    // evaluates every DObj to answer): the entity must still be the incarnation and type the DObj was made for. A DObj
    // its owner made again for other models is found by the next builtin or by the owner's own pose request.
    CentAnim? HeldCentAnim(int number)
    {
        if (!centAnims.TryGetValue(number, out var cent)) return null;
        bool predicted = number == ClientNum;
        var entity = FindPacketEntity(number) ?? FakeEntities.FindEntity(number);
        if (entity == null ? predicted && cent.Type == 1 && cent.Generation == 0
            : (predicted || entity.Generation == cent.Generation) && EntityType(entity.Image) == cent.Type) return cent;
        FreeCentAnim(number, cent);
        return null;
    }

    int xanimFrameClock = int.MinValue, xanimFrametime;

    // Whether the entity is a player or corpse whose client tree holds instances.
    bool HoldsPlayerAnim(int number)
    {
        var packet = FindPacketEntity(number);
        int type = packet != null ? EntityType(packet.Image) : number == ClientNum ? 1 : -1;
        if (type == 1) return playerAnimTrees.TryGetValue(packet == null ? number : packet.Image[GL.entityState_s.clientNum], out var tree) && tree.Children != 0;
        return type == 2 && corpseAnimTrees.TryGetValue(number, out var corpse) && corpse.Children != 0;
    }
    /// <summary>Sees every notetrack CG_ProcessClientNote is given (diagnostics, the suites).</summary>
    internal Action<int, T6XAnimClientNotify>? ClientNoteObserver { get; set; }

    // ===== CG_UpdateEntInfo (t6mp 007d84d0, recovered 004aa530) =====
    // Ahead of CG_AddPacketEntities in CG_DrawActiveFrame: the tree of every snapshot entity with a DObj (not the
    // viewed client's while a demo plays), then of every client script entity in use, advances by
    // cg.frametime * 0.001 with the client notify flag, and the notetracks that step crossed are processed
    // (CG_ProcessFakeEntClientNoteTracks 00436350) before the next entity is stepped. cg.frametime is the cgame clock's
    // advance since the previous frame (cg.time - cg.oldTime, never negative).
    public void UpdateEntInfo(T6ClientScriptRuntime runtime)
    {
        RequireGameplayPhase();
        if (snapshot == null) return;
        int time = ClientTime;
        int frametime = xanimFrametime = xanimFrameClock == int.MinValue ? 0 : Math.Max(0, time - xanimFrameClock);
        xanimFrameClock = time;
        NoteCGameModelMutation();   // the turret controllers read xanimFrametime
        // CG_ShutdownEntity freed the DObj of every entity that left the snapshot.
        // The loops run over a copy: a freed DObj leaves centAnims and a notetrack callback can change the packet order.
        entInfoScratch.Clear();
        entInfoScratch.AddRange(centAnims.Keys);
        foreach (int number in entInfoScratch) HeldCentAnim(number);
        if (centAnims.Count == 0 && playerAnimTrees.Count == 0 && corpseAnimTrees.Count == 0) return;
        float dtime = (float)frametime * T6XAnimTree.DeltaMin;
        entInfoScratch.Clear();
        entInfoScratch.AddRange(packetOrder);
        foreach (int number in entInfoScratch)
        {
            if (DemoPlaying && number == ClientNum) continue;
            UpdateCentAnim(runtime, number, dtime);
        }
        for (int slot = 0; slot < T6ClientFakeEntities.Capacity; ++slot)
        {
            int number = slot + T6ClientFakeEntities.FirstEntity;
            if (FakeEntities.FindEntity(number) != null) UpdateCentAnim(runtime, number, dtime);
        }
    }

    // CG_DObjUpdateInfo (004381e0) under a notify list of its own, then that list's notetracks.
    void UpdateCentAnim(T6ClientScriptRuntime runtime, int number, float dtime, bool notetracks = true)
    {
        // A player's or corpse's tree lives without the DObj; when it holds anything, the DObj CG_Player / CG_Corpse
        // made for the entity is the one stepped (their owner answers without evaluating the scene).
        var cent = HeldCentAnim(number) ?? (HoldsPlayerAnim(number) ? ClientAnimDObj(number) : null);
        if (cent?.Obj.Tree is not { } tree) return;
        var pool = XAnimPool;
        // Retail's list is a stack object of the call; here one list serves each call in turn (it is empty again when the
        // call ends), and a call made from inside a notetrack callback gets a list of its own.
        T6XAnimClientNotifyList notes;
        if (notifyListDepth == 0)
        {
            if (!ReferenceEquals(notifyListPool, pool)) { notifyList = new(pool.Strings); notifyListPool = pool; }
            notes = notifyList!;
        }
        else notes = new(pool.Strings);
        ++notifyListDepth;
        pool.ClientNotifyList = notes;
        try
        {
            tree.DObjUpdateClientInfo(cent.Obj, dtime, 2);
            NoteCGameModelMutation();
            if (notetracks && notes.Notifies.Count != 0)
                foreach (var note in notes.Notifies.ToArray()) ProcessClientNote(runtime, note, number, cent);
        }
        finally
        {
            --notifyListDepth;
            pool.ClientNotifyList = null;
            notes.Clear();
        }
    }

    readonly List<int> entInfoScratch = [];
    T6XAnimClientNotifyList? notifyList;
    T6XAnimInfoPool? notifyListPool;
    int notifyListDepth;

    static bool NoteStarts(ReadOnlySpan<byte> name, ReadOnlySpan<byte> prefix)
    {
        if (name.Length < prefix.Length) return false;
        for (int i = 0; i < prefix.Length; ++i)
            if ((name[i] | (name[i] is >= (byte)'A' and <= (byte)'Z' ? 0x20 : 0)) != prefix[i]) return false;
        return true;
    }

    // ===== CG_ProcessClientNote (00435ef0) =====
    // A flagged animation's notetrack is the script notify (notifyName, notetrack) on the entity. An unflagged one is
    // read by name: the player weapon-hand and clip notes of the player animation, footsteps, and the two script sound
    // callbacks ("sound_" the dog one, "scr_" CodeCallback_SoundNotify, each (localClientNum, entity, name)). Either
    // way "sndnt#alias" then plays the alias on the entity (unless its DObj has flag 0x20) and "rmbnt#name" the rumble.
    void ProcessClientNote(T6ClientScriptRuntime runtime, T6XAnimClientNotify note, int number, CentAnim cent)
    {
        ClientNoteObserver?.Invoke(number, note);
        var instance = runtime.Instance;
        byte[] name = game.sl.SL_ConvertToString(note.NotetrackName).ToArray();
        bool zombieActor = (instance.host!.sSessionModeState & 0x10) != 0 && cent.Type == 0x10;
        if (note.NotifyName == 0 || zombieActor)
        {
            if ((note.NotifyType & 1) != 0 && (uint)number < 0x12) throw new GscTrapException(0x00435ef0,
                "A player animation notetrack needs the clientinfo weapon-hand and clip state (leftHandGun, hideWeaponClipModel, dobjDirty), which the client player animation owns.");
            if (NoteStarts(name, "dogstep_"u8) || NoteStarts(name, "footstep_"u8))
                ProcessFootstepNote(number, cent, note, name);
            bool dog = NoteStarts(name, "sound_"u8);
            if (dog || NoteStarts(name, "scr_"u8))
            {
                byte[] text = new byte[name.Length + 1];
                name.CopyTo(text, 0);
                GscVm.Scr_AddString(instance, text);
                GscVm.Scr_AddObject(instance, GscVariable.Scr_GetEntityId(instance, number, 0, 0));
                GscVm.Scr_AddInt(instance, 0);
                runtime.ExecuteCallback(dog ? "soundNotify" : "CodeCallback_SoundNotify", 3);
            }
        }
        else
        {
            GscVm.Scr_AddConstString(instance, note.NotetrackName);
            GscVm.CScr_NotifyNum(instance, 0, number, 0, note.NotifyName, 1);
        }
        if (NoteStarts(name, "sndnt#"u8) && (cent.Obj.Flags & 0x20) == 0)
        {
            if (DemoPlaying) throw new GscTrapException(0x00435ef0,
                "An animation sound notetrack during a demo needs the demo camera mode (no sound in the free camera).");
            // CG_PlaySound(localClientNum, entityNum, &cent->pose.origin, 0, false, 1.0, alias).
            AudioContext.PlaySoundOnCentity(number, T6SndEmitterCommands.HashName(name.AsSpan(6)));
        }
        if (NoteStarts(name, "rmbnt#"u8))
            Rumble.PlayRumbleInternal(name.AsSpan(6), false, T6ClientRumble.SourceEntity, number, default);
    }

    // initBoneMap (t6mp 00636ae0): the 26 footstep / dogstep notetracks and the bone each steps on, in table order.
    static readonly (string Note, string Bone)[] FootstepBoneMap =
    [
        ("footstep_left_large", "j_ball_le"), ("footstep_left_small", "j_ball_le"), ("footstep_right_large", "j_ball_ri"),
        ("footstep_right_small", "j_ball_ri"), ("footstep_left", "j_ball_le"), ("footstep_right", "j_ball_ri"),
        ("footstep_front_left", "jnt_f_l_ankle"), ("footstep_front_right", "jnt_f_r_ankle"), ("footstep_rear_left", "jnt_r_l_ankle"),
        ("footstep_rear_right", "jnt_r_r_ankle"), ("footstep_front_left_small", "jnt_f_l_ankle"),
        ("footstep_front_right_small", "jnt_f_r_ankle"), ("footstep_rear_left_small", "jnt_r_l_ankle"),
        ("footstep_rear_right_small", "jnt_r_r_ankle"), ("footstep_front_left_shuffle", "jnt_f_l_ankle"),
        ("footstep_front_right_shuffle", "jnt_f_r_ankle"), ("footstep_rear_left_shuffle", "jnt_r_l_ankle"),
        ("footstep_rear_right_shuffle", "jnt_r_r_ankle"), ("footstep_front_left_scrape", "jnt_f_l_knee_upper_dmg"),
        ("footstep_front_right_scrape", "jnt_f_r_knee_upper_dmg"), ("footstep_rear_left_scrape", "jnt_r_l_knee_upper_dmg"),
        ("footstep_rear_right_scrape", "jnt_r_r_knee_upper_dmg"), ("dogstep_lf", "j_palm_le"), ("dogstep_rf", "j_palm_ri"),
        ("dogstep_lr", "j_ball_le"), ("dogstep_rr", "j_ball_ri"),
    ];

    // ===== CG_ProcessFootstepNote (t6mp 00435e50) =====
    // A centity of the next snapshot (flags378 bit 2) queues a footstep event (CG_AddFootstepEvent) named by the note's
    // notify name, else its notetrack name, on the bone gBoneMap gives the notetrack (none: the "_" const).
    void ProcessFootstepNote(int number, CentAnim cent, T6XAnimClientNotify note, ReadOnlySpan<byte> name)
    {
        if (!centPresent.Contains(number)) return;
        string text = Encoding.Latin1.GetString(name);
        string bone = FootstepBoneMap.FirstOrDefault(entry => entry.Note == text).Bone ?? "_";
        var events = EntityEvents ?? throw new GscTrapException(0x00449d70, "CG_AddFootstepEvent has no cgame event owner.");
        events.AddFootstepEvent(number, cent.Type, note.NotifyName != 0 ? note.NotifyName : note.NotetrackName, XAnimName(bone));
    }

    readonly T6XAnimCalcAnimInfo xanimCalc = new();
    static readonly uint[] AllParts = [~0u, ~0u, ~0u, ~0u, ~0u];

    // ===== The local pose of an entity's DObj for its presentation: DObjCalcAnim (t6mp 00449710) =====
    // DObjCalcSkel asks for the bones a frame draws; a presentation poses the whole object, so every part is asked
    // for on a skeleton that holds none yet. The result is each model's bones as CalcSkelRootBones /
    // CalcSkelNonRootBones (00716f70) take them: the animated rotation, and the animated translation, to which a bone
    // behind the model's roots adds XModel.trans. Null when the DObj the presentation holds (this incarnation, type
    // and model list) has no tree with an instance: the presentation then keeps the model's own pose. A record made
    // for another DObj is the freed one's (CG_SafeDObjFree).
    internal T6BoneSample[][]? CentAnimLocals(int number, int generation, int type, ReadOnlySpan<uint> models) =>
        CentAnimLocals(number, generation, type, models, null);

    // With <paramref name="scratch"/> (the received model pass), the arrays are the entity's own and the result is valid
    // until the next pass poses it; without, they are new and the caller keeps them.
    T6BoneSample[][]? CentAnimLocals(int number, int generation, int type, ReadOnlySpan<uint> models, CGameModelState? scratch)
    {
        if (centAnims.TryGetValue(number, out var cent) &&
            (cent.Generation != generation || cent.Type != type || !cent.Models.AsSpan().SequenceEqual(models)))
        {
            FreeCentAnim(number, cent);
            cent = null;
        }
        if (type is 6 or 0xe && number < T6ClientFakeEntities.FirstEntity && IsZombiesSession &&
            FindPacketEntity(number) is { } packet && packet.Generation == generation && EntityType(packet.Image) == type &&
            TryReadScriptMoverAnim(packet.Image, type, out byte treeId, out uint animIndex) &&
            (treeId != 0 || animIndex != 0))
        {
            if (cent == null)
            {
                if (models.Length == 0) return null;
                cent = CreateCentAnim(number, generation, type, models.ToArray(), packet);
            }
            else
            {
                UpdateScriptMoverClientAnimation(packet.Image, type, cent, allowClear: false);
            }
        }
        // An actor's or actor corpse's DObj is the one CG_UpdateActorDObj (004e7060) made over its actorinfo tree: retail
        // poses it from that tree with no further step. A corpse whose copied animation state never changes (it keeps the
        // actor's death state) reaches no ClientAnimDObj caller, so its record is made here, over that same tree.
        if (cent == null && type is ActorEntityType or ActorCorpseEntityType && models.Length != 0 &&
            FindActorDObj(number) is { Tree: not null } && FindPacketEntity(number) is { } actorPacket &&
            actorPacket.Generation == generation && EntityType(actorPacket.Image) == type)
            cent = CreateCentAnim(number, generation, type, models.ToArray(), actorPacket);
        if (cent == null) return null;
        var obj = cent.Obj;
        if (obj.Tree is not { Children: not 0 }) return null;
        using var calc = T6Profile.Scope(T6ProfileScopes.ClientCentanimCalc);
        Array.Clear(obj.SkelAnimPartBits);
        float[] mat;
        T6BoneSample[][] result;
        if (scratch == null)
        {
            mat = new float[obj.NumBones * 8];
            result = new T6BoneSample[models.Length][];
        }
        else
        {
            mat = scratch.AnimMat ?? [];
            if (mat.Length != obj.NumBones * 8) scratch.AnimMat = mat = new float[obj.NumBones * 8];
            else Array.Clear(mat);
            result = scratch.AnimLocals ?? [];
            if (result.Length != models.Length) scratch.AnimLocals = result = new T6BoneSample[models.Length][];
        }
        T6XAnimCalc.DObjCalcAnim(obj, AllParts, xanimCalc, mat);
        int flat = 0;
        for (int model = 0; model < models.Length; ++model)
        {
            var (_, shape, trans) = XAnimModel(models[model]);
            var locals = result[model];
            if (locals == null || locals.Length != shape.NumBones) locals = result[model] = new T6BoneSample[shape.NumBones];
            for (int bone = 0; bone < locals.Length; ++bone, ++flat)
            {
                // DObjAnimMat: quat[4], trans[3], transWeight.
                int at = flat * 8;
                var translation = new System.Numerics.Vector3(mat[at + 4], mat[at + 5], mat[at + 6]);
                int behind = bone - shape.NumRootBones;
                if (behind >= 0) translation = new(trans[behind * 3] + translation.X, trans[behind * 3 + 1] + translation.Y, trans[behind * 3 + 2] + translation.Z);
                locals[bone] = new(translation, new(mat[at], mat[at + 1], mat[at + 2], mat[at + 3]));
            }
        }
        return result;
    }

    // CG_FreeEntityDObjInfo (00417590) at the end of a level, and the strings this owner held.
    void ClearXAnimOwners()
    {
        foreach (var cent in centAnims.Values) cent.Tree?.XAnimFreeTree();
        foreach (var tree in orphanedTrees.Concat(playerAnimTrees.Values).Concat(corpseAnimTrees.Values)) tree.XAnimFreeTree();
        orphanedTrees.Clear(); playerAnimTrees.Clear(); corpseAnimTrees.Clear(); playerCentTrees.Clear(); animClients.Clear();
        centAnims.Clear(); xanims.Clear(); xanimModels.Clear(); animationTreeNames.Clear();
        xanimPool = null; xanimFrameClock = int.MinValue;
        NoteCGameModelMutation();
        foreach (uint handle in xanimNames.Values) game.sl.SL_RemoveRefToString(handle);
        xanimNames.Clear();
    }
}

internal sealed partial class T6ClientAudioContext
{
    // CG_PlaySound (recovered 0049dfa0) with the centity's pose as its origin: the origin is a pointer the playback reads, so a
    // null alias or an uninitialized sound system (SND_Playback returns -1) never reaches the pose.
    internal int PlaySoundOnCentity(int entity, uint alias) =>
        alias == 0 || !initialized() ? -1 : PlayOneShot(new(0, entity, alias, SoundPose(entity), 0, 1));
}
