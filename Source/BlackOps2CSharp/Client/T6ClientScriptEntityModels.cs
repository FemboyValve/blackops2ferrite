using System.Buffers.Binary;
using System.Text;
using T6.Content.Gsc;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

// The model of a client script mover: CScrCmd_SetModel (t6mp 007c2ab0, body 00482db0) and the DObj
// CG_ScriptMover_GetDObj (00434550) keeps for it through CG_PreProcess_GetDObj (0043aaa0). The DObj itself is the
// received model scene's (T6ClientModelScene): a client script mover with a DObj is published beside the packet
// script movers (T6ClientScriptWorld.ModelScene.cs), posed where the mover update left it.
internal sealed partial class T6ClientScriptWorld
{
    internal sealed partial class ClientCent(CGameEntityRevision revision)
    {
        // Whether clientObjMap holds a DObj for the entity: what the last CG_ScriptMover_GetDObj call left. An input of
        // the received cgame model pass (it publishes the client script movers that have one).
        internal bool HasDObj
        {
            get => hasDObj;
            set { if (hasDObj == value) return; hasDObj = value; revision.Bump(); }
        }
        bool hasDObj;

        /// <summary>The model list Com_ClientDObjCreate was given (SwitchZombieBoxWeapon), kept while CG_PreProcess_GetDObj
        /// finds the same base model; null for a DObj of the selected model alone. The received cgame model pass compares
        /// it by identity.</summary>
        internal T6ClientModelScene.Model[]? ComposedModels
        {
            get => composedModels;
            set { if (ReferenceEquals(composedModels, value)) return; composedModels = value; revision.Bump(); }
        }
        T6ClientModelScene.Model[]? composedModels;
    }

    // ===== CScrCmd_SetModel (t6mp 007c2ab0, body 00482db0) =====
    // On cg_entities[entnum] directly (no class test, no predicted entity). Only a script mover takes a model; ""
    // clears the index without touching the DObj, "*N" is a brush model index, anything else must be a registered
    // game model. Both errors are terminal.
    internal void SetModel(GscInstance instance, scr_entref_t reference)
    {
        RequireGameplayPhase();
        if (reference.client != 0) throw new GscTrapException(0x007c2ab0, "setmodel has no local-client owner.");
        var entity = RequireEntity(reference.entnum);
        if (BinaryPrimitives.ReadUInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.eType)) != 6)
        {
            GscVm.Scr_Error(instance, "SetModel can only be called on a script mover\n", true);
            return;
        }
        string name = Encoding.Latin1.GetString(instance.sl.SL_ConvertToString(GscVm.Scr_GetConstString(instance, 0))).TrimEnd('\0');
        var cent = FindClientCent(reference.entnum);
        if (name.Length == 0)
        {
            BinaryPrimitives.WriteInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.index), 0);
            entity.Touch();
            return;
        }
        if (name[0] == '*')
        {
            int brush = CRuntime.Atoi(Encoding.Latin1.GetBytes(name[1..]));
            BinaryPrimitives.WriteInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.index), unchecked((short)brush));
            entity.Touch();
            if (cent != null) UpdateClientEntityDObj(reference.entnum, entity, cent);
            return;
        }
        int index = ClientModelIndex(name);
        if (index < 0)
        {
            GscVm.Scr_Error(instance, $"model '{name}' not precached\n", true);
            return;
        }
        if (cent != null) cent.Flags |= 2;
        BinaryPrimitives.WriteInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.index), (short)index);
        entity.Touch();
        if (cent != null) UpdateClientEntityDObj(reference.entnum, entity, cent);
    }

    // ===== t6zm 007cf160 CScr_UseWeaponModel (canonical t6mp 007cf8d0, bytes 1.0): <ent> useweaponmodel(weapon [, model]) =====
    // On cg_entities[entnum]: a non script mover is the terminal "SetModel can only be called on a script mover\n" (it does
    // not return). The weapon (BG_GetWeaponForFullName) must be known, else the nonterminal "useweaponmodel called with
    // unknown weapon name %s\n". The model is the second parameter or the variant's worldModel[0] name. The render
    // options come from Scr_GetInt(SERVER, 2) when the SERVER instance has more than two parameters (the original reads
    // instance 0, not the client's). An empty model only clears the index; "*N" is a brush index; anything else must be
    // a registered model (terminal "model '%s' not precached\n") and sets cent flag 2. Then renderOptions, the weapon
    // and partBits are set, the DObj is made again and the weapon's hide tags hide their bones (useweaponhidetags' tail).
    internal void UseWeaponModel(GscInstance instance, scr_entref_t reference)
    {
        RequireGameplayPhase();
        if (reference.client != 0) throw new GscTrapException(0x007cf160, "useweaponmodel has no local-client owner.");
        var entity = RequireEntity(reference.entnum);
        if (BinaryPrimitives.ReadUInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.eType)) != 6)
        {
            GscVm.Scr_Error(instance, "SetModel can only be called on a script mover\n", true);
            return;
        }
        string weaponName = Encoding.Latin1.GetString(GscVm.Scr_GetString(instance, 0));
        uint weapon = game.G_GetWeaponForFullName(weaponName);
        if ((byte)weapon == 0)
        {
            GscVm.Scr_Error(instance, $"useweaponmodel called with unknown weapon name {weaponName}\n", false);
            return;
        }
        string model = GscVm.Scr_GetNumParam(instance) < 2 ? game.WorldModelName(weapon, 0) ??
                throw new GscTrapException(0x007cf1c1, "useweaponmodel: the weapon has no worldModel[0] (the original dereferences NULL)")
            : Encoding.Latin1.GetString(GscVm.Scr_GetString(instance, 1));
        int renderOptions = GscVm.Scr_GetNumParam(game.ServerInstance) > 2 ? GscVm.Scr_GetInt(game.ServerInstance, 2) : 0;
        var cent = FindClientCent(reference.entnum);
        if (model.Length == 0)
        {
            BinaryPrimitives.WriteInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.index), 0);
            entity.Touch();
            return;
        }
        if (model[0] == '*')
            BinaryPrimitives.WriteInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.index),
                unchecked((short)CRuntime.Atoi(Encoding.Latin1.GetBytes(model[1..]))));
        else
        {
            int index = ClientModelIndex(model);
            if (index < 0)
            {
                GscVm.Scr_Error(instance, $"model '{model}' not precached\n", true);
                return;
            }
            if (cent != null) cent.Flags |= 2;
            BinaryPrimitives.WriteInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.index), unchecked((short)index));
        }
        BinaryPrimitives.WriteInt32LittleEndian(entity.Image.AsSpan(GL.entityState_s.renderOptions), renderOptions);
        BinaryPrimitives.WriteUInt32LittleEndian(entity.Image.AsSpan(GL.entityState_s.weapon), weapon);
        entity.Touch();
        ApplyWeaponHideTags(reference.entnum, entity, cent, weapon, rebuildDObj: true);
    }

    // ===== t6zm 007cea10 CScr_UseWeaponHideTags (canonical t6mp 007cf180, bytes 1.0): <ent> useweaponhidetags(weapon) =====
    internal void UseWeaponHideTags(GscInstance instance, scr_entref_t reference)
    {
        RequireGameplayPhase();
        if (reference.client != 0) throw new GscTrapException(0x007cea10, "useweaponhidetags has no local-client owner.");
        string weaponName = Encoding.Latin1.GetString(GscVm.Scr_GetString(instance, 0));
        uint weapon = game.G_GetWeaponForFullName(weaponName);
        if ((byte)weapon == 0)
        {
            GscVm.Scr_Error(instance, $"useweaponhidetags called with unknown weapon name {weaponName}\n", false);
            return;
        }
        ApplyWeaponHideTags(reference.entnum, RequireEntity(reference.entnum), FindClientCent(reference.entnum), weapon, rebuildDObj: false);
    }

    // The shared tail: partBits (entityState +164, five words) cleared; CG_PreProcess_GetDObj (after CG_SafeDObjFree for
    // useweaponmodel); with a DObj, each of BG_GetHideTags(weapon)'s tags (at most 32, stopping at the first empty one)
    // whose DObjGetBoneIndex finds a bone sets that bone's bit (0x80000000 >> (bone & 31) in word bone >> 5).
    // DObjSetHidePartBits and FX_MarkEntUpdateHidePartBits belong to the DObj and FX mark owners, which take the bits
    // from the entity's partBits.
    void ApplyWeaponHideTags(int number, Entity entity, ClientCent? cent, uint weapon, bool rebuildDObj)
    {
        entity.Image.AsSpan(GL.entityState_s.partBits, 20).Clear();
        entity.Touch();
        if (cent == null)
            throw new GscTrapException(0x007cea6f, $"Weapon model of entity {number}: the DObj owner of a packet entity is not ported for this method.");
        if (rebuildDObj) { cent.HasDObj = false; cent.ComposedModels = null; }
        UpdateClientEntityDObj(number, entity, cent);
        if (!cent.HasDObj) return;
        var memory = game.Database.Memory;
        uint model = ReceivedModel(SelectedClientEntityModel(number, entity.Image));
        int bones = memory.U8(model + L.XModel.numBones);
        uint names = memory.U32(model + L.XModel.field5_0x8);
        Span<uint> bits = stackalloc uint[5];
        foreach (ushort tag in game.WeaponHideTags(weapon))
        {
            string tagName = game.Database.ScriptString(tag);
            for (int bone = 0; bone < bones; ++bone)
            {
                ushort name = memory.U16(names + (uint)bone * 2);
                if (name == 0 || !string.Equals(game.Database.ScriptString(name), tagName, StringComparison.Ordinal)) continue;
                if (bone >= 160) throw new GscTrapException(0x007cea9f, "Weapon hide tag bone exceeds the five partBits words.");
                bits[bone >> 5] |= 0x80000000u >> (bone & 31);
                break;
            }
        }
        for (int word = 0; word < 5; ++word)
            BinaryPrimitives.WriteUInt32LittleEndian(entity.Image.AsSpan(GL.entityState_s.partBits + word * 4), bits[word]);
        entity.Touch();
    }

    // ===== CG_ScriptMover_GetDObj (00434550) for a client entity =====
    // The model is gameModels[index], or (without bit 4 of the second flag word) the one
    // CG_WhatModelShouldLocalPlayerSee (0043b930) picks between it and enemyModel; CG_PreProcess_GetDObj keeps a DObj
    // exactly when that model exists. A destructible client entity takes its definition's model (not mounted).
    void UpdateClientEntityDObj(int number, Entity entity, ClientCent cent)
    {
        if ((BinaryPrimitives.ReadUInt32LittleEndian(entity.Image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags)) & 0x20000) != 0 &&
            cent.DestructibleDef != 0)
        {
            cent.HasDObj = cent.DestructibleModel != 0;
            cent.ComposedModels = cent.DestructibleModel != 0 ? [new T6ClientModelScene.Model(cent.DestructibleModel)] : null;
            return;
        }
        int model = SelectedClientEntityModel(number, entity.Image);
        if (model == -1)
        {
            // CG_GetModelIndex's miss, stored by CG_ParseEntityFields: gameModels[-1] is the int in front of the array,
            // cgs.redCrosshairs. 0 reads as no model; 1 is a pointer retail would follow.
            // (cgs is static storage: zero until the cgame fills it.)
            int word = engine.cgsArray?.redCrosshairs ?? 0;
            if (word != 0)
                throw new GscTrapException(0x00434550, $"Client entity {number} names an unregistered model: retail uses cgs.redCrosshairs ({word}) as its XModel pointer.");
            cent.HasDObj = false;
            cent.ComposedModels = null;
            return;
        }
        if ((uint)model >= 0x200)
            throw new GscTrapException(0x00434550, $"Client entity {number} has model index {model} (retail reads outside cgs.gameModels).");
        // CG_PreProcess_GetDObj: a composed DObj (SwitchZombieBoxWeapon, T6ClientZBarriers.cs) is kept while its base model
        // is this one.
        PreProcessClientEntityDObj(number, entity, cent, model);
    }

    int SelectedClientEntityModel(int number, byte[] image)
    {
        if ((BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags)) & 0x20000) != 0)
            throw new GscTrapException(0x00434550, "A destructible client entity needs the destructible presentation (cent->destructible->ddef->model).");
        int index = BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.index));
        if ((RequireCGameModelState(number).Flags1 & 4) != 0) return index;
        int enemy = BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(GL.entityState_s.enemyModel));
        int faction = BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.faction));
        var (viewer, team) = CGameModelViewer();
        return SelectModel(index, enemy, faction & 15, faction >> 4, viewer, team);
    }

    // CG_ScriptMover (00435b80), the DObj half, each frame after the pose: a hidden mover (eFlags 0x20) keeps what it
    // has; a brush mover (solid 0xffffff) is drawn as a brush model and asks for no DObj; any other one runs
    // CG_ScriptMover_GetDObj.
    void RefreshClientScriptMoverDObj(int number, Entity entity, ClientCent cent)
    {
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(entity.Image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags));
        uint flags2 = BinaryPrimitives.ReadUInt32LittleEndian(entity.Image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags2));
        if ((flags & 0x20) != 0 || (DemoPlaying && (flags2 & 0x20000) != 0)) return;
        if (BinaryPrimitives.ReadInt32LittleEndian(entity.Image.AsSpan(GL.entityState_s.solid)) == 0xffffff) return;
        UpdateClientEntityDObj(number, entity, cent);
    }

    // The client script movers the model scene draws: in use, a script mover that is not a brush model, with a DObj.
    internal IEnumerable<KeyValuePair<int, Entity>> ClientModelEntities()
    {
        for (int slot = FakeEntities.NextInUse(0); slot >= 0; slot = FakeEntities.NextInUse(slot + 1))
        {
            int number = slot + T6ClientFakeEntities.FirstEntity;
            if (!clientCents.TryGetValue(slot, out var cent) || !cent.HasDObj || FakeEntities.FindEntity(number) is not { } entity) continue;
            if (BinaryPrimitives.ReadUInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.eType)) != 6 ||
                BinaryPrimitives.ReadInt32LittleEndian(entity.Image.AsSpan(GL.entityState_s.solid)) == 0xffffff) continue;
            yield return new(number, entity);
        }
    }

    // The XModels of a client script entity's DObj (DObj.models), null without one: the one model
    // CG_ScriptMover_GetDObj creates it from, or the model list Com_ClientDObjCreate was given (ComposedModels).
    internal uint[]? ClientScriptEntityModels(int number) =>
        FakeEntities.FindEntity(number) is { } entity && FindClientCent(number) is { HasDObj: true } cent
            ? cent.ComposedModels?.Select(model => model.Header).ToArray() ?? [ReceivedModel(SelectedClientEntityModel(number, entity.Image))] : null;

    // The entity whose DObj the received model scene owns: a packet entity or a client script entity.
    internal Entity? FindCGameModelEntity(int number) => FindPacketEntity(number) ?? FakeEntities.FindEntity(number);
}

internal static class T6ClientScriptEntityModelBuiltins
{
    internal static void Register()
    {
        GscNatives.Register(0x007c2ab0, (GscBuiltinMethod)((instance, reference) =>
            T6ClientEntityQueryBuiltins.World(instance, 0x007c2ab0).SetModel(instance, reference)));
        GscNatives.Register(0x007cf8d0, (GscBuiltinMethod)((instance, reference) =>
            T6ClientEntityQueryBuiltins.World(instance, 0x007cf160).UseWeaponModel(instance, reference)));
        GscNatives.Register(0x007cf180, (GscBuiltinMethod)((instance, reference) =>
            T6ClientEntityQueryBuiltins.World(instance, 0x007cea10).UseWeaponHideTags(instance, reference)));
    }
}
