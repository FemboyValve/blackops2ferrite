using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// ScriptEnt_SetModel (the setmodel() method) and G_DObjUpdate, the entity's model change: the model index (configstring
// 0x437+), the entity state's model index for the clients, and the server DObj composed of the entity's model and its
// attached models (gentity_t.attachModelNames / attachTagNames / attachIgnoreCollision, 19 slots, GServerDObj.cs).
// The attach family of script methods (attach, detach, detachall, getattach*, hidepart, showpart, showallparts) is here
// too. A vehicle's attachment tables still trap: vehicles are not ported.
// ============================================================================

internal sealed partial class T6ServerGame
{
    void RegisterEntityModel()
    {
        Method(0x0084ee80, (g, e) => g.ScriptEnt_UseWeaponHideTags(e));
        Method(0x0085aff0, (g, e) => g.ScriptEnt_UseWeaponModel(e));
        Method(0x0084a640, (g, entref) => g.ScriptEnt_SetModel(entref));
        Method(0x00844e80, (g, e) => g.ScrCmd_Attach(e));
        Method(0x00844f70, (g, e) => g.ScrCmd_Detach(e));
        Method(0x00845050, (g, e) => g.ScrCmd_GetAttachSize(e));
        Method(0x008450b0, (g, e) => g.ScrCmd_GetAttachSlot(e, AttachSlotQuery.ModelName));
        Method(0x00845130, (g, e) => g.ScrCmd_GetAttachSlot(e, AttachSlotQuery.TagName));
        Method(0x008451b0, (g, e) => g.ScrCmd_GetAttachSlot(e, AttachSlotQuery.IgnoreCollision));
        Method(0x00842460, (g, e) => g.ScrCmd_HideShowPart(e, hide: true));
        Method(0x008425d0, (g, e) => g.ScrCmd_HideShowPart(e, hide: false));
        Method(0x00842740, (g, e) => g.ScrCmd_ShowAllParts(e));
    }

    // ===== t6mp 0084a640: ScriptEnt_SetModel(name) -> 006051b0 =====
    // G_SetModel, G_DObjUpdate, then (script mover / vehicle-like eTypes 6 and 0xd) the DObj's contents and bounds (none
    // without a DObj), and the entity is relinked.
    void ScriptEnt_SetModel(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);                                                      // 0057df30
        G_SetModel(ent, ParamString(0));                                                        // 006051bb 004a8b40
        G_DObjUpdate(ent);                                                                      // 006051c1 004bd5e0
        if (mem.U32(ent + GE.client) != 0)
            UpdatePlayerModel(ent);
        ushort eType = mem.U16(ent + GE.s_eType);
        if (eType == 6 || eType == 0xd)
        {
            // 006051e0 459e30 (t6zm 006d7f60 0053fab0): with a server DObj the contents gain DObjGetContents (006ab680) and the
            // bounds are DObjCalcBounds (00687930, t6zm 004f1ff0); without one they are left as they are.
            G_AddDObjContentsAndBounds(ent);
        }
        SV_LinkEntity(ent);                                                                     // 00605213 004090a0
    }

    // ===== t6mp 004bd5e0 (server 00600f60): G_DObjUpdate(ent) =====
    internal void G_DObjUpdate(uint ent)
    {
        if (mem.U32(ent + GE.client) != 0)
            return;                                                                             // 004bd5ee: a client's DObj is the player model's
        Com_SafeServerDObjFree(mem.I32(ent + GE.s_number));                                     // 004bd5ff 0052dcb0
        ushort model = mem.U16(ent + GE.model);
        if (model == 0)
        {
            if (mem.U32(ent + (uint)GL.gentity_t.vehicle) != 0)
                G_UpdateVehicleTags(ent);                                                       // 004bd61b 005129d0 (GVehicleSpawn.cs)
            RelinkTagChildren(ent);                                                             // 004bd626 0046ea70
            return;
        }
        ushort eType = mem.U16(ent + GE.s_eType);
        if (eType is 0 or 6 or 0xd or 0xb or 0x10 or 0x12)
            mem.U16(ent + (uint)(GL.gentity_t.s + GL.entityState_s.index)) = model;            // 004bd6ae
        else if (eType is 0xe or 0xc)
            mem.U32(ent + 0xa0) = model;                                                        // 004bd6a6
        SyncScriptMoverAttachments(ent);                                                        // 004bd6b6 005e6520
        G_UpdateVehicleAttachedModels(ent);                                                     // 004bd6bc 006f81e0 (GVehicleSpawn.cs)
        if (cached_models[model] == 0)
            throw Trap(0x004721c0, $"G_DObjUpdate: model index {model} has no XModel header (retail would dereference NULL)");
        // 004bd654..004bd70d: the DObjModel_s list. The entity's model first (no bone name, collision on), then the attached
        // models up to the first empty slot, each with its tag name and its bit of attachIgnoreCollision.
        List<uint> models = [cached_models[model]];
        List<ushort> boneNames = [0];
        List<bool> ignoreCollision = [false];
        uint ignoreBits = mem.U32(ent + (uint)GL.gentity_t.attachIgnoreCollision);
        for (int i = 0; i < 19; ++i)
        {
            ushort attached = mem.U16(ent + (uint)(GL.gentity_t.attachModelNames + i * 2));
            if (attached == 0)
                break;                                                                          // 004bd6d6
            if (cached_models[attached] == 0)
                throw Trap(0x004bd6d8, $"G_DObjUpdate: attached model index {attached} has no XModel header (retail would dereference NULL)");
            models.Add(cached_models[attached]);
            boneNames.Add(mem.U16(ent + (uint)(GL.gentity_t.attachTagNames + i * 2)));          // 004bd6f3
            ignoreCollision.Add((ignoreBits & (1u << i)) != 0);                                 // 004bd6e9 / 004bd6fc
        }
        if (mem.U32(ent + (uint)GL.gentity_t.vehicle) != 0)
            G_AddVehicleDObjModels(ent, models, boneNames, ignoreCollision);                    // 004bd71c 006d08a0 (GVehicleSpawn.cs)
        uint[] list = models.ToArray();
        Destructible_ModelUpdate(ent, list);                                                    // 004bd7bf 005d0fe0 (GDestructible.cs): models[0] is the def's
        // 004bd7c4 004721c0: the DObj of the model list; 004bd7e2 00460ad0: its hidden parts are the entity state's partBits.
        int number = mem.I32(ent + GE.s_number);
        Com_ServerDObjCreate(number, list, boneNames.ToArray(), ignoreCollision.ToArray());
        BindActorDObjAnimationTree(ent, Com_GetServerDObj(number)!);
        DObjSetHidePartBits(Com_GetServerDObj(number)!, EntityPartBits(ent));
        if (mem.U32(ent + (uint)GL.gentity_t.vehicle) != 0)
        {
            G_UpdateVehicleTags(ent);                                                           // 004bd7f6 005129d0
            if (mem.U32(ent + (uint)GL.gentity_t.vehicle) != 0)
                G_UpdateVehicleTags(ent);                                                       // 004bd808 (retail calls it twice)
        }
        RelinkTagChildren(ent);                                                                 // 004bd813 0046ea70
    }

    /// <summary>entityState_s.partBits (five words at the entity + 0xa4).</summary>
    uint[] EntityPartBits(uint ent)
    {
        var bits = new uint[5];
        for (uint i = 0; i < 5; ++i)
            bits[i] = mem.U32(ent + (uint)(GL.gentity_t.s + GL.entityState_s.partBits) + i * 4);
        return bits;
    }

    // ===== t6mp 005e6520: the script mover's attachment model table (server G_UpdateScriptMoverAttachedModels 00600e70) =====
    // Only for a script mover (eType 6). Its first four attachment slots go to the entity state: the model index word at
    // +0x5c, and the byte at +0x54 is the tag's index (G_TagIndex inlined: configstrings 0xa41.., 0 for no / an empty name).
    void SyncScriptMoverAttachments(uint ent)
    {
        if (mem.U16(ent + GE.s_eType) != 6)
            return;                                                                             // 005e6525
        for (int i = 0; i < 4; ++i)
        {
            ushort attached = mem.U16(ent + (uint)(GL.gentity_t.attachModelNames + i * 2));
            mem.U16(ent + 0x5c + (uint)(i * 2)) = attached;                                     // 005e6557
            mem.U8(ent + 0x54 + (uint)i) = 0;                                                   // 005e655b
            if (attached == 0)
                continue;
            ushort tag = mem.U16(ent + (uint)(GL.gentity_t.attachTagNames + i * 2));
            string name = tag == 0 ? "" : S(sl.SL_ConvertToString(tag));                        // 005e656e 004be5b0
            mem.U8(ent + 0x54 + (uint)i) = (byte)G_TagIndex(name);                              // 005e6581..005e65e9
        }
    }

    // ===== t6mp 00485760: G_EntAttach(ent, modelName, tagName, ignoreCollision) (server 006015c0) =====
    // The first empty slot of the 19 takes the model's index (G_ModelIndex 0051e6b0; 0: nothing attached) and the tag name;
    // the slot's bit of attachIgnoreCollision is set when asked (never cleared here); G_DObjUpdate. No free slot: 0.
    internal bool G_EntAttach(uint ent, string modelName, uint tagName, bool ignoreCollision)
    {
        for (int i = 0; i < 19; ++i)
        {
            if (mem.U16(ent + (uint)(GL.gentity_t.attachModelNames + i * 2)) != 0)
                continue;
            int model = G_ModelIndex(modelName);                                                // 00485789
            if (model == 0)
                return false;
            mem.U16(ent + (uint)(GL.gentity_t.attachModelNames + i * 2)) = (ushort)model;       // 004857a2
            sl.Scr_SetString(ref mem.U16(ent + (uint)(GL.gentity_t.attachTagNames + i * 2)), tagName);   // 004857aa 0045c740
            if (ignoreCollision)
                mem.U32(ent + (uint)GL.gentity_t.attachIgnoreCollision) |= 1u << i;             // 004857c2
            G_DObjUpdate(ent);                                                                  // 004857c9
            return true;
        }
        return false;
    }

    // ===== t6mp 006a34d0: G_EntDetachAll(ent) (server 00601760; G_DObjUpdate is inlined in t6mp) =====
    // The detachall() method (00845010, registered in GPlayerLink.cs).
    internal void G_EntDetachAll(uint ent)
    {
        for (int i = 0; i < 19; ++i)
        {
            mem.U16(ent + (uint)(GL.gentity_t.attachModelNames + i * 2)) = 0;                   // 006a34f4
            sl.Scr_SetString(ref mem.U16(ent + (uint)(GL.gentity_t.attachTagNames + i * 2)), 0);   // 006a34f8 0045c740
        }
        mem.U32(ent + (uint)GL.gentity_t.attachIgnoreCollision) = 0;                            // 006a3506
        G_DObjUpdate(ent);                                                                      // 006a350c..006a3726
    }

    // ===== t6mp 00844e80: attach(modelname [, tagname [, ignoreCollision]]) =====
    // No tag is scr_const._ (the empty string: the model is melded). A model already attached to that tag is detached first
    // and reported ("model '%s' already attached to tag '%s'"); a model that cannot be attached (no free slot, no such
    // model) is "failed to attach model '%s' to tag '%s'".
    void ScrCmd_Attach(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        string modelName = ParamString(0);                                                      // 00844eb7 0054e990
        uint tagName = GscVm.Scr_GetNumParam(inst) >= 2 ? GscVm.Scr_GetConstLowercaseString(inst, 1) : EmptyScrConst;   // 00844ed1 005224b0 / 00844edd
        int ignoreCollision = GscVm.Scr_GetNumParam(inst) >= 3 ? GscVm.Scr_GetInt(inst, 2) : 0;                         // 00844ef7 004e5920
        if (G_EntDetach(ent, modelName, tagName))                                               // 00844f08 00536800
            GscVm.Scr_Error(inst, $"model '{modelName}' already attached to tag '{S(sl.SL_ConvertToString(tagName))}'", false);   // 00844f2e 005bf5e0
        if (!G_EntAttach(ent, modelName, tagName, ignoreCollision != 0))                        // 00844f3a 00485760
            GscVm.Scr_Error(inst, $"failed to attach model '{modelName}' to tag '{S(sl.SL_ConvertToString(tagName))}'", false);   // 00844f5f
    }

    // ===== t6mp 00844f70: detach(modelname [, tagname]) =====
    void ScrCmd_Detach(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        string modelName = ParamString(0);                                                      // 00844fa6 0054e990
        uint tagName = GscVm.Scr_GetNumParam(inst) >= 2 ? GscVm.Scr_GetConstLowercaseString(inst, 1) : EmptyScrConst;   // 00844fc0 / 00844fcc
        if (!G_EntDetach(ent, modelName, tagName))                                              // 00844fd6 00536800
            GscVm.Scr_Error(inst, $"failed to detach model '{modelName}' from tag '{S(sl.SL_ConvertToString(tagName))}'", false);   // 00844ffb
    }

    // ===== t6mp 00845050: getattachsize(): the number of attached models (the slots before the first empty one) =====
    void ScrCmd_GetAttachSize(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        int count = 0;
        while (count < 19 && mem.U16(ent + (uint)(GL.gentity_t.attachModelNames + count * 2)) != 0)
            ++count;
        GscVm.Scr_AddInt(inst, count);                                                          // 00845099 00523b50
    }

    enum AttachSlotQuery { ModelName, TagName, IgnoreCollision }

    // ===== t6mp 008450b0 / 00845130 / 008451b0: getattachmodelname(i) / getattachtagname(i) / getattachignorecollision(i) =====
    // An index outside 0..18 or of an empty slot is the parameter error "bad index". The model name is the model's
    // configstring (006440c0: CS_MODELS + index), the tag name the slot's string, the flag the slot's bit.
    void ScrCmd_GetAttachSlot(scr_entref_t entref, AttachSlotQuery query)
    {
        uint ent = EntityOfEntref(entref);
        uint index = (uint)GscVm.Scr_GetInt(inst, 0);                                           // 004e5920
        if (index >= 19 || mem.U16(ent + (uint)GL.gentity_t.attachModelNames + index * 2) == 0)
        {
            GscVm.Scr_ParamError(inst, 0, "bad index");                                         // 00645aa0
            return;
        }
        switch (query)
        {
            case AttachSlotQuery.ModelName:
                GscVm.Scr_AddConstString(inst, sv_configstrings[0x436 + mem.U16(ent + (uint)GL.gentity_t.attachModelNames + index * 2)]);   // 00845119 006440c0, 00845121 0066b740
                break;
            case AttachSlotQuery.TagName:
                GscVm.Scr_AddConstString(inst, mem.U16(ent + (uint)GL.gentity_t.attachTagNames + index * 2));   // 0084519b 0066b740
                break;
            default:
                GscVm.Scr_AddInt(inst, (mem.U32(ent + (uint)GL.gentity_t.attachIgnoreCollision) & (1u << (int)index)) != 0 ? 1 : 0);   // 0084522a
                break;
        }
    }

    // ===== t6mp 00842460 / 008425d0: hidepart(tagname [, modelname]) / showpart(tagname [, modelname]) =====
    // The entity needs a server DObj ("entity has no model"). With one parameter the part is the first bone of that name in
    // the DObj (DObjGetBoneIndex 0050bd80); with two, the first in a model of that name (DObjGetModelBoneIndex 005f2e40).
    // The bone's bit of the entity state's partBits is set / cleared, and the DObj's hidden parts follow (00460ad0).
    void ScrCmd_HideShowPart(scr_entref_t entref, bool hide)
    {
        uint ent = EntityOfEntref(entref);
        T6ServerDObj? dobj = Com_GetServerDObj(mem.I32(ent + GE.s_number));                     // 00842498 00459e30
        if (dobj == null)
        {
            GscVm.Scr_Error(inst, "entity has no model", false);                                // 008424ad 005bf5e0
            return;
        }
        ushort tagName = (ushort)GscVm.Scr_GetConstLowercaseString(inst, 0);                    // 008424be 005224b0
        int bone;
        if (GscVm.Scr_GetNumParam(inst) == 1)
        {
            bone = DObjGetBoneIndex(dobj, tagName);                                             // 008424dd
            if (bone < 0)
                GscVm.Scr_Error(inst, $"cannot find part '{S(sl.SL_ConvertToString(tagName))}' in entity model", false);   // 00842501
        }
        else
        {
            string modelName = ParamString(1);                                                  // 00842510 0054e990
            bone = DObjGetModelBoneIndex(dobj, modelName, tagName);                             // 0084251f
            if (bone < 0)
                GscVm.Scr_Error(inst, $"cannot find part '{S(sl.SL_ConvertToString(tagName))}' in entity model '{modelName}'", false);   // 00842547
        }
        if (bone < 0)
            return;
        uint[] bits = EntityPartBits(ent);                                                      // 00842555..00842588
        uint bit = 0x80000000u >> (bone & 0x1f);
        if (hide)
            bits[bone >> 5] |= bit;                                                             // 0084258e
        else
            bits[bone >> 5] &= ~bit;                                                            // 00842700
        DObjSetHidePartBits(dobj, bits);                                                        // 00842596 00460ad0
        for (uint i = 0; i < 5; ++i)
            mem.U32(ent + (uint)(GL.gentity_t.s + GL.entityState_s.partBits) + i * 4) = bits[i];   // 008425a5..008425bf
    }

    // ===== t6mp 00842740: showallparts() =====
    // The DObj's hidden parts are cleared. The entity state's partBits are NOT touched (retail writes only the DObj).
    void ScrCmd_ShowAllParts(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        T6ServerDObj? dobj = Com_GetServerDObj(mem.I32(ent + GE.s_number));                     // 00842775 00459e30
        if (dobj == null)
        {
            GscVm.Scr_Error(inst, "entity has no model", false);                                // 0084278a
            return;
        }
        DObjSetHidePartBits(dobj, [0, 0, 0, 0, 0]);                                             // 008427b0 00460ad0
    }

    // ===== t6mp 0046ea70: the entities linked to this one by tag (gentity_t.tagChildren) follow its model change =====
    void RelinkTagChildren(uint ent)
    {
        RelinkTagChildrenCore(ent);
    }

    // ===== t6mp 0045c860: the "angles" entity field's setter =====
    // Unless the entity's angle trajectory is of type 0xa, the script vector is the entity's angles (G_SetAngle).
    void EntField_Angles(uint ent, int offset)
    {
        if (mem.U8(ent + GE.s_apos + (uint)GL.trajectory_t.trType) == 0xa)
            return;
        Span<float> v = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, v);                                                        // 0045c877 006be970
        G_SetAngle(ent, v.ToArray());                                                           // 0045c882 00429a30
    }
}
