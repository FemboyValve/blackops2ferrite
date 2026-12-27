using System.Buffers.Binary;
using T6.Content;
using T6.Content.Gsc;

namespace T6.Game;

// The client script animation methods over the general XAnim tree (T6XAnimTree*.cs), each from its client body. The
// entity is the shared prologue's centity (cg.predictedPlayerEntity for cg.clientNum); its DObj is
// Com_GetClientDObj(cent->nextState.number) and its tree CScr_GetEntAnimTree (004862e0): cent->tree, else the tree of
// that DObj, else the script error. T6ClientScriptWorld.XAnim.cs owns both; a player's or a corpse's DObj holds its
// client tree there.
//
// The four setter families share one body each, told apart by flags (bit 0: the "complete" setter, which the
// *limited names lack; bit 1: restart), bFlagged (parameter 0 is the notify name) and, for the plain setter, scripted:
//   CScr_SetAnimInternal 007c5cb0 (recovered 00487100), CScr_SetAnimKnobInternal 007c5410 (004866d0),
//   CScr_SetAnimKnobAllInternal 007c5820 (00486b70).
internal static class T6ClientAnimBuiltins
{
    internal static void Register()
    {
        Method(0x007c4f70, UseAnimTree);
        Method(0x007c50d0, HasAnimTree);
        Method(0x007c5170, (instance, world, cent, address) => ClearAnim(instance, world, cent, address, false));
        Method(0x007c52c0, (instance, world, cent, address) => ClearAnim(instance, world, cent, address, true));
        Knob(0x007c57a0, 1, false); Knob(0x007c57c0, 0, false); Knob(0x007c57e0, 3, false); Knob(0x007c5800, 2, false);
        KnobAll(0x007c5c30, 1, false); KnobAll(0x007c5c50, 0, false); KnobAll(0x007c5c70, 3, false); KnobAll(0x007c5c90, 2, false);
        Set(0x007c6050, 1, false, false); Set(0x007c6070, 0, false, false); Set(0x007c6090, 3, false, false); Set(0x007c60b0, 2, false, false);
        Set(0x007c60d0, 1, true, false); Set(0x007c60f0, 0, true, false); Set(0x007c6110, 3, true, false); Set(0x007c6130, 2, true, false);
        Set(0x007c6150, 1, false, true); Set(0x007c6170, 1, true, true);
        Knob(0x007c6190, 1, true); Knob(0x007c61b0, 0, true); Knob(0x007c61d0, 3, true); Knob(0x007c61f0, 2, true);
        KnobAll(0x007c6210, 1, true); KnobAll(0x007c6230, 3, true);
        Method(0x007c6250, AnimGetChildAt);
        Method(0x007c63e0, AnimGetNumChildren);
        Method(0x007c6520, GetAnimTime);
        Method(0x007c6640, GetAnimCurrFrameCount);
        Method(0x007c6780, SetAnimTime);
        GscNatives.Register(0x007c6920, (GscBuiltinMethod)SetEntityAnimRate);
        GscNatives.Register(0x007c69e0, (GscBuiltinMethod)GetEntityAnimRate);
        // Canonical MP linker identity, authenticated ZM body007cd950.
        GscNatives.Register(0x007ce200, (GscBuiltinFunction)SetupAnimSpeedCallbacks);
        GscNatives.Register(0x00438560, (GscBuiltinFunction)GetAnimLength);
        GscNatives.Register(0x007cdad0, (GscBuiltinFunction)ScriptModelsUseAnimTree);
    }

    // The centity of the prologue: its nextState image and nextState.number, which names the DObj.
    readonly record struct Cent(byte[] Image, int Number)
    {
        internal int Type => BinaryPrimitives.ReadInt16LittleEndian(Image.AsSpan(GL.entityState_s.eType));
        internal bool PlayerOrActor => Type is 1 or 2 or 0x10 or 0x12;
    }

    delegate void Body(GscInstance instance, T6ClientScriptWorld world, Cent cent, uint address);

    static void Method(uint address, Body body) => GscNatives.Register(address, (GscBuiltinMethod)((instance, reference) =>
    {
        var world = T6ClientEntityQueryBuiltins.World(instance, address);
        if (T6ClientEntityQueryBuiltins.Centity(instance, world, reference, address) is not { } image) return;
        body(instance, world, new(image, BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(GL.entityState_s.number))), address);
    }));
    static void Set(uint address, uint flags, bool flagged, bool scripted) =>
        Method(address, (instance, world, cent, at) => SetAnimInternal(instance, world, cent, at, flags, flagged, scripted));
    static void Knob(uint address, uint flags, bool flagged) =>
        Method(address, (instance, world, cent, at) => SetAnimKnobInternal(instance, world, cent, at, flags, flagged));
    static void KnobAll(uint address, uint flags, bool flagged) =>
        Method(address, (instance, world, cent, at) => SetAnimKnobAllInternal(instance, world, cent, at, flags, flagged));

    // ===== CScr_GetEntAnimTree (recovered 004862e0; inlined in each client body) =====
    // cent->tree; else the tree of the DObj; with neither, the script error (false). A DObj without a tree answers null.
    static bool EntAnimTree(GscInstance instance, T6ClientScriptWorld world, Cent cent, uint address, out T6XAnimTree? tree)
    {
        var dobj = world.ClientAnimDObj(cent.Number);
        tree = dobj?.Tree ?? (cent.Type == 1 ? world.PlayerCentTree(cent.Number, cent.Image[GL.entityState_s.clientNum]) : null);
        if (tree != null) return true;
        if (dobj == null)
        {
            GscVm.Scr_Error(instance, "Client entity has no model or animtree.", false);
            return false;
        }
        tree = dobj.Obj.Tree;
        return true;
    }

    // The "client" animtree property (XAnimEntry flags 0x20) of the animation, or of its parent for a leaf: an entity
    // the server sent (entnum < 0x400) may only be driven through client animations.
    static bool ClientAnimation(T6XAnimTree tree, uint anim)
    {
        var entries = tree.Anims.Entries;
        ref T6XAnimEntry entry = ref entries[anim];
        if (entry.NumAnims == 0) entry = ref entries[entry.Parent];
        return (entry.Flags & T6XAnimFlags.Client) != 0;
    }

    static uint AnimIndex(GscInstance instance, uint parameter) => GscVm.Scr_GetAnim(instance, parameter) & 0xffff;

    // Retail indexes tree->anims->entries with the script's animation index unchecked; an index outside the list is
    // memory the port does not have.
    static void RequireEntry(T6XAnimTree tree, uint anim, uint address)
    {
        if (anim >= tree.Anims.Size) throw new GscTrapException(address,
            $"Animation index {anim} is outside the entity's tree '{tree.Anims.Name}' ({tree.Anims.Size} entries): retail reads past XAnim_s.entries.");
    }

    // ===== t6mp 007c4f70 (recovered 00486100): CScr_UseAnimTree =====
    // A new tree over the #animtree's XAnim_s becomes cent->tree and the tree of the DObj (DObjSetTree 00515060: the
    // tree's instance word is 1 for a client DObj). The previous cent->tree is not freed. Without a DObj: 0 when
    // parameter 1 is true, else the script error.
    static void UseAnimTree(GscInstance instance, T6ClientScriptWorld world, Cent cent, uint address)
    {
        if (cent.PlayerOrActor)
        {
            GscVm.Scr_Error(instance, "UseAnimTree: Can not be called on a player or an actor.", false);
            return;
        }
        uint anims = GscVm.Scr_GetAnimTree(instance, 0, 0);
        if (anims == 0)
        {
            GscVm.Scr_ParamError(instance, 0, "Unknown anim tree\n");
            return;
        }
        var dobj = world.ClientAnimDObj(cent.Number);
        if (dobj == null)
        {
            if (GscVm.Scr_GetNumParam(instance) > 1 && GscVm.Scr_GetInt(instance, 1) != 0)
            {
                GscVm.Scr_AddInt(instance, 0);
                return;
            }
            GscVm.Scr_Error(instance, "Cannot set an animtree into an entity that has no model.", false);
            return;
        }
        world.SetCentAnimTree(dobj, world.ScriptAnims(anims));
        GscVm.Scr_AddInt(instance, 1);
    }

    // ===== t6mp 007c50d0 (recovered 00486350): CScr_HasAnimTree: cent->tree =====
    static void HasAnimTree(GscInstance instance, T6ClientScriptWorld world, Cent cent, uint address)
    {
        var tree = world.ClientAnimDObj(cent.Number)?.Tree ??
            (cent.Type == 1 ? world.PlayerCentTree(cent.Number, cent.Image[GL.entityState_s.clientNum]) : null);
        GscVm.Scr_AddInt(instance, tree != null ? 1 : 0);
    }

    // ===== t6mp 007c5170 / 007c52c0 (recovered 004863f0 / 00486550): CScr_ClearAnim, CScr_ClearAnimLimited =====
    // (anim, time). clearanim clears the animation's whole subtree (XAnimClearTreeGoalWeightsInternal with the forced
    // blend time), clearanimlimited the animation alone.
    static void ClearAnim(GscInstance instance, T6ClientScriptWorld world, Cent cent, uint address, bool limited)
    {
        string name = limited ? "ClearAnimLimited" : "ClearAnim";
        if (!EntAnimTree(instance, world, cent, address, out var tree)) return;
        if (tree == null)
        {
            GscVm.Scr_Error(instance, $"{name} called on an entity that doesn't have an anim tree", false);
            return;
        }
        uint anim = AnimIndex(instance, 0);
        float time = (float)GscVm.Scr_GetFloat(instance, 1);
        RequireEntry(tree, anim, address);
        if (cent.Number < 0x400 && !ClientAnimation(tree, anim))
        {
            GscVm.Scr_Error(instance, $"{name}: Attempting to clear a non-client animation on an entity from the server.", false);
            return;
        }
        if (limited) tree.XAnimClearGoalWeight(anim, time);
        else tree.XAnimClearTreeGoalWeights(anim, time);
        world.NoteCGameModelMutation();
    }

    // The optional (weight, time, rate) tail of the setters, each "must set nonnegative ..." with its parameter index;
    // one parameter more is "too many parameters".
    static bool Blend(GscInstance instance, uint index, uint count, ref float weight, ref float time, ref float rate)
    {
        if (index >= count) return true;
        weight = (float)GscVm.Scr_GetFloat(instance, index);
        if (weight < 0) { GscVm.Scr_ParamError(instance, index, "must set nonnegative weight"); return false; }
        if (index + 1 >= count) return true;
        time = (float)GscVm.Scr_GetFloat(instance, index + 1);
        if (time < 0) { GscVm.Scr_ParamError(instance, index + 1, "must set nonnegative goal time"); return false; }
        if (index + 2 >= count) return true;
        rate = (float)GscVm.Scr_GetFloat(instance, index + 2);
        if (rate < 0) { GscVm.Scr_ParamError(instance, index + 2, "must set nonnegative rate"); return false; }
        if (index + 3 < count) { GscVm.Scr_Error(instance, "too many parameters", false); return false; }
        return true;
    }

    // The leading ([notify name,] anim) of the setters.
    static bool Leading(GscInstance instance, bool flagged, uint count, out uint index, out uint notifyName)
    {
        index = 0; notifyName = 0;
        if (flagged)
        {
            if (count < 1) { GscVm.Scr_Error(instance, "Not enough parameters.", false); return false; }
            index = 1;
            notifyName = GscVm.Scr_GetConstString(instance, 0);
        }
        if (count <= index) { GscVm.Scr_Error(instance, "Not enough parameters.", false); return false; }
        return true;
    }

    // XAnimSetGoalWeight's results as the three setters report them.
    static void SetterError(GscInstance instance, int result) => GscVm.Scr_Error(instance, result == 1
        ? "root anim is not an ancestor of the anim" : "cannot flag anim since it has 0 effective goal weight", false);

    // ===== CScr_SetAnimInternal (t6mp 007c5cb0, recovered 00487100) =====
    // ([name,] anim [, weight = 1 [, time = 0.2 [, rate = 1]]]).
    static void SetAnimInternal(GscInstance instance, T6ClientScriptWorld world, Cent cent, uint address, uint flags, bool flagged, bool scripted)
    {
        if (!EntAnimTree(instance, world, cent, address, out var tree)) return;
        if (tree == null)
        {
            GscVm.Scr_Error(instance, "SetAnim*: Entity does not have an animtree.", false);
            return;
        }
        uint count = GscVm.Scr_GetNumParam(instance);
        if (!Leading(instance, flagged, count, out uint index, out uint notifyName)) return;
        uint anim = AnimIndex(instance, index);
        if (cent.PlayerOrActor)
        {
            GscVm.Scr_Error(instance, "SetAnim*: Can not be called on a player or an actor.", false);
            return;
        }
        float weight = 1, time = 0.2f, rate = 1;
        if (!Blend(instance, index + 1, count, ref weight, ref time, ref rate)) return;
        var dobj = world.ClientAnimDObj(cent.Number);
        if (dobj == null)
        {
            GscVm.Scr_Error(instance, "No model exists.", false);
            return;
        }
        RequireEntry(tree, anim, address);
        RequireDObjTree(dobj, tree, address);
        uint notifyType = weight > T6XAnimTree.DeltaMin ? 2u : 0u;
        bool restart = (flags & 2) != 0;
        int result = (flags & 1) != 0
            ? tree.XAnimSetCompleteGoalWeight(dobj.Obj, anim, weight, time, rate, notifyName, notifyType, restart, -1)
            : tree.XAnimSetGoalWeight(dobj.Obj, anim, weight, time, rate, notifyName, notifyType, restart, -1);
        world.NoteCGameModelMutation();
        if (result != 0)
        {
            SetterError(instance, result);
            return;
        }
        // animscripted: prevState / nextState.lerp.u.scriptMover.animScriptedAnim take the animation and the two
        // trajectories' trDelta the pose the entity holds, from where CG_ScriptedAnimUpdate (00416db0) plays the
        // animation's motion (T6ClientScriptedAnim.cs).
        if (scripted) world.SetAnimScripted(cent.Number, anim & 0xffff, address);
    }

    // The setters act on obj->tree. It is cent->tree for every entity whose tree useanimtree made.
    static void RequireDObjTree(T6ClientScriptWorld.CentAnim dobj, T6XAnimTree tree, uint address)
    {
        if (!ReferenceEquals(dobj.Obj.Tree, tree)) throw new GscTrapException(address,
            "The entity's DObj does not hold the tree CScr_GetEntAnimTree returned.");
    }

    // ===== CScr_SetAnimKnobInternal (t6mp 007c5410, recovered 004866d0) =====
    // ([name,] anim, weight, time, rate): all four are required. No player test. Without a DObj nothing happens.
    static void SetAnimKnobInternal(GscInstance instance, T6ClientScriptWorld world, Cent cent, uint address, uint flags, bool flagged)
    {
        if (!EntAnimTree(instance, world, cent, address, out var tree)) return;
        uint count = GscVm.Scr_GetNumParam(instance);
        if (tree == null)
        {
            GscVm.Scr_Error(instance, "CScr_SetAnimKnobInternal called on an entity that doesn't have an anim tree", false);
            return;
        }
        if (!Leading(instance, flagged, count, out uint index, out uint notifyName)) return;
        uint anim = AnimIndex(instance, index);
        if (count <= index + 1)
        {
            GscVm.Scr_Error(instance, "Not enough parameters.", false);
            return;
        }
        RequireEntry(tree, anim, address);
        if (cent.Number < 0x400 && !ClientAnimation(tree, anim))
        {
            GscVm.Scr_Error(instance, "SetAnimKnob*: Attempting to play a non-client animation on an entity from the server.", false);
            return;
        }
        float weight = (float)GscVm.Scr_GetFloat(instance, index + 1);
        if (weight < 0) { GscVm.Scr_ParamError(instance, index + 1, "must set nonnegative weight"); return; }
        if (count <= index + 2) { GscVm.Scr_Error(instance, "Not enough parameters.", false); return; }
        float time = (float)GscVm.Scr_GetFloat(instance, index + 2);
        if (time < 0) { GscVm.Scr_ParamError(instance, index + 2, "must set nonnegative goal time"); return; }
        if (count <= index + 3) { GscVm.Scr_Error(instance, "Not enough parameters.", false); return; }
        float rate = (float)GscVm.Scr_GetFloat(instance, index + 3);
        if (rate < 0) { GscVm.Scr_ParamError(instance, index + 3, "must set nonnegative rate"); return; }
        if (index + 4 < count) { GscVm.Scr_Error(instance, "too many parameters", false); return; }
        var dobj = world.ClientAnimDObj(cent.Number);
        if (dobj == null) return;
        RequireDObjTree(dobj, tree, address);
        uint notifyType = weight > T6XAnimTree.DeltaMin ? 2u : 0u;
        bool restart = (flags & 2) != 0;
        int result = (flags & 1) != 0
            ? tree.XAnimSetCompleteGoalWeightKnob(dobj.Obj, anim, weight, time, rate, notifyName, notifyType, restart, -1)
            : tree.XAnimSetGoalWeightKnob(dobj.Obj, anim, weight, time, rate, notifyName, notifyType, restart, -1);
        world.NoteCGameModelMutation();
        // CScr_HandleAnimError.
        if (result != 0) SetterError(instance, result);
    }

    // ===== CScr_SetAnimKnobAllInternal (t6mp 007c5820, recovered 00486b70) =====
    // ([name,] anim, root [, weight = 1 [, time = 0.2 [, rate = 1]]]). The notify name is read and not used: the knob
    // receives 0. The tree is not tested before its XAnim_s is read.
    static void SetAnimKnobAllInternal(GscInstance instance, T6ClientScriptWorld world, Cent cent, uint address, uint flags, bool flagged)
    {
        if (!EntAnimTree(instance, world, cent, address, out var tree)) return;
        uint count = GscVm.Scr_GetNumParam(instance);
        if (!Leading(instance, flagged, count, out uint index, out _)) return;
        uint animValue = GscVm.Scr_GetAnim(instance, index);
        if (count <= index + 1)
        {
            GscVm.Scr_Error(instance, "Not enough parameters.", false);
            return;
        }
        uint rootValue = GscVm.Scr_GetAnim(instance, index + 1);
        if (rootValue >> 16 != animValue >> 16)
        {
            GscVm.Scr_Error(instance, "root anim is not in the same anim tree", false);
            return;
        }
        uint anim = animValue & 0xffff, root = rootValue & 0xffff;
        if (root == anim)
        {
            GscVm.Scr_Error(instance, "root anim is not an ancestor of the anim", false);
            return;
        }
        bool server = cent.Number < 0x400;
        if (tree == null)
        {
            if (server) throw new GscTrapException(address, "setanimknoball on an entity without an animation tree: retail reads the XAnim_s of a null tree.");
        }
        else
        {
            RequireEntry(tree, anim, address);
            RequireEntry(tree, root, address);
        }
        if (server && !ClientAnimation(tree!, anim))
        {
            GscVm.Scr_Error(instance, "SetAnimKnobAll*: Attempting to play a non-client animation on an entity from the server.", false);
            return;
        }
        float weight = 1, time = 0.2f, rate = 1;
        if (!Blend(instance, index + 2, count, ref weight, ref time, ref rate)) return;
        if (server)
        {
            if (!ClientAnimation(tree!, root))
            {
                GscVm.Scr_Error(instance, "SetAnimKnobAll*: The root index is not specified as a client animation.", false);
                return;
            }
            if (!ClientAnimation(tree!, anim))
            {
                GscVm.Scr_Error(instance, "SetAnimKnobAll*: The anim index is not specified as a client animation.", false);
                return;
            }
        }
        var dobj = world.ClientAnimDObj(cent.Number);
        if (dobj == null)
        {
            GscVm.Scr_Error(instance, "No model exists.", false);
            return;
        }
        if (dobj.Obj.Tree is not { } objTree) throw new GscTrapException(address,
            "setanimknoball on a DObj without an animation tree: retail reads the XAnim_s of a null tree.");
        if (tree != null) RequireDObjTree(dobj, tree, address);
        uint notifyType = weight > T6XAnimTree.DeltaMin ? 2u : 0u;
        bool restart = (flags & 2) != 0;
        int result = (flags & 1) != 0
            ? objTree.XAnimSetCompleteGoalWeightKnobAll(dobj.Obj, anim, root, weight, time, rate, 0, notifyType, restart, -1)
            : objTree.XAnimSetGoalWeightKnobAll(dobj.Obj, anim, root, weight, time, rate, 0, notifyType, restart, -1);
        world.NoteCGameModelMutation();
        if (result != 0) SetterError(instance, result);
    }

    // The tree of the two child queries: the script error, then (in a running script) nothing further.
    static bool ChildQueryTree(GscInstance instance, T6ClientScriptWorld world, Cent cent, uint address, out T6XAnimTree tree, out uint value)
    {
        tree = null!; value = 0;
        if (!EntAnimTree(instance, world, cent, address, out var found)) return false;
        if (found == null)
        {
            GscVm.Scr_Error(instance, "SetAnim*: Entity does not have an animtree.", false);
            return false;
        }
        value = GscVm.Scr_GetAnim(instance, 0);
        if (cent.PlayerOrActor)
        {
            GscVm.Scr_Error(instance, "SetAnim*: Can not be called on a player or an actor.", false);
            return false;
        }
        RequireEntry(found, value & 0xffff, address);
        tree = found;
        return true;
    }

    // ===== t6mp 007c6250 (recovered 00487740): CScr_AnimGetChildAt (anim, index) =====
    static void AnimGetChildAt(GscInstance instance, T6ClientScriptWorld world, Cent cent, uint address)
    {
        if (!ChildQueryTree(instance, world, cent, address, out var tree, out uint value)) return;
        int child = GscVm.Scr_GetInt(instance, 1);
        ref T6XAnimEntry entry = ref tree.Anims.Entries[value & 0xffff];
        if (child < 0 || entry.NumAnims <= child)
        {
            GscVm.Scr_ParamError(instance, (uint)child, "must be a valid child index");
            return;
        }
        GscVm.Scr_AddAnim(instance, value & 0xffff0000 | (ushort)(entry.Children + child));
    }

    // ===== t6mp 007c63e0 (recovered 004878c0): CScr_AnimGetNumChildren (anim) =====
    static void AnimGetNumChildren(GscInstance instance, T6ClientScriptWorld world, Cent cent, uint address)
    {
        if (!ChildQueryTree(instance, world, cent, address, out var tree, out uint value)) return;
        GscVm.Scr_AddInt(instance, tree.Anims.Entries[value & 0xffff].NumAnims);
    }

    // ===== t6mp 007c6520 (recovered 004879d0): CScr_GetAnimTime (anim) =====
    // The tree is not tested. A blend node without a sync flag has no time; an animation that is not playing reads 0.
    static void GetAnimTime(GscInstance instance, T6ClientScriptWorld world, Cent cent, uint address)
    {
        if (!EntAnimTree(instance, world, cent, address, out var tree)) return;
        uint anim = AnimIndex(instance, 0);
        if (tree == null) throw new GscTrapException(address, "getanimtime on an entity without an animation tree: retail reads the XAnim_s of a null tree.");
        RequireEntry(tree, anim, address);
        ref T6XAnimEntry entry = ref tree.Anims.Entries[anim];
        if (entry.NumAnims != 0 && (entry.Flags & 3) == 0)
        {
            GscVm.Scr_ParamError(instance, 0, "blended nonsynchronized animation has no concept of time");
            return;
        }
        uint info = tree.XAnimGetInfoIndex(anim);
        GscVm.Scr_AddFloat(instance, info != 0 ? tree.Pool[info].CurrentAnimTime : 0.0f);
    }

    // ===== t6mp 007c6640 (recovered 00487ae0): CScr_GetAnimCurrFrameCount (anim) =====
    // numframes of the animation in the tree of the value's tree index times the time the entity's tree holds for that
    // index, truncated. The tree is read from the second user's table (t6mp 004d1120, xanim_lookup[1]), where
    // getanimlength reads the first (00555480): the client scripts load their trees as user 0.
    static void GetAnimCurrFrameCount(GscInstance instance, T6ClientScriptWorld world, Cent cent, uint address)
    {
        if (!EntAnimTree(instance, world, cent, address, out var tree)) return;
        uint value = GscVm.Scr_GetAnim(instance, 0);
        if (tree == null) throw new GscTrapException(address, "getanimcurrframecount on an entity without an animation tree: retail reads a null tree.");
        if (ScriptEntry(instance, world, value, 1, address) is not { } parts) return;
        uint info = tree.XAnimGetInfoIndex(value & 0xffff);
        float time = info != 0 ? tree.Pool[info].CurrentAnimTime : 0.0f;
        GscVm.Scr_AddInt(instance, (int)((float)parts.NumFrames * time));
    }

    // gScrAnimPub.xanim_lookup[user][value >> 16].anims->entries[value & 0xffff].parts, after the "non-primitive" error.
    static T6XAnimParts? ScriptEntry(GscInstance instance, T6ClientScriptWorld world, uint value, uint user, uint address)
    {
        uint treeIndex = value >> 16, anim = value & 0xffff;
        if (treeIndex > 0x7f || instance.gScrAnimPub.xanim_lookup[user][treeIndex] == 0) throw new GscTrapException(address,
            $"An animation value names tree {treeIndex} of script user {user}, which is not loaded: retail reads a null XAnim_s.");
        var anims = world.ScriptAnims(instance.gScrAnimPub.xanim_lookup[user][treeIndex]);
        if (anim >= anims.Size) throw new GscTrapException(address,
            $"Animation index {anim} is outside script tree '{anims.Name}': retail reads past XAnim_s.entries.");
        if (anims.Entries[anim].NumAnims != 0)
        {
            GscVm.Scr_ParamError(instance, 0, "non-primitive animation has no concept of length");
            return null;
        }
        return anims.Entries[anim].Parts!;
    }

    // ===== t6mp 007c6780 (recovered 00487c10): CScr_SetAnimTime (anim, time) =====
    // Nothing without a tree. The time must lie in [0, 1]; 1 is refused on a looping animation.
    static void SetAnimTime(GscInstance instance, T6ClientScriptWorld world, Cent cent, uint address)
    {
        if (!EntAnimTree(instance, world, cent, address, out var tree) || tree == null) return;
        uint anim = AnimIndex(instance, 0);
        float time = (float)GscVm.Scr_GetFloat(instance, 1);
        if (!(0.0f <= time)) { GscVm.Scr_ParamError(instance, 1, "must be > 0"); return; }
        if (!(time <= 1.0f)) { GscVm.Scr_ParamError(instance, 1, "must be < 1"); return; }
        RequireEntry(tree, anim, address);
        ref T6XAnimEntry entry = ref tree.Anims.Entries[anim];
        if (entry.NumAnims != 0 && (entry.Flags & 3) == 0)
        {
            GscVm.Scr_ParamError(instance, 0, "not a timed animation");
            return;
        }
        if (time == 1.0f && (entry.NumAnims == 0 ? entry.Parts!.Loop : (entry.Flags & 1) != 0))
        {
            GscVm.Scr_ParamError(instance, 1, "cannot set time 1 on looping animation");
            return;
        }
        tree.XAnimSetTime(anim, time);
        world.NoteCGameModelMutation();
    }

    // ===== t6mp 007c6920 / 007c69e0 (recovered 00487dc0 / 00487e90): CScr_SetEntityAnimRate, CScr_GetEntityAnimRate =====
    // cg_per_ent_anim_rate[entnum] exists in Zombies only (BG_GetCAnimSpeed 00831950); elsewhere the rate is checked
    // and dropped, and reads 1.
    static void SetEntityAnimRate(GscInstance instance, scr_entref_t reference)
    {
        if (reference.classnum != 0) { GscVm.Scr_Error(instance, "not an entity", false); return; }
        T6ClientScriptWorld? zombieWorld = null;
        if ((instance.host!.sSessionModeState & 0x10) != 0)
        {
            zombieWorld = T6ClientEntityQueryBuiltins.World(instance, 0x007c6920);
            zombieWorld.RequireAnimRateLocalClient(reference.entnum);
        }
        float rate = (float)GscVm.Scr_GetFloat(instance, 0);
        if (rate < 0.0f) { GscVm.Scr_ParamError(instance, 0, "must be > 0"); return; }
        if (rate > 1.0f) { GscVm.Scr_ParamError(instance, 0, "must be < 1"); return; }
        zombieWorld?.EntityAnimRates.SetClient(reference.entnum, rate);
    }

    static void GetEntityAnimRate(GscInstance instance, scr_entref_t reference)
    {
        if (reference.classnum != 0) { GscVm.Scr_Error(instance, "not an entity", false); return; }
        float rate = 1;
        if ((instance.host!.sSessionModeState & 0x10) != 0)
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007c69e0);
            world.RequireAnimRateLocalClient(reference.entnum);
            rate = world.EntityAnimRates.Client(reference.entnum);
        }
        GscVm.Scr_AddFloat(instance, rate);
    }

    static void SetupAnimSpeedCallbacks(GscInstance instance)
    {
        var world = T6ClientEntityQueryBuiltins.World(instance, 0x007ce200);
        string Text(uint index) => System.Text.Encoding.Latin1.GetString(instance.sl.SL_ConvertToString(GscVm.Scr_GetConstString(instance, index)));
        int set = world.ClientFields.Fields.GetClientFieldSetFromSetName(Text(0));
        int count = GscVm.Scr_GetInt(instance, 1);
        for (int index = 0; index < count; ++index)
        {
            var field = world.ClientFields.Fields.GetClientField(set, Text((uint)index + 2));
            if (field != null)
                world.FieldCallbacks.RegisterNativeCallback(field, item => world.EntityAnimRates.SetClient(item.Entity,
                    BitConverter.UInt32BitsToSingle(item.NewValue)));
        }
    }

    // ===== t6mp 00438560 (recovered 00477870): CScr_GetAnimLength (anim): numframes / framerate, in seconds =====
    static void GetAnimLength(GscInstance instance)
    {
        var world = T6ClientEntityQueryBuiltins.World(instance, 0x00438560);
        // XAnimGetLength (004b57e0): fild numframes, fdiv framerate, stored as a float.
        if (ScriptEntry(instance, world, GscVm.Scr_GetAnim(instance, 0), 0, 0x00438560) is { } parts)
            GscVm.Scr_AddFloat(instance, (float)((double)parts.NumFrames / parts.Framerate));
    }

    // ===== t6mp 007cdad0 (recovered 00490f00) / t6zm 007cd050: CScr_ScriptMoversUseAnimTree (animtree) =====
    // t6zm: Scr_GetAnimTree(CLIENT, 0, user 0) then 0042ae40, which appends the tree to the thread's bgs script-model tree
    // list (bgs +8, count at *(bgs +0xc)) in authored order, duplicates kept. During CG_Init the thread's bgs is the
    // cgame's (CG_Init stores it at TLS +0x1a50), so the list is the client's. The t6mp body reads only the parameter.
    static void ScriptModelsUseAnimTree(GscInstance instance)
    {
        uint tree = GscVm.Scr_GetAnimTree(instance, 0, 0);
        if ((instance.host!.sSessionModeState & 0x10) != 0)
            T6ClientEntityQueryBuiltins.World(instance, 0x007cd050).AddScriptModelAnimTree(tree);
    }
}
