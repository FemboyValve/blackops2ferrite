using System.Buffers.Binary;
using System.Text;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

// ============================================================================
// The cgame actors (t6zm): eType 0x10 (an actor) and 0x12 (an actor corpse).
//
//   CG_SetNextSnap, the actor states        0043dbb8..  cg.bgs.actorinfo[actorIndex] from the snapshot's actorState_s
//   ResetEntity_Internal, case 0x10 / 0x12  007d1390    CG_ResetActorEntity (00497780) / the corpse info copy (007d1884)
//   CG_UpdateActorDObj                      004e7060    the DObj: the selected game model and the actorinfo attachments
//   CG_Actor                                00694470    CG_ProcessEntity case 0x10 (004cd5b6)
//   CG_ActorCorpse                          00528060    CG_ProcessEntity case 0x12 (004cd5dc)
//   BG_Actor_UpdateAnimationState           00507260 -> 0040b370 -> BG_AnimStateDef_SetNewAnimationState 00792d60
//
// actorInfo_t (0x4f4) lives at cg +0x72af0 (32, by entityState lerp.u.actorIndex, es +0x54); the corpse records at
// cgs +0x33b8 (8, by entity number - 0x36). The DObj is the received cgame scene's (T6ReceivedCgameModelScene); the
// actorinfo's small tree (pXAnimTree +0x4f0) is the DObj's tree. Open presentation with no reader in this client: the
// compass actor records (CG_CompassUpdateDogInfo 0069b640 / CG_CompassUpdateZombieInfo 0046e420, no compass owner),
// the ragdoll fields (no ragdoll owner sets cent->pose.isRagdoll, so ResetEntity_Internal's handoff moves zeros), the
// FX mark relocation of a re-created DObj (FX_MarkEntUpdateBegin / End, 0052e700 / 006a1270: no mark is bound to an
// actor DObj here) and the frustum cull ahead of R_AddDObjToScene (00575dd0 / 00722d60, the renderer culls).
// ============================================================================
internal sealed partial class T6ClientScriptWorld
{
    internal const int ActorEntityType = 0x10, ActorCorpseEntityType = 0x12;
    const int ActorInfoCount = 32, ActorCorpseCount = 8, FirstActorCorpse = 0x36;

    /// <summary>actorInfo_t (0x4f4): the members the cgame reads.</summary>
    internal sealed class ClientActorInfo
    {
        internal int InfoValid, NextValid, ActorNum, EntityNum;     // +0 / +4 / +8 / +0xc
        internal string Name = "";                                  // +0x10, char[32]
        internal string Model = "";                                 // +0x30, char[64]
        internal readonly string[] AttachModelNames = ["", "", "", "", "", ""];   // +0x70, char[6][64]
        internal readonly string[] AttachTagNames = ["", "", "", "", "", ""];     // +0x1f0, char[6][64]
        // modelChecksum (+0x370), attachModelChecksums (+0x374), attachTagChecksums (+0x38c): the configstring
        // (stringChecksums[index] << shift) + index. The configstring a checksum stands for is kept: its checksum
        // changes exactly when the configstring does.
        internal string? ModelSource;
        internal readonly string?[] AttachModelSources = new string?[6], AttachTagSources = new string?[6];
        internal uint AttachIgnoreCollision;                        // +0x3a4
        internal int Animating, AnimationState;                     // animInfo.lerp: bAnimating +0x3a8, animationState +0x3ac
        internal int AnimScriptedAnim, NextAnimScriptedAnim;        // +0x3e4 / +0x3e8
        internal bool DObjDirty;                                    // +0x4ec
        internal T6XAnimTree? Tree;                                 // +0x4f0

        // The corpse copy (rep movsd of 0x13d dwords, 007d18f4) keeps the corpse record's own tree.
        internal void CopyFrom(ClientActorInfo actor)
        {
            InfoValid = actor.InfoValid; NextValid = actor.NextValid; ActorNum = actor.ActorNum; EntityNum = actor.EntityNum;
            Name = actor.Name; Model = actor.Model; ModelSource = actor.ModelSource;
            for (int i = 0; i < 6; ++i)
            {
                AttachModelNames[i] = actor.AttachModelNames[i]; AttachTagNames[i] = actor.AttachTagNames[i];
                AttachModelSources[i] = actor.AttachModelSources[i]; AttachTagSources[i] = actor.AttachTagSources[i];
            }
            AttachIgnoreCollision = actor.AttachIgnoreCollision;
            Animating = actor.Animating; AnimationState = actor.AnimationState;
            AnimScriptedAnim = actor.AnimScriptedAnim; NextAnimScriptedAnim = actor.NextAnimScriptedAnim;
            DObjDirty = actor.DObjDirty;
        }
    }

    readonly ClientActorInfo[] actorInfos = Enumerable.Range(0, ActorInfoCount).Select(_ => new ClientActorInfo()).ToArray();
    readonly ClientActorInfo[] actorCorpseInfos = Enumerable.Range(0, ActorCorpseCount).Select(_ => new ClientActorInfo()).ToArray();

    /// <summary>The client DObj CG_UpdateActorDObj made for an actor or actor corpse: its models (the selected game model,
    /// then the attachments with their tags) and the tree it was made over.</summary>
    internal sealed record ActorDObj(T6ClientModelScene.Model[] Models, T6XAnimTree Tree);
    readonly Dictionary<int, ActorDObj> actorDObjs = [];

    internal ClientActorInfo ActorInfo(int index) => (uint)index < ActorInfoCount ? actorInfos[index]
        : throw new GscTrapException(0x0043dbcc, $"cg.bgs.actorinfo index {index} exceeds the 32 actor records.");
    ClientActorInfo ActorCorpseInfo(int number) => (uint)(number - FirstActorCorpse) < ActorCorpseCount
        ? actorCorpseInfos[number - FirstActorCorpse]
        : throw new GscTrapException(0x005280b7, $"Actor corpse entity {number} is outside the 8 corpse records from 0x36.");

    static int ActorIndex(byte[] image) => BinaryPrimitives.ReadInt32LittleEndian(
        image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.u));                       // lerp.u.actorIndex, es +0x54
    static byte ActorAIType(byte[] image) => image[GL.entityState_s.lerp + GL.LerpEntityState.u + 0x16];   // es +0x6a
    static int ActorTeam(byte[] image) => BinaryPrimitives.ReadInt32LittleEndian(
        image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.u + 8));                   // lerp.u.actor.team, es +0x5c

    ClientActorInfo InfoForEntity(int number, byte[] image) => EntityType(image) == ActorCorpseEntityType
        ? ActorCorpseInfo(number) : ActorInfo(ActorIndex(image));

    internal ActorDObj? FindActorDObj(int number) => actorDObjs.GetValueOrDefault(number);

    /// <summary>DIAGNOSTIC (flow probe clcorpses): each actor corpse record with a tree: entity, DObj, the cent's tree,
    /// and the tree's leaf infos (animation, weight, goal weight, time).</summary>
    internal string DiagnosticActorCorpses()
    {
        var lines = new List<string>();
        for (int i = 0; i < ActorCorpseCount; ++i)
        {
            var info = actorCorpseInfos[i];
            if (info.Tree == null) continue;
            int number = FirstActorCorpse + i;
            var dobj = FindActorDObj(number);
            string cent = centAnims.TryGetValue(number, out var c) ? $"cent(tree same={ReferenceEquals(c.Obj.Tree, info.Tree)})" : "nocent";
            string leaves = string.Join(",", info.Tree.Infos().Where(x => x.Parts != null).Select(x => System.FormattableString.Invariant(
                $"{x.Parts!.Name}:w{x.Weight:F2}/g{x.GoalWeight:F2}/t{x.CurrentAnimTime:F2}")));
            // The presentation's pose (CentAnimLocals) now and with every leaf at 0.99: null, or the summed rotation angle
            // (degrees) of every bone away from identity (0 = the bind pose / T-pose).
            string pose = "";
            if (dobj != null && FindPacketEntity(number) is { } packet)
            {
                string Measure()
                {
                    var locals = CentAnimLocals(number, packet.Generation, ActorCorpseEntityType, ModelHeaders(dobj.Models));
                    if (locals == null) return "null";
                    double sum = locals.SelectMany(model => model).Sum(sample =>
                        2.0 * Math.Acos(Math.Min(1.0, Math.Abs((double)sample.Rotation.W))) * 180.0 / Math.PI);
                    return System.FormattableString.Invariant($"{sum:F0}deg");
                }
                string end = Measure();
                var leavesNow = info.Tree.Infos().Where(x => x.Parts != null).ToArray();
                float[] saved = leavesNow.Select(x => x.CurrentAnimTime).ToArray();
                foreach (var leaf in leavesNow) leaf.CurrentAnimTime = Math.Min(leaf.CurrentAnimTime, 0.99f);
                string before = Measure();
                for (int k = 0; k < leavesNow.Length; ++k) leavesNow[k].CurrentAnimTime = saved[k];
                pose = $" pose now {end} at0.99 {before}";
            }
            lines.Add($"{number} state {info.AnimationState} dobj {(dobj != null ? "yes" : "no")}{(dobj != null && ReferenceEquals(dobj.Tree, info.Tree) ? "(tree)" : "")} {cent} children {info.Tree.Children} [{leaves}]{pose}");
        }
        return lines.Count == 0 ? "none" : string.Join(" | ", lines);
    }

    string Configstring(int index) => Encoding.Latin1.GetString(engine.gameState.Get(index));
    static string Truncate(string text, int size) => text.Length < size ? text : text[..(size - 1)];

    // ===== t6zm CG_SetNextSnap 0043d380, the actor states (0043dbb8..0043de33) =====
    // For each actorState_s of the next snapshot: its actorinfo is valid (+0, +4), takes the actor number, entity number,
    // the attach collision bits and the next scripted animation; the name (strcmp, then a 32-byte copy); the model
    // (configstring 0x436 + modelindex) and the six attachments (0x436 + attachModelIndex[i], 0xa41 + attachTagIndex[i]),
    // each copied when its configstring changed and differs from the held name, which makes the DObj dirty.
    void AdmitActorStates(ServerSnapshot next)
    {
        foreach (byte[] state in T6ServerGame.DecodeActorStates(next))
        {
            int index = BinaryPrimitives.ReadInt32LittleEndian(state.AsSpan(0));
            var info = ActorInfo(index);
            info.InfoValid = 1; info.NextValid = 1;
            info.ActorNum = index;
            info.EntityNum = BinaryPrimitives.ReadInt32LittleEndian(state.AsSpan(4));
            info.AttachIgnoreCollision = BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(0x3c));
            info.NextAnimScriptedAnim = BinaryPrimitives.ReadInt32LittleEndian(state.AsSpan(0x60));
            int end = state.AsSpan(0x40, 32).IndexOf((byte)0);
            string name = Encoding.Latin1.GetString(state, 0x40, end < 0 ? 32 : end);
            if (name != info.Name) info.Name = Truncate(name, 32);                                   // 0043dc3d strncpy 0x20
            Refresh(ref info.ModelSource, ref info.Model, 0x436 + BinaryPrimitives.ReadInt32LittleEndian(state.AsSpan(8)));
            for (int i = 0; i < 6; ++i)
            {
                Refresh(ref info.AttachModelSources[i], ref info.AttachModelNames[i],
                    0x436 + BinaryPrimitives.ReadInt32LittleEndian(state.AsSpan(0xc + i * 4)));
                Refresh(ref info.AttachTagSources[i], ref info.AttachTagNames[i],
                    0xa41 + BinaryPrimitives.ReadInt32LittleEndian(state.AsSpan(0x24 + i * 4)));
            }

            void Refresh(ref string? source, ref string held, int configstring)
            {
                string text = Configstring(configstring);
                if (source == text) return;                                                          // 00450090 checksum
                if (held != text) { held = Truncate(text, 64); info.DObjDirty = true; }             // 0041c220 strncpy 0x40
                source = text;
            }
        }
    }

    // ===== t6zm CG_ResetActorEntity 00497780 (ResetEntity_Internal case 0x10) =====
    // The actorinfo's animation lerp restarts (-1 / 0); its small tree is made again over the AI type's animations
    // (aiIndexMap, 005fcfb0) when it has none or another; every goal weight clears at once; the DObj is dirty and made
    // again.
    void ResetActorEntity(int number, byte[] image)
    {
        var info = ActorInfo(ActorIndex(image));
        info.AnimationState = -1; info.Animating = 0;
        if ((game.clientInst.host!.sSessionModeState & 0x10) == 0)
            throw new GscTrapException(0x004977ef, "CG_ResetActorEntity outside Zombies has no actor tree (aiIndexMap is a Zombies table).");
        T6XAnims anims = game.ResolveActorAnimTree(ActorAIType(image));                          // 004977f9 005fcfb0
        if (info.Tree == null || !ReferenceEquals(info.Tree.Anims, anims))
        {
            if (info.Tree != null)
            {
                FreeActorDObj(number);                                                               // 00497841 00572120
                info.Tree.XAnimFreeTree();                                                           // 00497850 00515ed0
            }
            info.Tree = new T6XAnimTree(anims, XAnimPool) { Inst = 1 };                             // 00497859 00473d70
        }
        info.DObjDirty = true;
        info.Tree.XAnimClearTreeGoalWeights(0, 0.0f);                                                // 00497885 00523830
        NoteCGameModelMutation();
        UpdateActorDObj(number, image, info);                                                        // 00497891 004e7060
    }

    // ===== t6zm ResetEntity_Internal 007d1390, case 0x12 (007d1884..007d1a0c) =====
    // A corpse made from its actor this snapshot (eFlags 0x10), or whose record held another actor, copies the actor's
    // info over its record (keeping the record's tree); the record's tree is made again over the AI type's animations
    // when it has none or another, and the actor's tree is cloned into it when both play the same animations. The
    // record's DObj is dirty.
    void ResetActorCorpse(int number, byte[] image)
    {
        if (DemoPlaying) throw new GscTrapException(0x007d1885, "An actor corpse during a demo needs Demo_IsActorCorpseOutOfSync.");
        var corpse = ActorCorpseInfo(number);
        var actor = ActorInfo(ActorIndex(image));
        corpse.AnimationState = -1; corpse.Animating = 0;
        if ((EFlags(image) & 0x10) != 0 || corpse.ActorNum != actor.ActorNum)
        {
            corpse.CopyFrom(actor);
            if ((game.clientInst.host!.sSessionModeState & 0x10) == 0)
                throw new GscTrapException(0x007d1905, "An actor corpse outside Zombies has no actor tree.");
            T6XAnims anims = game.ResolveActorAnimTree(ActorAIType(image));                      // 007d1915 005fcfb0
            if (corpse.Tree == null || !ReferenceEquals(corpse.Tree.Anims, anims))
            {
                if (corpse.Tree != null)
                {
                    FreeActorDObj(number);                                                           // 007d195b 00572120
                    corpse.Tree.XAnimFreeTree();                                                     // 007d196a 00515ed0
                }
                corpse.Tree = new T6XAnimTree(anims, XAnimPool) { Inst = 1 };                       // 007d1973 00473d70
            }
            if (actor.Tree != null && ReferenceEquals(actor.Tree.Anims, corpse.Tree.Anims))
                T6XAnimTree.XAnimCloneAnimTree(actor.Tree, corpse.Tree);                             // 007d19c3 0068d610
        }
        corpse.DObjDirty = true;                                                                     // 007d1a02
        NoteCGameModelMutation();
    }

    // CG_SafeDObjFree of an actor's or corpse's DObj: the composition, and the animation record made over it.
    void FreeActorDObj(int number)
    {
        actorDObjs.Remove(number);
        if (centAnims.TryGetValue(number, out var cent)) FreeCentAnim(number, cent);
        NoteCGameModelMutation();
    }

    // ===== t6zm CG_UpdateActorDObj 004e7060 =====
    // For an entity of the next snapshot (centity flags378 bit 2): the game model CG_WhatModelShouldLocalPlayerSee
    // (004e74c0) picks from the entity's index / enemyModel and the actor's team. With a tree and no model, the tree's
    // infos are freed (005010f0) and the DObj too; otherwise a DObj that is not dirty, over the same tree and with the same
    // first model is kept, any other freed, and with a tree one is made again: the model, then each attachment of the
    // actorinfo up to its first empty name (XModelPrecache 00722fe0, the tag SL_FindString 006265d0).
    void UpdateActorDObj(int number, byte[] image, ClientActorInfo info)
    {
        int model = ActorModelIndex(number, image);
        var tree = info.Tree;
        actorDObjs.TryGetValue(number, out var held);
        if (tree != null && model == 0)
        {
            tree.XAnimFreeTree();                                                                    // 004e7102 005010f0
            if (held != null) FreeActorDObj(number);                                                 // 004e7123 00572120
            NoteCGameModelMutation();
            return;
        }
        uint baseModel = model == 0 ? 0 : ReceivedModel(model);
        if (held != null)
        {
            if (!info.DObjDirty && ReferenceEquals(tree, held.Tree) && held.Models[0].Header == baseModel) return;
            FreeActorDObj(number);                                                                   // 004e718d 00572120
        }
        if (tree == null) return;                                                                    // 004e7243: no tree, no DObj
        var models = new List<T6ClientModelScene.Model> { new(baseModel) };
        for (int i = 0; i < 6 && info.AttachModelNames[i].Length != 0; ++i)
        {
            uint header = game.Database.Find(XAssetType.XModel, info.AttachModelNames[i])?.Header ??
                throw new GscTrapException(0x004e71f6, $"Actor attachment model '{info.AttachModelNames[i]}' is not loaded.");
            string tag = info.AttachTagNames[i];
            models.Add(new(header, tag.Length == 0 ? null : tag));
        }
        actorDObjs[number] = new(models.ToArray(), tree);                                           // 004e7266 004cb9c0
        info.DObjDirty = false;                                                                      // 004e729c
        NoteCGameModelMutation();
    }

    // ===== t6zm 004e74c0: CG_WhatModelShouldLocalPlayerSee for an actor (team = lerp.u.actor.team) =====
    int ActorModelIndex(int number, byte[] image)
    {
        int index = BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(GL.entityState_s.index));
        int enemy = BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(GL.entityState_s.enemyModel));
        int faction = BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.faction));
        var (viewer, team) = CGameModelViewer();
        return SelectModel(index, enemy, ActorTeam(image), faction >> 4, viewer, team);
    }

    // ===== The CG_SetNextSnap tail: CG_UpdateActorDObj for the actors of the next snapshot (0043e938, the actor list;
    // 00445eb5, the entity loop's eType 0x10 arm) =====
    void UpdateActorDObjs(IReadOnlyDictionary<int, Entity> next)
    {
        foreach (var (number, entity) in next)
            if (EntityType(entity.Image) == ActorEntityType) UpdateActorDObj(number, entity.Image, ActorInfo(ActorIndex(entity.Image)));
        foreach (int number in actorDObjs.Keys.Where(number => !next.ContainsKey(number)).ToArray()) FreeActorDObj(number);
    }

    // ===== t6zm BG_Actor_UpdateAnimationState 00507260 -> 0040b370 (localClientNum 0) =====
    // A new animation state (entityState un2 +0x90), or one that is not 0 / 0x100 whose lerp is not animating or whose
    // tree is empty (004d4d40), is set (00792d60).
    void UpdateActorAnimationState(int number, byte[] image, ClientActorInfo info)
    {
        int state = BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.un2));
        var tree = info.Tree;
        bool changed = state != info.AnimationState ||
            ((state & ~0x100) != 0 && (info.Animating == 0 || (tree != null && tree.Children == 0)));
        if (!changed) return;
        // ===== t6zm BG_AnimStateDef_SetNewAnimationState 00792d60 =====
        // The client DObj (none: nothing happens); the state row's substate animation, notify and restart flag; the
        // blend 0.2 (bea744), divided by the entity's client animation rate when positive; every goal weight of the tree
        // clears over the blend and the animation takes its complete goal weight 1 at that rate, notify type 2.
        var cent = ClientAnimDObj(number);                                                           // 00792d87 GetDObj
        if (cent?.Obj.Tree is not { } dobjTree) return;
        var row = game.BG_ActorAnimStateRow(ActorAIType(image), state, image[GL.entityState_s.un2 + 2]);
        if (DemoPlaying) throw new GscTrapException(0x00792df0, "An actor animation state during a demo needs the demo jump time (004a0b30).");
        float rate = T6EntityAnimRates.For(game.Database).Client(number);                           // 00792dfc 00477de0
        float blend = BitConverter.Int32BitsToSingle(0x3e4ccccd);
        if (rate > 0f) blend = BitConverter.Int32BitsToSingle(0x3e4ccccd) / rate;
        dobjTree.XAnimClearTreeGoalWeights(0, blend);                                                // 00792e7e 00523830
        dobjTree.XAnimSetCompleteGoalWeight(cent.Obj, row.Animation, 1.0f, blend, rate, row.Notify, 2, row.Restart, -1);   // 00792ee5 0057a560
        info.Animating = 1;
        info.AnimationState = state;
        NoteCGameModelMutation();
    }

    // ===== t6zm CG_Actor 00694470, the cgame steps ahead of the draw =====
    // Not hidden (eFlags 0x20), not a demo-hidden entity, a DObj: the AI type's client main thread once (flags378 +4 bit
    // 0x20, CG_EntityNeedsClientMainThread 00436770), entityspawned once (CG_EntityNeedsScriptThread 005e43b0), then the
    // animation state; last, CG_DoTouchTriggers (006a5b30) for an actor on local client 0.
    void ProcessActor(T6ClientScriptRuntime runtime, int number, byte[] image, CentScript cent, bool loadScripts)
    {
        if ((EFlags(image) & 0x20) != 0) return;
        if (DemoPlaying && (EFlags2(image) & 0x20000) != 0) return;
        if (!actorDObjs.ContainsKey(number)) return;                                                // 006944b6 00612dd0
        var instance = runtime.Instance;
        var state = RequireCGameModelState(number);
        if (loadScripts && (state.Flags1 & 0x20) == 0)
        {
            state.Flags1 |= 0x20;
            byte type = ActorAIType(image);
            if (type != 0 && AIType(type) is { Main: not 0 } ai)
                GscVariable.RemoveRefToObject(instance, GscVm.Scr_ExecEntThreadNum(instance, number, 0, ai.Main, 0, 0));   // 00694503 005914d0
        }
        if (loadScripts && !cent.Thread)
        {
            cent.Thread = true;
            GscVm.Scr_AddInt(instance, 0);
            runtime.ExecuteEntityCallback("entityspawned", number, 1);
        }
        UpdateActorAnimationState(number, image, ActorInfo(ActorIndex(image)));                      // 00694569 00507260
        // 006946fa: an actor (eType 0x10) on local client 0 (004bfb00) touches the client triggers (T6ClientTriggers.cs).
        DoTouchTriggers(runtime, number, image, CentPose(number).Origin);                            // 00694713 006a5b30
    }

    // ===== t6zm CG_ActorCorpse 00528060, the cgame steps ahead of the draw =====
    // Not hidden, not demo-hidden: the corpse record's DObj (CG_UpdateActorDObj), then, with a DObj, its animation state.
    void ProcessActorCorpse(int number, byte[] image)
    {
        if ((EFlags(image) & 0x20) != 0) return;
        if (DemoPlaying && (EFlags2(image) & 0x20000) != 0) return;
        if (DemoPlaying) throw new GscTrapException(0x005280a1, "An actor corpse during a demo needs Demo_IsActorCorpseOutOfSync.");
        var info = ActorCorpseInfo(number);
        UpdateActorDObj(number, image, info);                                                        // 005280cc 004e7060
        if (actorDObjs.ContainsKey(number)) UpdateActorAnimationState(number, image, info);          // 005280ec 00507260
    }

    // ===== R_AddDObjToScene of CG_Actor (006946ee) / CG_ActorCorpse (00528197): whether the DObj is drawn =====
    // An actor centity with flags378 +4 bit 0x40: drawn while a followed client is viewed in third person for the model,
    // or while the client is in third person (otherFlags 4) for the model, or when it is not owned by the viewing client.
    internal bool ActorDrawn(int number, byte[] image)
    {
        if (EntityType(image) != ActorEntityType || (RequireCGameModelState(number).Flags1 & 0x40) == 0) return true;
        var cg = engine.cgArray ?? throw new InvalidOperationException("Actor draw gating has no cgame owner.");
        uint other = cg.predictedPlayerState.otherFlags;
        if ((other & 2) != 0) return cg.renderingThirdPerson == 1;
        if ((other & 4) != 0 && cg.renderingThirdPerson == 1) return true;
        int owner = BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.u + 0xc));
        return owner == 0x3ff || owner != cg.clientNum;
    }

    // The lighting origin R_AddDObjToScene receives: the pose origin 32 up (c5b71c); a corpse 12 up prone (eFlags 8,
    // c62674), 20 up crouched (eFlags 4, bc6a34).
    internal System.Numerics.Vector3? ActorLightingOrigin(int number, System.Numerics.Vector3 origin)
    {
        var entity = FindPacketEntity(number);
        if (entity == null) return null;
        int type = EntityType(entity.Image);
        if (type == ActorEntityType) return origin with { Z = origin.Z + 32f };
        if (type != ActorCorpseEntityType) return null;
        uint flags = EFlags(entity.Image);
        return origin with { Z = origin.Z + ((flags & 8) != 0 ? 12f : (flags & 4) != 0 ? 20f : 32f) };
    }

    void ClearActors()
    {
        foreach (var info in actorInfos.Concat(actorCorpseInfos))
        {
            info.Tree?.XAnimFreeTree();
            info.Tree = null;
        }
        for (int i = 0; i < ActorInfoCount; ++i) actorInfos[i] = new();
        for (int i = 0; i < ActorCorpseCount; ++i) actorCorpseInfos[i] = new();
        actorDObjs.Clear();
        NoteCGameModelMutation();
    }
}

internal static class T6ClientActorBuiltins
{
    internal static void Register() => GscNatives.Register(0x007c9700, (GscBuiltinMethod)GetCharacterIndex);

    // ===== t6zm 007c8c80 (t6mp key 007c9700): CScr_GetCharacterIndex() =====
    // The centity (the predicted one for the local client's entity): an actor or actor corpse answers the high byte of
    // lerp.u.actor.aiType (es +0x6b), a script mover es +0x73, anything else 0.
    static void GetCharacterIndex(GscInstance instance, scr_entref_t reference)
    {
        var world = T6ClientEntityQueryBuiltins.World(instance, 0x007c9700);
        if (T6ClientEntityQueryBuiltins.Centity(instance, world, reference, 0x007c9700) is not { } image) return;
        int type = BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.eType));
        byte index = type is T6ClientScriptWorld.ActorEntityType or T6ClientScriptWorld.ActorCorpseEntityType ? image[0x6b]
            : type == 6 ? image[0x73] : (byte)0;
        GscVm.Scr_AddInt(instance, index);                                                       // 007c8d1d 00441700
    }
}
