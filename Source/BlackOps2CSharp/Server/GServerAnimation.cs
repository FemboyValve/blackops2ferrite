using T6.Content;
using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // The actor clips are loaded with ZombieAnimationString (the server SL).
    // The runtime pool must use that same table, including binary anim maps.
    sealed class ServerAnimationStrings(T6ServerGame game) : IT6XAnimStrings
    {
        readonly Dictionary<uint, (uint Size, int References)> maps = [];
        public uint EndNotetrackName => game.scr_const["end"];
        public uint JumpcutName => game.scr_const["jumpcut"];
        public uint GetStringOfSize(ReadOnlySpan<byte> bytes)
        {
            uint id = game.sl.SL_GetStringOfSize(bytes, 0, (uint)bytes.Length, 0xb);
            maps[id] = ((uint)bytes.Length, maps.TryGetValue(id, out var old) ? old.References + 1 : 1);
            return id;
        }
        public ReadOnlySpan<byte> Bytes(uint id) => game.sl.Chars(id);
        public void AddRef(uint id)
        {
            game.sl.SL_AddRefToString(id);
            if (maps.TryGetValue(id, out var old)) maps[id] = (old.Size, old.References + 1);
        }
        public void Release(uint id)
        {
            if (!maps.TryGetValue(id, out var old)) { game.sl.SL_RemoveRefToString(id); return; }
            game.sl.SL_RemoveRefToStringOfSize(id, old.Size);
            if (old.References == 1) maps.Remove(id); else maps[id] = (old.Size, old.References - 1);
        }
    }

    T6XAnimInfoPool ActorAnimationPool => actorAnimPool ??= new(new ServerAnimationStrings(this))
    {
        ServerNotify = G_ServerAnimationNotify,
    };

    // ZM NotifyServerNotetrack's no-list arm delivers immediately, without
    // ScriptPump; the surrounding script/frame owner decides when to pump.
    void G_ServerAnimationNotify(int number, uint name, uint track)
    {
        GscVm.Scr_AddConstString(inst, track);
        GscVm.Scr_NotifyNum(inst, number, 0, name, 1);
    }

    // ZM006cbb60 / 008dd9c0: old-time runs before script/trigger passes.
    void G_DObjInitActorServerTime(uint ent, float delta)
    {
        if (Com_GetServerDObj(mem.I32(ent + GE.s_number))?.ActorAnimationTree is not { } tree) return;
        tree.DObjInitServerTime(new T6XAnimDObj { Tree = tree, EntNum = mem.I32(ent + GE.s_number) + 1 }, delta);
    }

    // ZM0041dae0 uses literal00c1df04 (0.05), a retained64-entry list,
    // actual entity notifies and ScriptPump0082f0a0 after EACH notify. The
    // typed actor tree is the server owner; player pose trees remain separate.
    void G_DObjUpdateActorServerTime(uint ent)
    {
        var tree = Com_GetServerDObj(mem.I32(ent + GE.s_number))?.ActorAnimationTree;
        // Native clears/installs the global list BEFORE looking up the DObj.
        // A recursive update of a model-less entity must also clear an outer
        // queue. With no pool yet there cannot be an outstanding actor queue.
        var pool = tree?.Pool ?? actorAnimPool;
        if (pool == null) return;
        pool.ServerNotify ??= G_ServerAnimationNotify;
        var previous = pool.ServerNotifyList;
        var list = new T6XAnimServerNotifyList(pool.Strings);
        previous?.Clear();
        pool.ServerNotifyList = list;
        try
        {
            tree?.DObjUpdateServerTime(new T6XAnimDObj { Tree = tree, EntNum = mem.I32(ent + GE.s_number) + 1 }, 0.05f, true);
            for (int i = 0; i < list.Notifies.Count; ++i)
            {
                var note = list.Notifies[i];
                GscVm.Scr_AddConstString(inst, note.NotetrackName);
                GscVm.Scr_NotifyNum(inst, note.EntNum, 0, note.NotifyName, 1);
                GscVm.Scr_RunCurrentThreads(inst);
            }
        }
        finally
        {
            // Managed exception safety: release queued SL refs even if a script
            // callback fails. ZM006a7f30 clears the global; it does not restore
            // an outer list when a notified script recursively updates a tree.
            list.Clear();
            pool.ServerNotifyList = null;
        }
    }

    // Actual ZM006a2590 wrapper, called AFTER new animation script execution.
    void G_DObjUpdateActorServerTimeIfLive(uint ent)
    {
        if (mem.U8(ent + GE.r_inuse) != 0 && (mem.U32(ent + GE.flags) & 0x2000) == 0)
            G_DObjUpdateActorServerTime(ent);
    }

    // Retail G_SetAnimTree (005ed110) / GScr_GetEntAnimTree (005ecb30) / GScr_UseAnimTree (005ed180) /
    // GScr_SetAnimInternal (005ecd80) / GScr_ClearAnim (005ecbd0) / BG_ScriptMoverAnim_SetupServerEntity (0040c0e0).
    readonly Dictionary<uint, T6XAnimTree> serverEntityAnimTrees = [];

    void G_SetAnimTree(uint ent, T6XAnims? anims)
    {
        if (anims == null)
        {
            if (!serverEntityAnimTrees.Remove(ent)) return;
            G_DObjUpdate(ent);
            return;
        }
        if (serverEntityAnimTrees.TryGetValue(ent, out var existing) && ReferenceEquals(existing.Anims, anims))
            return;
        serverEntityAnimTrees[ent] = new T6XAnimTree(anims, ActorAnimationPool);
        G_DObjUpdate(ent);
    }

    void G_FreeEntityAnimTree(uint ent) => serverEntityAnimTrees.Remove(ent);

    T6XAnimTree? GScr_GetEntAnimTree(uint ent)
    {
        if (serverEntityAnimTrees.TryGetValue(ent, out var tree))
            return tree;
        uint actor = mem.U32(ent + GL.gentity_t.actor);
        if (actor != 0 && activeActorOwners.TryGetValue(actor, out var owner))
            return owner.Tree;
        ushort eType = mem.U16(ent + GE.s_eType);
        ushort classnameId = mem.U16(ent + GE.classname);
        string classname = classnameId != 0 ? S(sl.SL_ConvertToString(classnameId)) : "";
        float ox = mem.F32(ent + GE.r_currentOrigin);
        float oy = mem.F32(ent + GE.r_currentOrigin + 4);
        float oz = mem.F32(ent + GE.r_currentOrigin + 8);
        GscVm.Scr_Error(inst, $"entity of type '{eType}', classname '{classname}', origin ({ox}, {oy}, {oz}) does not have an animation tree", false);
        return null;
    }

    void GScr_UseAnimTree(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        uint index = GscVm.Scr_GetAnimTreeIndex(inst, 0, 1, zombieScriptAnims_.ContainsKey);
        G_SetAnimTree(ent, ZombieScriptAnims(index));
    }

    void BG_ScriptMoverAnim_SetupServerEntity(uint ent, T6XAnimTree tree, uint anim)
    {
        if ((env_.SessionModeState() & 0x10) == 0) return;
        ushort eType = mem.U16(ent + GE.s_eType);
        if (eType is not (6 or 0xe)) return;
        int idx = zombieScriptModelAnimTrees.FindIndex(candidate => ReferenceEquals(candidate, tree.Anims));
        if (idx < 0)
            throw Com_Error(1, $"Unrecognized animtree '{tree.Anims.Name}'. You may need to call ScriptModelsUseAnimTree()");
        byte treeId = unchecked((byte)(idx + 1));
        short animId = unchecked((short)(anim & 0xffff));
        uint un2 = ent + (uint)(GL.gentity_t.s + GL.entityState_s.un2);
        if (eType == 6)
        {
            mem.U8(un2 + 1) = treeId;
            mem.I16(un2 + 2) = animId;
        }
        else
        {
            mem.U8(un2 + 3) = treeId;
            mem.I16(un2 + 4) = animId;
        }
    }

    float GScr_GetOptionalFloat(uint index, float defaultValue) =>
        GscVm.Scr_GetType(inst, index) == VarType.VAR_UNDEFINED ? defaultValue : (float)GscVm.Scr_GetFloat(inst, index);

    void GScr_SetAnim(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        var tree = GScr_GetEntAnimTree(ent);
        if (tree == null) return;
        float rate = 1f, goalTime = 0.2f, goalWeight = 1f;
        uint anim = 0;
        uint paramCount = GscVm.Scr_GetNumParam(inst);
        if (paramCount >= 4)
        {
            rate = GScr_GetOptionalFloat(3, rate);
            if (rate < 0f) GscVm.Scr_ParamError(inst, 3, "must set nonnegative rate");
        }
        if (paramCount >= 3)
        {
            goalTime = GScr_GetOptionalFloat(2, goalTime);
            if (goalTime < 0f) GscVm.Scr_ParamError(inst, 2, "must set nonnegative goal time");
        }
        if (paramCount >= 2)
        {
            goalWeight = GScr_GetOptionalFloat(1, goalWeight);
            if (goalWeight < 0f || goalWeight > 1f) GscVm.Scr_ParamError(inst, 1, "must set nonnegative weight");
        }
        if (paramCount >= 1)
            anim = GscVm.Scr_GetAnim(inst, 0);
        BG_ScriptMoverAnim_SetupServerEntity(ent, tree, anim);
        var dobj = Com_GetServerDObj(mem.I32(ent + GE.s_number));
        if (dobj == null)
        {
            GscVm.Scr_Error(inst, "No model exists.", false);
            return;
        }
        uint animIndex = anim & 0xffff;
        if (animIndex < tree.Anims.Size)
        {
            var obj = ActorXAnimDObj(dobj, tree);
            tree.XAnimSetCompleteGoalWeight(obj, animIndex, goalWeight, goalTime, rate, 0, goalWeight > 0f ? 2u : 0u, false, 0);
        }
    }

    void GScr_ClearAnim(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        var tree = GScr_GetEntAnimTree(ent);
        if (tree == null) return;
        uint anim = GscVm.Scr_GetAnim(inst, 0) & 0xffff;
        float blendTime = (float)GscVm.Scr_GetFloat(inst, 1);
        if (anim < tree.Anims.Size)
            tree.XAnimClearTreeGoalWeights(anim, blendTime);
    }

    // ===== retail 005ec950 (t6mp 00858fa0): getmoverent() =====
    void GScr_GetMoverEnt(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        uint client = mem.U32(ent + GE.client);
        if (client == 0)
        {
            GscVm.Scr_Error(inst, "GetMoverEnt can only be called on a player.", false);
            return;
        }
        int moverNum = mem.I32(client + GL.playerState_s.moverEntityNum);
        if (moverNum < 0x3ff)
        {
            uint moverEnt = T6GameMemory.Ent(moverNum);
            if (mem.U8(moverEnt + GE.r_inuse) == 0)
            {
                GscVm.Scr_AddUndefined(inst);
                return;
            }
            Scr_AddEntity(moverEnt);
        }
    }
}
