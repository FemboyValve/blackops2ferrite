using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("entity-tag")]
    static void CheckEntityTagQueries(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var g = rig.Game;
        g.G_SetupWeaponDef();
        uint ent = g.G_Spawn();
        var entArg = new T6HudRig.EntityArg(T6GameMemory.EntNum(ent));
        rig.CheckResult(rig.CallMethod(0x006ef6e0, entArg, "tag_origin"),
            "error:entity has no model defined (classname 'noclass')", "gettagorigin reports source missing-model error");
        uint frag = g.G_GetWeaponForFullName("frag_grenade_mp");
        uint model = g.WeaponDefs.Def(frag).projectileModel;
        string modelName = g.ZoneString(g.Database.Memory.U32(model));
        g.G_SetModel(ent, modelName);
        g.G_DObjUpdate(ent);
        g.G_SetOrigin(ent, [100, 200, 300]);
        g.G_SetAngle(ent, [0, 90, 0]);
        var bone = g.PoseSampler.Model(model).Bones[0];
        string result = rig.CallMethod(0x006ef6e0, entArg, bone.Name.ToUpperInvariant()).ToString();
        rig.Check(result.StartsWith("vector:", StringComparison.Ordinal), "gettagorigin returns authored named-tag vector through script dispatch");
        uint cache = T6GameMemory.Level(GL.level_locals_t.cachedTagMat);
        rig.Check(Math.Abs(g.mem.F32(cache + 48) - (100 - bone.ModelTranslation.Y)) < .001f &&
            Math.Abs(g.mem.F32(cache + 52) - (200 + bone.ModelTranslation.X)) < .001f &&
            Math.Abs(g.mem.F32(cache + 56) - (300 + bone.ModelTranslation.Z)) < .001f,
            "cached authored tag origin includes world translation and rotated bone translation");
        rig.CheckEqual(S(g.sl.SL_ConvertToString(g.mem.U16(cache + 8))), bone.Name.ToLowerInvariant(), "tag cache owns the lowercase name");
        g.G_SetOrigin(ent, [110, 220, 330]);
        rig.CheckResult(rig.CallMethod(0x006ef6e0, entArg, bone.Name), result, "same-frame tag query retains source cached transform");
        ++g.level_time;
        rig.Check(rig.CallMethod(0x006ef6e0, entArg, bone.Name).ToString() != result &&
            Math.Abs(g.mem.F32(cache + 48) - (110 - bone.ModelTranslation.Y)) < .001f,
            "next-frame tag query updates its authored world transform");
        rig.Check(rig.CallMethod(0x004e6810, entArg, bone.Name).ToString().StartsWith("vector:", StringComparison.Ordinal),
            "gettagangles returns angles from the same authored cached matrix");
        rig.CheckResult(rig.CallMethod(0x006ef6e0, entArg, "missing_authored_tag"),
            $"error:tag 'missing_authored_tag' does not exist in model '{modelName}' (or any attached submodels)",
            "missing tag reports source error without a guessed fallback");
        g.ClearEntityTagCacheString();
        rig.CheckEqual(g.mem.U16(cache + 8), (ushort)0, "shutdown helper releases and clears independently owned cached tag string");
        g.G_FreeEntity(ent);
    }

    [HudSuite("entity-link")]
    static void CheckEntityLinkLifecycle(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var g = rig.Game;
        g.G_SetupWeaponDef();
        rig.ConnectPlayer(0, 1);
        uint parent = g.G_Spawn(), other = g.G_Spawn();
        g.G_SetOrigin(parent, [100, 200, 300]);
        g.G_SetAngle(parent, [0, 90, 0]);
        uint frag = g.G_GetWeaponForFullName("frag_grenade_mp");
        uint grenade = g.G_FireGrenade(T6GameMemory.Ent(0), [120, 230, 340], [0, 0, 0], frag, 0, false, 3000);
        // The grenade-fire script links a model/origin entity; ordinary missile entities
        // do not support the script enablelinkto method in retail.
        uint child = g.G_Spawn();
        g.G_SetOrigin(child, [120, 230, 340]);
        g.G_SetModel(child, g.ZoneString(g.Database.Memory.U32(g.WeaponDefs.Def(frag).projectileModel)));
        g.G_DObjUpdate(child);
        var childArg = new T6HudRig.EntityArg(T6GameMemory.EntNum(child));
        var parentArg = new T6HudRig.EntityArg(T6GameMemory.EntNum(parent));
        var otherArg = new T6HudRig.EntityArg(T6GameMemory.EntNum(other));
        rig.CheckResult(rig.CallMethod(0x008434c0, childArg), "none", "enablelinkto opts the projectile model entity into script linking");
        rig.CheckResult(rig.CallMethod(0x00443150, childArg, parentArg), "none", "grenade-fire script model linkto preserves world pose");
        uint record = g.mem.U32(child + GL.gentity_t.tagInfo);
        rig.CheckEqual(g.mem.U32(record), parent, "link owns its parent");
        rig.CheckEqual(g.mem.U32(parent + GL.gentity_t.tagChildren), child, "parent owns linked child list");
        g.G_GeneralLink(child);
        rig.Check(Math.Abs(g.mem.F32(child + GE.r_currentOrigin) - 120) < .001f &&
            Math.Abs(g.mem.F32(child + GE.r_currentOrigin + 4) - 230) < .001f &&
            Math.Abs(g.mem.F32(child + GE.r_currentOrigin + 8) - 340) < .001f,
            "link without offsets retains all world coordinates across rotated parent");
        g.G_SetOrigin(parent, [110, 220, 330]);
        g.G_GeneralLink(child);
        rig.Check(Math.Abs(g.mem.F32(child + GE.r_currentOrigin) - 130) < .001f &&
            Math.Abs(g.mem.F32(child + GE.r_currentOrigin + 4) - 250) < .001f &&
            Math.Abs(g.mem.F32(child + GE.r_currentOrigin + 8) - 370) < .001f,
            "linked model follows the translated parent");
        rig.CheckResult(rig.CallMethod(0x00443150, childArg, parentArg, "", new T6HudRig.VectorArg(10, 20, 30), new T6HudRig.VectorArg(0, 0, 0)),
            "none", "relink accepts explicit local origin and angles");
        g.G_GeneralLink(child);
        rig.Check(Math.Abs(g.mem.F32(child + GE.r_currentOrigin) - 90) < .001f &&
            Math.Abs(g.mem.F32(child + GE.r_currentOrigin + 4) - 230) < .001f &&
            Math.Abs(g.mem.F32(child + GE.r_currentOrigin + 8) - 360) < .001f,
            "yaw90 rotates local offset10,20,30 to world offset-20,10,30");
        g.G_UpdateClientLinkInfo(child);
        uint info = child + GL.entityState_s.clientLinkInfo;
        rig.CheckEqual(g.mem.U16(info), (ushort)(T6GameMemory.EntNum(parent) + 1), "snapshot carries source parent entity number plus one");
        rig.CheckEqual(g.mem.F32(child + GE.s_pos + GL.trajectory_t.trDelta), 10f, "snapshot carries local link offset");
        g.mem.U32(parent + GE.flags) |= 0x1000;
        rig.CheckResult(rig.CallMethod(0x00443150, parentArg, childArg), "error:failed to link entity",
            "ancestor cycle is rejected through the script failure path");
        rig.CheckEqual(g.mem.U32(parent + GL.gentity_t.tagInfo), 0u, "cycle rejection installs no parent record");
        // A real authored tag uses the model's bone transform, then degrades to
        // parent origin when a model replacement removes that bone (00631a80).
        uint modelHeader = g.WeaponDefs.Def(frag).projectileModel;
        var bone = g.PoseSampler.Model(modelHeader).Bones[0];
        g.G_SetModel(parent, g.ZoneString(g.Database.Memory.U32(modelHeader)));
        g.G_DObjUpdate(parent);
        rig.CheckResult(rig.CallMethod(0x00443150, childArg, parentArg, bone.Name.ToUpperInvariant(),
            new T6HudRig.VectorArg(0, 0, 0), new T6HudRig.VectorArg(0, 0, 0)), "none", "authored named tag is lowercased and linked");
        g.G_GeneralLink(child);
        rig.Check(Math.Abs(g.mem.F32(child + GE.r_currentOrigin) - (110 - bone.ModelTranslation.Y)) < .001f &&
            Math.Abs(g.mem.F32(child + GE.r_currentOrigin + 4) - (220 + bone.ModelTranslation.X)) < .001f &&
            Math.Abs(g.mem.F32(child + GE.r_currentOrigin + 8) - (330 + bone.ModelTranslation.Z)) < .001f,
            "authored bone translation rotates through the parent yaw90 basis");
        g.G_UpdateClientLinkInfo(child);
        rig.Check(g.mem.U8(info + 2) != 0, "named tag publishes its registered tag configstring");
        g.G_SetModel(parent, "");
        g.G_DObjUpdate(parent);
        rig.CheckEqual(g.mem.I32(g.mem.U32(child + GL.gentity_t.tagInfo) + 16), -1, "model removal remaps missing bone to parent origin");
        g.G_GeneralLink(child);
        rig.Check(Math.Abs(g.mem.F32(child + GE.r_currentOrigin) - 110) < .001f &&
            Math.Abs(g.mem.F32(child + GE.r_currentOrigin + 4) - 220) < .001f &&
            Math.Abs(g.mem.F32(child + GE.r_currentOrigin + 8) - 330) < .001f,
            "missing authored bone retains live link at parent origin");
        g.mem.U16(child + GE.s_eType) = 3;
        g.mem.U16(parent + GE.s_eType) = 6;
        g.mem.U8(parent + GE.s_pos) = 4; // TR_LINEAR_STOP
        g.mem.I32(parent + GE.s_pos + GL.trajectory_t.trTime) = g.level_time - 1000;
        g.mem.I32(parent + GE.s_pos + GL.trajectory_t.trDuration) = 2000;
        g.WriteVec(parent + GE.s_pos + GL.trajectory_t.trDelta, [100, 0, 0]);
        ++g.LevelI32(GL.level_locals_t.framenum);
        g.G_RunFrameForEntity(child);
        rig.Check(Math.Abs(g.mem.F32(parent + GE.r_currentOrigin) - 210) < .001f &&
            Math.Abs(g.mem.F32(child + GE.r_currentOrigin) - 210) < .001f,
            "linked item frame runs moving parent first and follows it without item physics");
        g.G_RunFrameForEntity(child);
        rig.CheckEqual(g.mem.I32(parent + GL.gentity_t.processedFrame), g.LevelI32(GL.level_locals_t.framenum),
            "second linked item frame call retains once-per-frame parent processing");
        g.mem.U16(child + GE.s_eType) = 0;

        rig.ConnectPlayer(1, 2);
        uint playerParent = T6GameMemory.Ent(1);
        g.G_SetModel(playerParent, g.ZoneString(g.Database.Memory.U32(modelHeader)));
        g.UpdatePlayerModel(playerParent);
        rig.Check(g.G_EntLinkTo(child, playerParent, (ushort)g.sl.SL_GetString_(Z(bone.Name), 1)),
            "named child can attach to a player-owned authored DObj");
        g.mem.I32(g.mem.U32(child + GL.gentity_t.tagInfo) + 16) = 123; // stale index left by a different prior model
        g.Com_SafeServerDObjFree(1);
        g.UpdatePlayerModel(playerParent);
        rig.CheckEqual(g.mem.I32(g.mem.U32(child + GL.gentity_t.tagInfo) + 16), 0,
            "player DObj replacement remaps stale child index to the actual bone");
        g.G_SetModel(playerParent, "");
        g.UpdatePlayerModel(playerParent);
        rig.CheckEqual(g.mem.I32(g.mem.U32(child + GL.gentity_t.tagInfo) + 16), -1,
            "player DObj removal remaps child to parent-origin fallback");
        rig.CheckResult(rig.CallMethod(0x00443150, childArg, otherArg), "none", "reparent detaches previous sibling ownership");
        rig.CheckEqual(g.mem.U32(parent + GL.gentity_t.tagChildren), 0u, "old parent has no dangling child");
        g.G_FreeEntity(other);
        rig.CheckEqual(g.mem.U32(child + GL.gentity_t.tagInfo), 0u, "freeing parent unlinks live child");
        rig.CheckEqual(g.mem.U8(child + GE.r_inuse), (byte)1, "parent release retains child entity lifetime");
        rig.CheckEqual(g.mem.U16(info), (ushort)0, "unlink clears client parent reference");
        g.G_FreeEntity(child);
        rig.CheckEqual(g.mem.U8(child + GE.r_inuse), (byte)0, "linked model can be freed without a trap");
        g.G_FreeEntity(grenade);
        g.G_FreeEntity(parent);
    }

    // ---- attach / detach / getattach* / hidepart / showpart and the composed server DObj (GEntityModel.cs, GServerDObj.cs) ----

    [HudSuite("entity-attach-math")]
    static void CheckEntityAttachMath(T6HudRig rig)
    {
        // QuatToAxis 0058d740: identity, and a quarter turn about z written with a quaternion of length 2 (the scale divides it out).
        Span<float> axis = stackalloc float[9];
        T6ServerDObjMath.QuatToAxis(System.Numerics.Quaternion.Identity, axis);
        rig.Check(axis.SequenceEqual([1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f]), "QuatToAxis of the identity is the identity axis");
        float h = MathF.Sqrt(2f);
        T6ServerDObjMath.QuatToAxis(new System.Numerics.Quaternion(0f, 0f, h, h), axis);
        float[] quarter = [0f, 1f, 0f, -1f, 0f, 0f, 0f, 0f, 1f];
        bool close = true;
        for (int i = 0; i < 9; ++i) close &= MathF.Abs(axis[i] - quarter[i]) < 1e-6f;
        rig.Check(close, "QuatToAxis divides by the squared length: a length-2 quarter turn about z maps forward to +y");

        // XModelGetStaticBounds 0064c140 under that quarter turn: x' = -y, y' = x.
        (System.Numerics.Vector3, System.Numerics.Vector3)[] boxes = [(new(1, 2, 3), new(4, 6, 8))];
        rig.Check(!T6ServerDObjMath.StaticBounds([], quarter, out _, out _), "a model without collision surfaces has no static bounds");
        rig.Check(T6ServerDObjMath.StaticBounds(boxes, quarter, out var lo, out var hi) && lo == new System.Numerics.Vector3(-6, 1, 3)
            && hi == new System.Numerics.Vector3(-2, 4, 8), "the surface box corners are turned by the axis");

        // DObjComputeRadius 008db300 and DObjCalcBounds 00687930 with a model on bone 1 of the first model.
        var body = new T6XModelShape(10f, new(-5, -5, 0), new(5, 5, 20), 1, 2);
        var held = new T6XModelShape(7f, new(-1, -1, -1), new(1, 1, 1), 2, 1);
        T6DObjAnimMat[] pose = [new(System.Numerics.Quaternion.Identity, default, 2f), new(new(0f, 0f, h, h), new(3, 4, 12), 2f)];
        rig.CheckEqual(T6ServerDObjMath.Radius([body, held], [0xff, 1], pose), 20f, "a bone-parented model adds the bone's base translation length (13 + 7)");
        rig.CheckEqual(T6ServerDObjMath.Radius([body, held], [0xff, 2], pose), 10f, "a parent bone outside the first model skips the model (008db36b)");
        T6ServerDObjMath.CalcBounds([body, held], [0xff, 1], out var mins, out var maxs, pose, [[], boxes]);
        rig.Check(mins == new System.Numerics.Vector3(-5, -5, 0) && maxs == new System.Numerics.Vector3(5, 8, 20),
            "the parented model's turned surface box moves by the bone translation and widens the first model's box");
        T6ServerDObjMath.CalcBounds([body, held], [0xff, 1], out mins, out maxs, pose, [[], []]);
        rig.Check(mins == new System.Numerics.Vector3(-5, -5, 0) && maxs == new System.Numerics.Vector3(5, 5, 20),
            "a parented model without collision surfaces widens nothing (00687a6b)");
        T6ServerDObjMath.CalcBounds([body, held], [0xff, 2], out mins, out maxs, pose, [[], boxes]);
        rig.Check(maxs == new System.Numerics.Vector3(5, 5, 20), "a parent bone outside the first model contributes no box (006879be)");
        bool threw = false;
        try { T6ServerDObjMath.Radius([body, held], [0xff, 1]); } catch (T6DObjBoneRequired) { threw = true; }
        rig.Check(threw, "the radius of a bone-parented model without a base pose is refused, not guessed");
    }

    [HudSuite("entity-attach")]
    static void CheckEntityAttach(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var g = rig.Game;
        g.G_SetupWeaponDef();
        uint frag = g.G_GetWeaponForFullName("frag_grenade_mp");
        uint header = g.WeaponDefs.Def(frag).projectileModel;
        string modelName = g.ZoneString(g.Database.Memory.U32(header));
        string?[] bones = g.XModelBoneNames(header);
        int boneIndex = Array.FindIndex(bones, b => !string.IsNullOrEmpty(b));
        rig.Check(boneIndex >= 0, "the projectile model has a named bone to attach to");
        if (boneIndex < 0)
            return;
        string bone = bones[boneIndex]!;
        uint ent = g.G_Spawn();
        int number = T6GameMemory.EntNum(ent);
        var self = new T6HudRig.EntityArg(number);
        const uint attach = 0x00844e80, detach = 0x00844f70, detachAll = 0x00845010, size = 0x00845050, attachedModel = 0x008450b0,
            attachedTag = 0x00845130, attachedIgnore = 0x008451b0, hidePart = 0x00842460, showPart = 0x008425d0, showAll = 0x00842740;

        rig.CheckResult(rig.CallMethod(hidePart, self, bone), "error:entity has no model", "hidepart needs a server DObj");
        rig.CheckResult(rig.CallMethod(showAll, self), "error:entity has no model", "showallparts needs a server DObj");
        g.G_SetModel(ent, modelName);
        g.G_DObjUpdate(ent);
        rig.CheckResult(rig.CallMethod(size, self), "int:0", "nothing attached yet");
        rig.CheckResult(rig.CallMethod(attachedModel, self, 0), "error:bad index", "an empty slot is a bad index");
        rig.CheckResult(rig.CallMethod(attachedTag, self, 19), "error:bad index", "a slot past the table is a bad index");
        rig.CheckResult(rig.CallMethod(detach, self, modelName, bone), $"error:failed to detach model '{modelName}' from tag '{bone}'",
            "detach of a model that is not attached");

        // attach to a bone: the DObj gains the model, parented to that bone of the first model.
        rig.CheckResult(rig.CallMethod(attach, self, modelName, bone.ToUpperInvariant(), 1), "none", "attach(model, tag, ignoreCollision)");
        T6ServerDObj dobj = g.Com_GetServerDObj(number)!;
        rig.Check(dobj.Models.Length == 2 && dobj.Models[1] == header, "the DObj is composed of the entity's model and the attached model");
        rig.Check(dobj.ParentModels[1] == 0 && dobj.ParentTags[1] == boneIndex && !dobj.Meld[1], "the attached model hangs from the named bone");
        rig.Check(dobj.IgnoreCollision[1] && !dobj.IgnoreCollision[0], "the attachment's ignore-collision bit reaches the DObj");
        var shape = dobj.Shapes[0];
        float expected = MathF.Max(shape.Radius, dobj.BasePose[boneIndex].Translation.Length() + shape.Radius);
        rig.Check(MathF.Abs(dobj.Radius - expected) < 1e-4f, "the DObj radius includes the attachment at its bone");
        g.DObjCalcBounds(dobj, out _, out _);
        rig.Check(true, "the bounds of a DObj with a bone-parented model no longer trap");
        rig.CheckResult(rig.CallMethod(size, self), "int:1", "getattachsize");
        rig.CheckResult(rig.CallMethod(attachedModel, self, 0), "string:" + modelName.ToLowerInvariant(), "getattachmodelname");
        rig.CheckResult(rig.CallMethod(attachedTag, self, 0), "string:" + bone, "getattachtagname is the lowercase tag");
        rig.CheckResult(rig.CallMethod(attachedIgnore, self, 0), "int:1", "getattachignorecollision");

        // hidepart / showpart / showallparts
        rig.CheckResult(rig.CallMethod(hidePart, self, "no_such_part"), "error:cannot find part 'no_such_part' in entity model", "hidepart of a missing part");
        rig.CheckResult(rig.CallMethod(hidePart, self, bone, "no_such_model"), $"error:cannot find part '{bone}' in entity model 'no_such_model'",
            "hidepart restricted to a model that is not in the DObj");
        uint partBits = ent + (uint)(GL.gentity_t.s + GL.entityState_s.partBits);
        uint word = partBits + (uint)(boneIndex >> 5) * 4, bit = 0x80000000u >> (boneIndex & 31);
        rig.CheckResult(rig.CallMethod(hidePart, self, bone), "none", "hidepart(tag)");
        rig.Check((g.mem.U32(word) & bit) != 0 && (dobj.HidePartBits[boneIndex >> 5] & bit) != 0, "hidepart sets the bone's bit in the entity state and the DObj");
        rig.CheckResult(rig.CallMethod(showPart, self, bone, modelName), "none", "showpart(tag, model)");
        rig.Check((g.mem.U32(word) & bit) == 0 && (dobj.HidePartBits[boneIndex >> 5] & bit) == 0, "showpart clears it in both");
        rig.CallMethod(hidePart, self, bone);
        rig.CheckResult(rig.CallMethod(showAll, self), "none", "showallparts");
        rig.Check((g.mem.U32(word) & bit) != 0 && dobj.HidePartBits.All(w => w == 0), "showallparts clears the DObj's hidden parts only (retail leaves partBits)");
        rig.CallMethod(showPart, self, bone);

        // attaching the same model to the same tag again: retail detaches it, reports, and (the error returns) attaches nothing.
        rig.CheckResult(rig.CallMethod(attach, self, modelName, bone), $"error:model '{modelName}' already attached to tag '{bone}'", "attach twice");
        rig.CheckResult(rig.CallMethod(size, self), "int:0", "the duplicate attach left the model detached");
        rig.CheckEqual(g.mem.U32(ent + (uint)GL.gentity_t.attachIgnoreCollision), 0u, "detach compacts the collision mask");
        rig.CheckEqual(g.Com_GetServerDObj(number)!.Models.Length, 1, "and the DObj is the entity's model again");

        // no tag: melded; an unknown tag: neither parented nor melded.
        rig.CheckResult(rig.CallMethod(attach, self, modelName), "none", "attach(model) without a tag");
        rig.CheckResult(rig.CallMethod(attach, self, modelName, "no_such_tag"), "none", "attach to a tag the models do not have");
        dobj = g.Com_GetServerDObj(number)!;
        rig.Check(dobj.Models.Length == 3 && dobj.ParentTags[1] == 0xff && dobj.Meld[1], "a model attached without a tag is melded");
        rig.Check(dobj.ParentTags[2] == 0xff && !dobj.Meld[2], "a model whose tag was not found stays unparented and is not melded");
        rig.CheckResult(rig.CallMethod(attachedTag, self, 0), "string:", "the tag of a meld is the empty string");
        int initializing = g.level_initializing;
        g.level_initializing = 0;
        rig.CheckResult(rig.CallMethod(attach, self, "no_such_model_xyz", bone), "error:model 'no_such_model_xyz' not precached",
            "attach of a model that is not precached is G_ModelIndex's script error");
        g.level_initializing = initializing;

        // a script mover publishes its first four attachment slots in the entity state.
        g.mem.U16(ent + GE.s_eType) = 6;
        rig.CheckResult(rig.CallMethod(detachAll, self), "none", "detachall on a non-client entity");
        rig.Check(g.Com_GetServerDObj(number)!.Models.Length == 1 && g.mem.U16(ent + 0x5c) == 0 && g.mem.U8(ent + 0x54) == 0,
            "detachall rebuilds the DObj and clears the script mover's attachment state");
        rig.CallMethod(attach, self, modelName, bone);
        rig.Check(g.mem.U16(ent + 0x5c) == g.mem.U16(ent + (uint)GL.gentity_t.attachModelNames) && g.mem.U8(ent + 0x54) == g.G_TagIndex(bone)
            && g.mem.U8(ent + 0x54) != 0, "a script mover's attachment model and tag index reach its entity state");
        rig.CallMethod(detachAll, self);
        g.mem.U16(ent + GE.s_eType) = 0;
        g.G_FreeEntity(ent);
    }

    // ---- the control builtins: allow*, freezecontrolsallowlook, invulnerability, spread override, forcegrenadethrow,
    // setorigin / setvelocity, and the missile detonate() method ----
    [HudSuite("playercontrol")]
    static void RunControl(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        using var isolate = rig.Isolate();
        // playerState / gclient_t members by their t6mp offsets (the handlers' own immediates).
        const uint PmFlags = 0xc, WeapFlags = 0x10, OtherFlags = 0x18, EFlags = 0xfc, Weaponstate = 0x1d0, ClientFlagsOffset = 0x5684;
        static T6HudRig.EntityArg Player(int n) => new(n);
        g.G_SetupWeaponDef();
        rig.ConnectPlayer(0, 1);
        uint client = T6GameMemory.Client(0);
        uint ent = T6GameMemory.Ent(0);

        (uint Handler, uint Bit, string Name)[] permissions =
        [
            (0x004c12a0, 0x80000, "allowjump"), (0x00416040, 0x800000, "allowstand"), (0x005f7570, 0x1000000, "allowcrouch"),
            (0x0054d400, 0x2000000, "allowprone"), (0x00481a10, 0x10000000, "allowlean"), (0x00828500, 0x20000000, "allowmelee"),
        ];
        foreach (var (handler, bit, name) in permissions)
        {
            g.mem.U32(client + PmFlags) = 0x3;
            rig.CheckResult(rig.CallMethod(handler, Player(0), 0), "int:1", name + "(false) answers that it was allowed");
            rig.CheckEqual(g.mem.U32(client + PmFlags), 0x3u | bit, name + "(false) sets its pm_flags bit only");
            rig.CheckResult(rig.CallMethod(handler, Player(0), 1), "int:0", name + "(true) answers that it was denied");
            rig.CheckEqual(g.mem.U32(client + PmFlags), 0x3u, name + "(true) clears its bit only");
            rig.CheckResult(rig.CallMethod(handler, Player(100), 1), "error:entity 100 is not a player", name + " on a non-client");
        }

        g.mem.U32(client + PmFlags) = 0x10;
        g.mem.U32(client + WeapFlags) = 0;
        rig.CheckResult(rig.CallMethod(0x005c2a90, Player(0), 0), "int:1", "allowads(false) answers that aiming was allowed");
        rig.Check((g.mem.U32(client + WeapFlags) & 0x20) != 0 && (g.mem.U32(client + PmFlags) & 0x10) == 0,
            "allowads(false) sets weapFlags bit 5 and leaves the sights (pm_flags bit 4)");
        rig.CheckResult(rig.CallMethod(0x005c2a90, Player(0), 1), "int:0", "allowads(true) answers that aiming was denied");
        rig.CheckEqual(g.mem.U32(client + WeapFlags) & 0x20, 0u, "allowads(true) clears weapFlags bit 5");

        g.mem.U32(client + ClientFlagsOffset) = 0;
        rig.CheckResult(rig.CallMethod(0x00827d10, Player(0)), "int:0", "arecontrolsfrozen with the controls free");
        rig.CheckResult(rig.CallMethod(0x00827c90, Player(0), 1), "none", "freezecontrolsallowlook(true)");
        rig.CheckEqual(g.mem.U32(client + ClientFlagsOffset), 0x10u, "freezecontrolsallowlook sets client flag 0x10");
        rig.CheckResult(rig.CallMethod(0x00827d10, Player(0)), "int:0", "arecontrolsfrozen reads the freezecontrols bit, not the allow-look bit");
        rig.CallMethod(0x00827c90, Player(0), 0);
        g.mem.U32(client + ClientFlagsOffset) = 4;
        rig.CheckResult(rig.CallMethod(0x00827d10, Player(0)), "int:1", "arecontrolsfrozen after freezecontrols");
        g.mem.U32(client + ClientFlagsOffset) = 0;

        g.mem.U32(client + OtherFlags) = 0x40;
        rig.CheckResult(rig.CallMethod(0x00829770, Player(0)), "none", "enableinvulnerability");
        rig.CheckEqual(g.mem.U32(client + OtherFlags), 0x41u, "enableinvulnerability sets otherFlags bit 0");
        rig.CallMethod(0x008297e0, Player(0));
        rig.CheckEqual(g.mem.U32(client + OtherFlags), 0x40u, "disableinvulnerability clears it");
        g.mem.U32(client + OtherFlags) = 0;

        rig.CheckResult(rig.CallMethod(0x005e6cf0, Player(0), 0), "error:setspreadoverride: spread must be > 0", "setspreadoverride(0)");
        rig.CheckResult(rig.CallMethod(0x005e6cf0, Player(0), 64), "error:setspreadoverride: spread must be < 64", "setspreadoverride(64)");
        rig.CheckResult(rig.CallMethod(0x005e6cf0, Player(0), 63), "none", "setspreadoverride(63)");
        rig.Check(g.mem.I32(client + 0x1e8) == 63 && g.mem.I32(client + 0x1ec) == 2, "the spread override and its state 2");
        g.mem.F32(client + 0x588) = 12.0f;
        rig.CheckResult(rig.CallMethod(0x006b0d30, Player(0)), "none", "resetspreadoverride");
        rig.Check(g.mem.I32(client + 0x1ec) == 1 && g.mem.F32(client + 0x588) == 255.0f, "state 1 and the aim spread scale back at 255");
        g.mem.I32(client + 0x1ec) = 0;

        rig.CheckResult(rig.CallMethod(0x00822730, Player(0), new T6HudRig.VectorArg(10, -20, 30)), "none", "setvelocity");
        rig.Check(g.mem.F32(client + 0x34) == 10f && g.mem.F32(client + 0x38) == -20f && g.mem.F32(client + 0x3c) == 30f, "setvelocity writes ps.velocity");
        for (uint i = 0; i < 3; ++i) g.mem.F32(client + 0x34 + i * 4) = 0;

        uint eflags = g.mem.U32(client + EFlags);
        rig.CheckResult(rig.CallMethod(0x00822630, Player(0), new T6HudRig.VectorArg(100, 200, 300)), "none", "setorigin");
        rig.Check(g.mem.F32(client + 0x28) == 100f && g.mem.F32(client + 0x2c) == 200f && g.mem.F32(client + 0x30) == 301f,
            "setorigin places ps.origin one unit above the point");
        rig.CheckEqual(g.mem.U32(client + EFlags), eflags ^ 2, "setorigin toggles the teleport bit");
        rig.Check(g.mem.F32(ent + 0x134) == 100f && g.mem.F32(ent + 0x138) == 200f && g.mem.F32(ent + 0x13c) == 301f,
            "setorigin moves the entity's current origin");
        rig.CheckEqual(g.mem.U32(ent + (uint)(GL.gentity_t.s + GL.entityState_s.lerp + GL.LerpEntityState.eFlags)) & 2, (eflags ^ 2) & 2,
            "the entity state carries the toggled teleport bit");

        // forcegrenadethrow: only while a grenade is being prepared, held or cooked.
        uint frag = g.G_GetWeaponForFullName("frag_grenade_mp");
        g.mem.U32(client + 0x1a4) = frag;
        g.mem.I32(client + 4) = 0;
        g.mem.I32(client + Weaponstate) = 5;
        g.mem.U32(client + WeapFlags) = 0;
        rig.CheckResult(rig.CallMethod(0x00824d10, Player(0)), "none", "forcegrenadethrow outside a grenade hold");
        rig.Check(g.mem.I32(client + Weaponstate) == 5 && g.mem.U32(client + WeapFlags) == 0, "leaves the weapon state alone");
        foreach (int state in new[] { 0x16, 0x17, 0x1a })
        {
            g.mem.I32(client + Weaponstate) = state;
            g.mem.U32(client + WeapFlags) = 0;
            g.mem.I32(client + 0x580) = 0x405;
            rig.CallMethod(0x00824d10, Player(0));
            rig.Check(g.mem.I32(client + Weaponstate) == 0x18 && (g.mem.U32(client + WeapFlags) & 2) != 0,
                $"forcegrenadethrow from state {state:x}: the throw state and weapFlags bit 1");
            rig.CheckEqual(g.mem.I32(client + 0x4c), T6BgWeapons.GetFireTime(g.WeaponDefs, frag), "weaponTime is the offhand weapon's fire time");
            rig.CheckEqual(g.mem.I32(client + 0x50), g.WeaponDefs.Def(frag).iFireDelay, "weaponDelay is its fire delay");
            rig.CheckEqual(g.mem.I32(client + 0x580), 2, "the throw animation with the toggle bit flipped");
        }
        g.mem.I32(client + Weaponstate) = 0;
        g.mem.U32(client + WeapFlags) = 0;

        // detonate(): missiles only; the attacker becomes the missile's parent; the detonation is deferred to the missile's frame.
        rig.CheckResult(rig.CallMethod(0x0084f930, Player(0)), "error:entity is not a grenade or projectile", "detonate on a player");
        uint grenade = g.G_FireGrenade(ent, [0, 0, 100], [0, 0, 0], frag, 0, false, 3000);
        var missile = new T6HudRig.EntityArg(T6GameMemory.EntNum(grenade));
        rig.CheckResult(rig.CallMethod(0x0084f930, missile, missile), "error:Entity is not a player", "detonate(attacker) needs a player");
        bool deferred = g.DvarBoolOrFalse("tu_deferScriptMissileDetonation");
        rig.Check(deferred, "tu_deferScriptMissileDetonation is on by default (the deferred path is the retail default)");
        if (deferred)
        {
            g.mem.U8(grenade + 0x24c) &= 0xef;
            rig.CheckResult(rig.CallMethod(0x0084f930, missile), "none", "detonate()");
            rig.Check((g.mem.U8(grenade + 0x24c) & 0x10) != 0 && g.mem.U8(grenade + GE.r_inuse) == 1, "a deferred detonation only flags the missile");
            g.mem.U8(grenade + 0x24c) &= 0xef;
            rig.CheckResult(rig.CallMethod(0x0084f930, missile, T6HudRig.Undefined.Value), "none", "detonate(undefined)");
            rig.CheckEqual(g.mem.U16(grenade + 0x1a0), (ushort)(0x3fe + 1), "an undefined attacker makes the world the missile's parent");
            rig.CallMethod(0x0084f930, missile, Player(0));
            rig.CheckEqual(g.mem.U16(grenade + 0x1a0), (ushort)1, "detonate(player) makes the player the missile's parent");
        }
        g.G_FreeEntity(grenade);
        g.mem.U32(client + 0x1a4) = 0;
    }

    // ---- the streak-script builtins (GEntityMethods.cs RegisterStreakScriptBuiltins) ----

    /// <summary>Runs a builtin that pushes an array and returns the array's size (the VM stack is left as it was).</summary>
    static int PushedArraySize(T6HudRig rig, Action call)
    {
        var vm = rig.Inst.gScrVmPub;
        int bottom = vm.top;
        vm.outparamcount = 0;
        vm.inparamcount = 0;
        call();
        uint id = rig.Inst.vmValues[vm.top].u;
        int size = (int)rig.Inst.gScrVarGlob.objectVariableValue[id].u_f_next;                    // the array object's size (the next integer key is size + 0x800000)
        while (vm.top > bottom)
        {
            GscVariable.RemoveRefToValue(rig.Inst, rig.Inst.vmValues[vm.top].type, rig.Inst.vmValues[vm.top].u);
            --vm.top;
        }
        vm.inparamcount = 0;
        return size;
    }

    [HudSuite("streakbuiltins")]
    static void CheckStreakScriptBuiltins(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        using var isolate = rig.Isolate();
        g.G_SetupWeaponDef();
        rig.ConnectPlayer(0, 1);
        rig.ConnectPlayer(1, 2);
        static T6HudRig.EntityArg Arg(uint ent) => new(T6GameMemory.EntNum(ent));
        uint p0 = T6GameMemory.Ent(0), p1 = T6GameMemory.Ent(1);
        uint ent = g.G_Spawn();
        uint mask = ent + (uint)(GL.gentity_t.s + GL.entityState_s.clientMask);

        // setvisibletoteam: everyone hidden, then the team's clients shown.
        g.mem.U32(mask) = 0;
        rig.CheckResult(rig.CallMethod(0x00849300, Arg(ent), "allies"), "none", "setvisibletoteam(allies)");
        rig.Check((g.mem.U32(mask) & 1) == 0 && (g.mem.U32(mask) & 2) != 0, "the allies client is shown, the axis client hidden");
        rig.CallMethod(0x00849300, Arg(ent), "axis");
        rig.Check((g.mem.U32(mask) & 1) != 0 && (g.mem.U32(mask) & 2) == 0, "setvisibletoteam(axis) is the reverse");

        // showtoplayer
        g.mem.U32(mask) = 0xffffffff;
        g.mem.U32(ent + GE.s_eFlags) |= 0x20;
        rig.CheckResult(rig.CallMethod(0x00517250, Arg(ent), Arg(ent)), "error:showToClient error: param must be a client entity" + (char)10,
            "showtoplayer needs a client entity");
        rig.CheckResult(rig.CallMethod(0x00517250, Arg(ent), Arg(p1)), "none", "showtoplayer(player 1)");
        rig.Check(g.mem.U32(mask) == 0xfffffffd && (g.mem.U32(ent + GE.s_eFlags) & 0x20) == 0, "showtoplayer clears the hidden flag and the player's mask bit");
        g.mem.U32(mask) = 0;

        // setmissileowner
        uint frag = g.G_GetWeaponForFullName("frag_grenade_mp");
        rig.CheckResult(rig.CallMethod(0x00463d20, Arg(ent), Arg(p1)), "error:SetMissileOwner called on non-missile ent", "setmissileowner on a non-missile");
        uint grenade = g.G_FireGrenade(p0, [0, 0, 100], [0, 0, 0], frag, 0, false, 3000);
        g.mem.U8(p1 + 0xf3) = 1;                                                                // s.clientNum, as a spawned player carries it
        rig.CheckResult(rig.CallMethod(0x00463d20, Arg(grenade), Arg(p1)), "none", "setmissileowner(player 1)");
        rig.CheckEqual(g.mem.U16(grenade + 0x7a) >> 4, 1, "the owner's client number in the high bits of +0x7a");
        rig.CheckEqual(g.mem.U32(grenade + 0x58), 1u, "the owner's client number at +0x58");
        rig.CheckEqual(g.mem.U16(grenade + GE.r_ownerNum), (ushort)2, "r.ownerNum is the owner's handle");
        g.G_FreeEntity(grenade);

        // playsoundtoteam: the team is validated but everyone (bar the ignored player) hears it.
        int before = g.level_num_entities;
        rig.CheckResult(rig.CallMethod(0x00849fe0, Arg(ent), "dialog", "bogus"),
            "error:'bogus' is an illegal team string. Must be allies, axis, team3, team4, team5, team6, team7, team8, none, or spectator.",
            "playsoundtoteam validates the team");
        rig.CheckResult(rig.CallMethod(0x00849fe0, Arg(ent), "dialog", "allies", Arg(ent)), "error:entity " + T6GameMemory.EntNum(ent) + " is not a player",
            "playsoundtoteam: the ignored entity must be a player");
        uint[] inUse = Enumerable.Range(0, g.level_maxclients).Where(i => g.mem.U8(T6GameMemory.Ent(i) + GE.r_inuse) != 0).Select(i => 1u << i).ToArray();
        uint everyone = inUse.Aggregate(0u, (a, b) => a | b);
        before = g.level_num_entities;
        rig.CheckResult(rig.CallMethod(0x00849fe0, Arg(ent), "dialog", "allies"), "none", "playsoundtoteam(alias, allies)");
        uint temp = T6GameMemory.Ent(before);
        rig.CheckEqual(g.mem.U32(temp + GL.entityState_s.clientMask), ~everyone, "retail shows the sound to every in-use client (the team is not consulted)");
        before = g.level_num_entities;
        rig.CallMethod(0x00849fe0, Arg(ent), "dialog", "allies", Arg(p1));
        temp = T6GameMemory.Ent(before);
        rig.CheckEqual(g.mem.U32(temp + GL.entityState_s.clientMask), ~(everyone & ~2u), "the ignored player is left hidden");
        before = g.level_num_entities;
        rig.CheckResult(rig.CallMethod(0x0084a1e0, Arg(ent), "dialog", Arg(p1)), "none", "playsoundtoplayer (the entity-table entry)");
        rig.CheckEqual(g.mem.U32(T6GameMemory.Ent(before) + GL.entityState_s.clientMask), 0xfffffffdu, "only that player hears it");

        // getteamplayersalive
        int allies = Enumerable.Range(0, g.level_maxclients).Count(i => g.mem.U8(T6GameMemory.Ent(i) + GE.r_inuse) != 0
            && g.mem.I32(g.mem.U32(T6GameMemory.Ent(i) + GE.client) + GC.sess_cs + GL.clientState_s.team) == 1 && g.mem.I32(T6GameMemory.Ent(i) + GE.health) > 0);
        int savedHealth = g.mem.I32(p0 + GE.health);
        g.mem.I32(p0 + GE.health) = 100;
        int withP0 = allies + (savedHealth > 0 ? 0 : 1);
        rig.CheckResult(rig.CallFn(0x00852490, "allies"), "int:" + withP0, "getteamplayersalive counts the living clients of the team");
        g.mem.I32(p0 + GE.health) = 0;
        rig.CheckResult(rig.CallFn(0x00852490, "allies"), "int:" + (withP0 - 1), "a dead player is not counted");
        g.mem.I32(p0 + GE.health) = savedHealth;

        // getdamageableentarray: every in-use entity that takes damage; with an origin and radius, the 2D distance decides.
        int Damageable(Func<uint, bool> where) => Enumerable.Range(0, g.level_num_entities).Select(T6GameMemory.Ent)
            .Count(e => g.mem.U8(e + GE.r_inuse) != 0 && g.mem.U8(e + GE.takedamage) != 0 && where(e));
        g.mem.U8(ent + GE.takedamage) = 1;
        g.G_SetOrigin(ent, [5000, 5000, 0]);
        rig.CheckEqual(PushedArraySize(rig, () => GscNatives.Function(0x00406540)(rig.Inst)), Damageable(_ => true), "getdamageableentarray() without parameters");
        rig.Check(Damageable(_ => true) >= 1, "the test entity is damageable");
        var vmPub = rig.Inst.gScrVmPub;
        int near = Damageable(e => { float dx = 5000 - g.mem.F32(e + GE.r_currentOrigin), dy = 5010 - g.mem.F32(e + GE.r_currentOrigin + 4); return dy * dy + dx * dx <= 400f; });
        rig.Check(near >= 1, "the test entity is within 20 units of the probe in the plane");
        g.G_SetOrigin(ent, [5000, 5000, 900]);
        rig.CheckResult(rig.CallFn(0x00406540, new T6HudRig.VectorArg(5000, 5010, 0), 20.0f).ToString().StartsWith("object", StringComparison.Ordinal)
            ? new T6HudRig.Result("array", null, 1) : new T6HudRig.Result("no array", null, 0), "array", "getdamageableentarray(origin, radius) pushes an array");
        g.mem.U8(ent + GE.takedamage) = 0;

        // getperks
        uint client = T6GameMemory.Client(0);
        uint savedPerks0 = g.mem.U32(client + GL.playerState_s.perks), savedPerks1 = g.mem.U32(client + GL.playerState_s.perks + 4);
        g.mem.U32(client + GL.playerState_s.perks) = 0;
        g.mem.U32(client + GL.playerState_s.perks + 4) = 0;
        int basePerks = PushedArraySize(rig, () => GscNatives.Method(0x00829570)(rig.Inst, new scr_entref_t(0, 0, 0)));
        g.mem.U32(client + GL.playerState_s.perks) = 0x5;
        g.mem.U32(client + GL.playerState_s.perks + 4) = 0x1;
        int withBits = PushedArraySize(rig, () => GscNatives.Method(0x00829570)(rig.Inst, new scr_entref_t(0, 0, 0)));
        rig.Check(withBits >= 3 && withBits - basePerks <= 3 && withBits > basePerks, "getperks lists the perks whose bits are set (plus the weapon's)");
        g.mem.U32(client + GL.playerState_s.perks) = savedPerks0;
        g.mem.U32(client + GL.playerState_s.perks + 4) = savedPerks1;

        // magicgrenade / magicbullet
        rig.CheckResult(rig.CallMethod(0x00855890, Arg(ent), "frag_grenade_mp", new T6HudRig.VectorArg(0, 0, 100), new T6HudRig.VectorArg(0, 0, 0)),
            "error:MagicGrenade() can only be called on players", "magicgrenade on a non-player");
        rig.CheckResult(rig.CallMethod(0x00855890, Arg(p0), "no_such_weapon_mp", new T6HudRig.VectorArg(0, 0, 100), new T6HudRig.VectorArg(0, 0, 0)),
            "error:MagicGrenade() called with unknown weapon name no_such_weapon_mp" + (char)10, "magicgrenade with an unknown weapon");
        before = g.level_num_entities;
        var thrown = rig.CallMethod(0x00855890, Arg(p0), "frag_grenade_mp", new T6HudRig.VectorArg(10, 20, 100), new T6HudRig.VectorArg(0, 0, 50));
        rig.Check(!thrown.Failed && thrown.Pushed == 1, "magicgrenade returns the grenade entity");
        uint magic = Enumerable.Range(0, g.level_num_entities).Select(T6GameMemory.Ent)
            .FirstOrDefault(e => g.mem.U8(e + GE.r_inuse) != 0 && g.mem.U16(e + GE.s_eType) == 4 && g.mem.U32(e + 0xe4) == frag);
        rig.Check(magic != 0 && g.mem.U8(magic + GE.handler) == 0xa, "a grenade missile of that weapon exists");
        if (magic != 0)
            g.G_FreeEntity(magic);
        rig.CheckResult(rig.CallFn(0x005d4900, "no_such_weapon_mp", new T6HudRig.VectorArg(0, 0, 0), new T6HudRig.VectorArg(1, 0, 0)),
            "error:MagicBullet called with unknown weapon name no_such_weapon_mp" + (char)10, "magicbullet with an unknown weapon");
        rig.CheckResult(rig.CallFn(0x005d4900, "frag_grenade_mp", new T6HudRig.VectorArg(0, 0, 0), new T6HudRig.VectorArg(1, 0, 0)),
            "error:MagicBullet() does not work with grenade-type weapons." + (char)10, "magicbullet refuses grenades");

        // the beginlocation*selection family: one routine, the selection types 0 / 2 / 1 / 4.
        g.SV_SetConfigstring(0x427 + 1, "arty");
        foreach (var (handler, type) in new[] { (0x00828c60u, 0), (0x00828c80u, 2), (0x00828cc0u, 1), (0x00828d00u, 4) })
        {
            g.mem.I32(client + 0x4b4) = -1;
            rig.CheckResult(rig.CallMethod(handler, Arg(p0), "arty"), "none", $"location selection {handler:x8}");
            rig.Check(g.mem.I32(client + 0x4b4) == type && g.mem.I32(client + 0x4b0) == 0x22, $"selection type {type} with the default radius steps");
        }
        g.mem.I32(client + 0x4b0) = 0;
        g.mem.I32(client + 0x4b4) = 0;
        g.SV_SetConfigstring(0x427 + 1, "");
        g.G_FreeEntity(ent);
    }

    // ---- entity handler table entries and the box / disk trigger spawn functions (GMain.cs, GTouch.cs, GTrigger.cs) ----
    [HudSuite("entity-handlers")]
    static void CheckEntityHandlers(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        using var isolate = rig.Isolate();
        rig.ConnectPlayer(0, 1);

        // entityHandlers[16].think (004aeb40): the clone's time is up, the body is retired but the entity stays.
        foreach (byte handler in new byte[] { 16, 3 })
        {
            uint body = g.G_Spawn();
            g.mem.U8(body + GE.handler) = handler;
            g.mem.U32(body + GE.s_eFlags) = 0x12;
            g.mem.U32(body + GE.r_contents) = 0x4004000;
            g.mem.U8(body + GE.r_svFlags) = 2;
            g.mem.I32(body + GE.nextthink) = g.level_time;
            if (g.level_time <= 0)
                g.mem.I32(body + GE.nextthink) = g.level_time = 50;
            g.G_RunThink(body);
            rig.Check(g.mem.U8(body + GE.r_inuse) == 1 && g.mem.I32(body + GE.nextthink) == 0, $"handler {handler}: the think does not free the entity");
            rig.Check(g.mem.U32(body + GE.s_eFlags) == 0x2 && g.mem.U32(body + GE.r_contents) == 0x4000000 && g.mem.U8(body + GE.r_svFlags) == 0,
                $"handler {handler}: eFlags bit 4 cleared, contents 0x4000000, svFlags 0");
            g.G_FreeEntity(body);
        }

        // entityHandlers[29 / 30].touch: a client inside is flagged and stamped; anything else is left alone.
        rig.Check(EntityTouch(29) == 0x004643b0 && EntityTouch(30) == 0x00543920, "the touch column of handlers 29 and 30");
        uint player = T6GameMemory.Ent(0), volume = g.G_Spawn(), prop = g.G_Spawn();
        uint flags2 = player + GE.s_lerp + GL.LerpEntityState.eFlags2;
        g.mem.U32(flags2) &= ~0x110000u;
        g.level_time += 50;
        g.EntityTouchCall(0x004643b0, volume, player);
        rig.Check((g.mem.U32(flags2) & 0x110000) == 0x10000 && g.mem.I32(player + 0x314) == g.level_time, "handler 29 flags the player (eFlags2 bit 16) at level.time");
        g.EntityTouchCall(0x00543920, volume, player);
        rig.Check((g.mem.U32(flags2) & 0x110000) == 0x110000 && g.mem.I32(player + 0x318) == g.level_time, "handler 30 flags the player (eFlags2 bit 20) at level.time");
        g.EntityTouchCall(0x004643b0, volume, prop);
        rig.Check((g.mem.U32(prop + GE.s_lerp + GL.LerpEntityState.eFlags2) & 0x10000) == 0 && g.mem.I32(prop + 0x314) == 0, "an entity that is neither a client nor an actor is left alone");
        g.mem.U32(flags2) &= ~0x110000u;
        g.G_FreeEntity(volume);
        g.G_FreeEntity(prop);

        // spawn("trigger_box", origin, spawnflags, width, length, height): half extents around the origin.
        rig.CheckResult(rig.CallFn(0x00848190, "trigger_box", new T6HudRig.VectorArg(0, 0, 0), 0, 20f),
            "error:USAGE: spawn( \"trigger_box\", <origin>, <spawnflags>, <width>, <length>, <height> )", "trigger_box needs its sizes");
        int number = g.level_num_entities;
        var spawned = rig.CallFn(0x00848190, "trigger_box", new T6HudRig.VectorArg(100, 200, 300), 8, 20f, 40f, 60f);
        rig.Check(!spawned.Failed && spawned.Pushed == 1, $"spawn(trigger_box): {spawned.Error}");
        uint box = T6GameMemory.Ent(number);
        rig.Check(g.mem.F32(box + GE.r_mins) == -10 && g.mem.F32(box + GE.r_mins + 4) == -20 && g.mem.F32(box + GE.r_mins + 8) == -30
            && g.mem.F32(box + GE.r_maxs) == 10 && g.mem.F32(box + GE.r_maxs + 4) == 20 && g.mem.F32(box + GE.r_maxs + 8) == 30,
            "the box is half of width / length / height on each side");
        rig.Check(g.mem.U32(box + GE.r_contents) == 0x00200000 && g.mem.U8(box + GE.r_svFlags) == 1 && g.mem.U8(box + GE.handler) == 4
            && g.mem.U32(box + 0x238) == 0x3ff && g.mem.U8(box + 0x23c) == 0x3f && g.mem.U8(box + 0xf6) == 0xff && g.mem.U16(box + 0xde) == 0x3ff
            && g.mem.U8(box + GE.r_linked) == 1, "trigger_box: contents (spawnflag 8: no player bit), svFlags 1, handler 4, use fields, linked");
        g.G_FreeEntity(box);
        number = g.level_num_entities;
        spawned = rig.CallFn(0x00848190, "trigger_box_use", new T6HudRig.VectorArg(100, 200, 300), 0, 20f, 40f, 60f);
        rig.Check(!spawned.Failed && spawned.Pushed == 1, $"spawn(trigger_box_use): {spawned.Error}");
        uint use = T6GameMemory.Ent(number);
        rig.Check(g.mem.U8(use + GE.handler) == 0x16 && g.mem.U16(use + GE.classname) == g.scr_const["trigger_box"],
            "trigger_box_use: the use handler and the classname trigger_box");
        g.G_FreeEntity(use);
    }

    // ---- ranked missing builtins, batch A (GEntityMethods.cs RegisterRankedBuiltinsA) ----

    sealed class RecordingSessionServices : IServerSessionServices
    {
        public readonly List<string> Commands = [];
        public void Cbuf_AddText(int localClientNum, string text) => Commands.Add($"{localClientNum}:{text}");
        public int Com_ControllerIndexes_GetPrimary() => 0;
        public int GamerProfile_GetIntByName(string name, int controllerIndex) => 0;
    }

    [HudSuite("builtins-ranked-a")]
    static void CheckRankedBuiltinsA(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        g.G_SetupWeaponDef();
        rig.ConnectPlayer(0, 1);
        rig.ConnectPlayer(1, 2);
        static T6HudRig.EntityArg Arg(uint ent) => new(T6GameMemory.EntNum(ent));
        uint p0 = T6GameMemory.Ent(0), p1 = T6GameMemory.Ent(1), client = T6GameMemory.Client(0);
        uint ent = g.G_Spawn();

        // the dev builtins
        rig.CheckResult(rig.CallFn(0x0083d260, 1), "none", "assert(true)");
        // A failed assert is a TERMINAL script error: Com_Error(ERR_SCRIPT), which ends the level, not a catchable script error.
        string Terminal(Func<T6HudRig.Result> call)
        {
            try { return "returned " + call(); }
            catch (GscComErrorException e) { return e.Message.Contains("Terminal script error", StringComparison.Ordinal) ? string.Join("|", e.Message.Split((char)10).Skip(1).Take(1)).Trim() : e.Message; }
        }
        rig.CheckEqual(Terminal(() => rig.CallFn(0x0083d260, 0)), "assert fail", "assert(false) is terminal");
        rig.CheckEqual(Terminal(() => rig.CallFn(0x0083d260, 0, "why")), "assert fail: why", "assert(false, message)");
        rig.CheckEqual(Terminal(() => rig.CallFn(0x0083d2c0, "broken")), "assert fail: broken", "assertmsg");
        rig.CheckResult(rig.CallFn(0x0083cc60, "text"), "none", "print prints nothing in t6mp");
        rig.CheckResult(rig.CallFn(0x0083cc80, "text"), "none", "println prints nothing in t6mp");
        rig.CheckResult(rig.CallFn(0x0083ce80, new T6HudRig.VectorArg(0, 0, 0), new T6HudRig.VectorArg(1, 1, 1)), "none", "line(start, end)");
        rig.CheckResult(rig.CallFn(0x0083ce80, new T6HudRig.VectorArg(0, 0, 0), 5), "error:type int is not a vector", "line type-checks its parameters");
        rig.CheckResult(rig.CallFn(0x0083ce80, 5), "none", "line with fewer than two parameters reads nothing");
        var services = new RecordingSessionServices();
        g.SessionServices = services;
        rig.CheckResult(rig.CallFn(0x0083d310, "say hi"), "none", "adddebugcommand");
        rig.CheckEqual(string.Join("|", services.Commands), "0:say hi", "adddebugcommand queues the text for the primary local client");

        // setenemymodel / getnormalhealth / isinvehicle
        uint frag = g.G_GetWeaponForFullName("frag_grenade_mp");
        string model = g.ZoneString(g.Database.Memory.U32(g.WeaponDefs.Def(frag).projectileModel));
        rig.CheckResult(rig.CallMethod(0x0084a670, Arg(ent), model), "none", "setenemymodel(model)");
        rig.CheckEqual((int)g.mem.U16(ent + 0xe2), g.G_ModelIndex(model), "the enemy model index at s + 0xe2");
        rig.CallMethod(0x0084a670, Arg(ent), "");
        rig.CheckEqual(g.mem.U16(ent + 0xe2), (ushort)0, "setenemymodel(\"\") clears it");
        g.mem.I32(ent + GE.health) = 40;
        rig.CheckResult(rig.CallMethod(0x0084a6b0, Arg(ent)), "float:40", "getnormalhealth of a non-client is its health");
        g.mem.I32(p0 + GE.health) = 50;
        g.mem.I32(client + GC.sess_maxHealth) = 200;
        rig.CheckResult(rig.CallMethod(0x0084a6b0, Arg(p0)), "float:0.25", "getnormalhealth of a client is health / max health");
        g.mem.I32(p0 + GE.health) = 0;
        rig.CheckResult(rig.CallMethod(0x0084a6b0, Arg(p0)), "float:0", "a client without health is 0");
        g.mem.U32(client + GL.playerState_s.eFlags) = 0;
        rig.CheckResult(rig.CallMethod(0x008256a0, Arg(p0)), "int:0", "isinvehicle off a vehicle");
        g.mem.U32(client + GL.playerState_s.eFlags) = 0x4000;
        rig.CheckResult(rig.CallMethod(0x008256a0, Arg(p0)), "int:1", "isinvehicle reads ps.eFlags bit 14");
        g.mem.U32(client + GL.playerState_s.eFlags) = 0;

        // setspawnclientflag
        rig.CheckResult(rig.CallMethod(0x005232e0, Arg(p1), "SOMETHING_ELSE"), "none", "setspawnclientflag ignores other names");
        rig.CheckEqual(g.spawnClientDataFlags_[1], 0u, "no flag for an unknown name");
        rig.CallMethod(0x005232e0, Arg(p1), "scdfl_disable_logging");
        rig.CheckEqual(g.spawnClientDataFlags_[1], 4u, "SCDFL_DISABLE_LOGGING (any case) sets flag 4 of that client");

        // the missile methods
        string notMissile = "error:entity type 'noclass' is not a missile";
        rig.CheckResult(rig.CallMethod(0x00848970, Arg(ent), 1), notMissile, "setmissilecoasting on a non-missile");
        rig.CheckResult(rig.CallFn(0x00842280, Arg(ent)), notMissile, "getmissileowner of a non-missile");
        rig.CheckResult(rig.CallMethod(0x00855b10, Arg(ent)), "error:MakeGrenadeDud: entity must be a grenade entity", "makegrenadedud on a non-missile");
        uint grenade = g.G_FireGrenade(p0, [0, 0, 100], [0, 0, 0], frag, 0, false, 3000);
        rig.Check(rig.CallFn(0x00842280, Arg(grenade)).Value.StartsWith("object", StringComparison.Ordinal), "getmissileowner returns the owner entity");
        g.EntHandle_SetEnt(grenade + GE.r_ownerNum, 0);
        rig.CheckResult(rig.CallFn(0x00842280, Arg(grenade)), "undefined", "getmissileowner without an owner is undefined");
        byte flags = g.mem.U8(grenade + 0x24c);
        rig.CallMethod(0x00848970, Arg(grenade), 1);
        rig.CheckEqual(g.mem.U8(grenade + 0x24c), (byte)(flags | 8), "setmissilecoasting(true) sets missile flag 8");
        rig.CallMethod(0x00848970, Arg(grenade), 0);
        rig.CheckEqual(g.mem.U8(grenade + 0x24c), (byte)(flags & 0xf7), "setmissilecoasting(false) clears it");
        rig.CheckResult(rig.CallMethod(0x00855b10, Arg(grenade)), "none", "makegrenadedud");
        rig.CheckEqual(g.mem.I32(grenade + 0x60), 1, "the dud flag at s + 0x60");
        rig.CheckResult(rig.CallMethod(0x0069c6a0, Arg(grenade), 1), "error:Entity " + T6GameMemory.EntNum(grenade) + " is not a rocket" + (char)10,
            "missile_dronesetvisible needs a rocket");
        g.G_FreeEntity(grenade);

        // forceoffhandend / setriotshieldfailhint / unlinkfrommissile
        g.mem.I32(client + 0x1d0) = 0x17;
        g.mem.I32(client + 0x4c) = 300;
        g.mem.I32(client + 0x50) = 100;
        g.mem.U32(client + 0x10) = 0;
        rig.CheckResult(rig.CallMethod(0x0055a490, Arg(p0)), "none", "forceoffhandend");
        rig.Check(g.mem.I32(client + 0x1d0) == 0x1c && g.mem.I32(client + 0x4c) == 0 && g.mem.I32(client + 0x50) == 0 && (g.mem.U32(client + 0x10) & 2) != 0,
            "forceoffhandend: state 0x1c, no weapon time or delay, weapFlags bit 1");
        g.mem.I32(client + 0x1d0) = 0;
        g.mem.U32(client + 0x10) = 0;
        g.mem.U16(client + 0x474) = 0x3ff;
        rig.CheckResult(rig.CallMethod(0x0061f640, Arg(p0)), "error:UnlinkFromMissile(): player is not linked to a missile", "unlinkfrommissile without a missile");
        g.mem.U16(client + 0x474) = 77;
        g.mem.U32(client + GL.playerState_s.eFlags2) = 0x10000001;
        rig.CheckResult(rig.CallMethod(0x0061f640, Arg(p0)), "none", "unlinkfrommissile");
        rig.Check(g.mem.U16(client + 0x474) == 0x3ff && g.mem.U32(client + GL.playerState_s.eFlags2) == 1, "the missile link is reset and eFlags2 bit 28 cleared");
        g.mem.U32(client + GL.playerState_s.eFlags2) = 0;
        rig.CheckResult(rig.CallMethod(0x00829f50, Arg(ent)), "error:entity " + T6GameMemory.EntNum(ent) + " is not a player", "setriotshieldfailhint on a non-player");

        // boundswouldtelefrag: a living client inside the box.
        g.G_FreeEntity(ent);
    }

    // ---- ranked missing builtins, batch B (GEntityMethods.cs RegisterRankedBuiltinsB, GPlayerLink.cs) ----
    [HudSuite("builtins-ranked-b")]
    static void CheckRankedBuiltinsB(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        rig.ConnectPlayer(0, 1);
        rig.ConnectPlayer(1, 2);
        static T6HudRig.EntityArg Arg(uint ent) => new(T6GameMemory.EntNum(ent));
        uint p0 = T6GameMemory.Ent(0), p1 = T6GameMemory.Ent(1);
        uint ent = g.G_Spawn();
        g.level_time = 7000;

        // missile_settarget
        rig.CheckResult(rig.CallMethod(0x00673ac0, Arg(ent), Arg(p1)), "error:Entity " + T6GameMemory.EntNum(ent) + " is not a rocket" + (char)10,
            "missile_settarget needs a rocket");
        g.sl.Scr_SetString(ref g.mem.U16(ent + GE.classname), g.scr_const["rocket"]);
        rig.CheckResult(rig.CallMethod(0x00673ac0, Arg(ent), Arg(p1), new T6HudRig.VectorArg(1, 2, 3)), "none", "missile_settarget(target, offset)");
        rig.Check(g.mem.U16(ent + 0x28c) == 2 && g.mem.F32(ent + 0x268) == 1f && g.mem.F32(ent + 0x26c) == 2f && g.mem.F32(ent + 0x270) == 3f,
            "the target handle and the target offset");
        rig.CheckResult(rig.CallMethod(0x00673ac0, Arg(ent), T6HudRig.Undefined.Value), "none", "missile_settarget(undefined)");
        rig.Check(g.mem.U16(ent + 0x28c) == 0 && g.mem.F32(ent + 0x268) == 0f && g.mem.F32(ent + 0x270) == 0f, "no target and a zero offset");
        g.sl.Scr_SetString(ref g.mem.U16(ent + GE.classname), 0);

        // launch
        g.mem.U32(ent + GE.r_contents) = 0x80;
        rig.CheckResult(rig.CallMethod(0x00842ef0, Arg(ent), new T6HudRig.VectorArg(10, 20, 300)), "none", "launch(velocity)");
        rig.Check(g.mem.U8(ent + GE.s_pos + (uint)GL.trajectory_t.trType) == 6 && g.mem.I32(ent + GE.s_pos + (uint)GL.trajectory_t.trTime) == 7000
            && g.mem.F32(ent + GE.s_pos + (uint)GL.trajectory_t.trDelta + 8) == 300f, "a gravity trajectory from level.time with the velocity");
        rig.Check(g.mem.U8(ent + 0x16e) == 1 && g.mem.U32(ent + GE.r_contents) == 0 && g.mem.U8(ent + GE.r_linked) == 1,
            "the launched entity loses its contents and is relinked");
        rig.CheckEqual(g.mem.U8(ent + GE.s_apos + (uint)GL.trajectory_t.trType), (byte)0, "without an angular velocity s.apos is untouched");
        rig.CallMethod(0x00842ef0, Arg(ent), new T6HudRig.VectorArg(0, 0, 1), new T6HudRig.VectorArg(90, 0, 0));
        rig.Check(g.mem.U8(ent + GE.s_apos + (uint)GL.trajectory_t.trType) == 3 && g.mem.F32(ent + GE.s_apos + (uint)GL.trajectory_t.trDelta) == 90f,
            "launch(velocity, angular): s.apos is trType 3 with the angular velocity");
        rig.CheckResult(rig.CallMethod(0x00842ef0, Arg(ent), new T6HudRig.VectorArg(float.PositiveInfinity, 0, 0)),
            "error:invalid velocity parameter in launch command: 1.#INF00 0.000000 0.000000", "launch refuses a non-finite velocity");

        // playerlinkweaponviewtodelta: only tag_player, and the flags it sets before the link.
        uint client = T6GameMemory.Client(0);
        g.mem.U32(client + GL.playerState_s.linkFlags) = 8;
        rig.CheckResult(rig.CallMethod(0x00843a10, Arg(p0), Arg(ent), "tag_origin"),
            "error:This function only supports linking to tags named 'tag_player'.", "playerlinkweaponviewtodelta needs tag_player");

        // sightconetrace / damageconetrace: CanDamage of the entity from a point, optionally limited to a cone.
        g.CM_ClearWorldSectors([-4000f, -4000f, -1000f], [4000f, 4000f, 4000f]);
        float[] feet = [-202.4f, 3058.3f, 112.125f];                                           // a spawn point of the map (open space)
        uint box = g.G_Spawn();
        for (int i = 0; i < 3; ++i) g.mem.F32(box + GE.r_currentOrigin + (uint)i * 4) = feet[i];
        g.mem.F32(box + GE.r_mins) = -15f; g.mem.F32(box + GE.r_mins + 4) = -15f; g.mem.F32(box + GE.r_mins + 8) = 0f;
        g.mem.F32(box + GE.r_maxs) = 15f; g.mem.F32(box + GE.r_maxs + 4) = 15f; g.mem.F32(box + GE.r_maxs + 8) = 70f;
        g.mem.U32(box + GE.r_contents) = 0x2000000;
        g.SV_LinkEntity(box);
        var from = new T6HudRig.VectorArg(feet[0] + 60f, feet[1], feet[2] + 35f);
        rig.CheckResult(rig.CallMethod(0x0084fb60, Arg(box), from), "float:1", "sightconetrace from a point with a clear view reaches the entity");
        rig.CheckResult(rig.CallMethod(0x0084fb40, Arg(box), from), "float:1", "damageconetrace likewise");
        rig.CheckResult(rig.CallMethod(0x0084fb60, Arg(box), from, Arg(p1), new T6HudRig.VectorArg(1, 0, 0), 10f), "float:0",
            "a 10 degree cone pointing away from the entity reaches nothing");
        rig.CheckResult(rig.CallMethod(0x0084fb60, Arg(box), from, Arg(p1), new T6HudRig.VectorArg(-1, 0, 0)), "float:1",
            "the default 65 degree cone pointing at the entity reaches it");
        g.G_FreeEntity(box);
        g.G_FreeEntity(ent);
    }
}
