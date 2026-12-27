using T6.Content.Hks;
using static T6.Content.Hks.Hks;
using static T6.Content.Lui.LuiRenderFields;

namespace T6.Content.Lui;

// ============================================================================
// LUI animation states (retail t6mp LUI.obj): the AnimationState pool allocation, reading an animation-state table
// into a state, beginning, interpolating and completing an element's animation. C# transcription of the
// BlackOps2 reconstruction's modules/lui_pc/lui_anim.cpp (unit S7-ELEMENT-CORE; t6mp addresses in every banner).
//
// An element animates from prevAnimationState (+0xe8, a snapshot of the element taken when the animation begins)
// to currentAnimationState (+0xec, the target), over animationDuration (+0x104) milliseconds counted down in
// animationTimeLeft (+0x100); the flags word of each state says which fields it carries.
// ============================================================================

internal static partial class Lui
{
    const int AS_Size = HL.LUIAnimationState.Size;

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00619250: LUIPool<LUIAnimationState, 0xf00>::Allocate (thiscall pool in ECX). The handle userdata
    // {index, generation} is pushed on L; the generation floor is 0xf01.
    // ---------------------------------------------------------------------------------------------------------
    public static uint LUIPool_AnimationState_Allocate(uint pool, uint L)
    {
        const int N = 0xf00;
        ushort idx = U16(pool, HL.LUIAnimationStatePool.freeHead);
        if (idx >= N)
            return 0;
        ushort generation = U16(pool, HL.LUIAnimationStatePool.generation);
        SetU16(pool, HL.LUIAnimationStatePool.freeHead, U16(pool, HL.LUIAnimationStatePool.next + idx * 2));
        SetU16(pool, HL.LUIAnimationStatePool.next + idx * 2, generation);
        uint handle = hksi_lua_newuserdata(L, 4);
        SetU16(handle, 0, idx);
        SetU16(handle, 2, generation);
        ushort gen = (ushort)(generation + 1);
        SetU16(pool, HL.LUIAnimationStatePool.generation, gen < 0xf01 ? (ushort)0xf01 : gen);
        return pool + HL.LUIAnimationStatePool.data + (uint)(idx * AS_Size);
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 006c6200: the same Allocate for the extra frontend animation-state pool (0xe40 entries; descriptive).
    // The handle's index is idx + 0xf00 and the generation floor is 0xe41.
    // ---------------------------------------------------------------------------------------------------------
    public static uint LUIPool_AnimationState_AllocateExtra(uint pool, uint L)
    {
        const int N = 0xe40;
        ushort idx = U16(pool, HL.LUIExtraAnimationStatePool.freeHead);
        if (idx >= N)
            return 0;
        ushort generation = U16(pool, HL.LUIExtraAnimationStatePool.generation);
        SetU16(pool, HL.LUIExtraAnimationStatePool.freeHead, U16(pool, HL.LUIExtraAnimationStatePool.next + idx * 2));
        SetU16(pool, HL.LUIExtraAnimationStatePool.next + idx * 2, generation);
        uint handle = hksi_lua_newuserdata(L, 4);
        SetU16(handle, 0, (ushort)(idx + 0xf00));
        SetU16(handle, 2, generation);
        ushort gen = (ushort)(generation + 1);
        SetU16(pool, HL.LUIExtraAnimationStatePool.generation, gen < 0xe41 ? (ushort)0xe41 : gen);
        return pool + HL.LUIExtraAnimationStatePool.data + (uint)(idx * AS_Size);
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 0096a130: allocate an animation state (descriptive; L in ESI). Main pool, extra pool; on the first
    // failure log and run three full collections, on the second Com_Error(ERR_FATAL, "Failed to allocate from
    // state pool").
    // ---------------------------------------------------------------------------------------------------------
    public static uint LUI_AllocAnimationState_desc(uint L)
    {
        int attempt = 0;
        uint state;
        do
        {
            state = LUIPool_AnimationState_Allocate(T6_LUI_animationStatePool, L);
            if (state != 0)
                return state;
            if (LUI_extraAnimationStatePool != 0)
            {
                state = LUIPool_AnimationState_AllocateExtra(LUI_extraAnimationStatePool, L);
                if (state != 0)
                    return state;
            }
            if (attempt == 0)
            {
                LUI_Interface_HKSLog("%s"u8, HksPrintfArg.Str("LUI WARNING: Pool full. Collecting garbage...\n"u8));
                hks_lua_gc(L, 2, 0);
                hks_lua_gc(L, 2, 0);
                hks_lua_gc(L, 2, 0);
            }
            else
            {
                Com_Error(ERR_FATAL, "Failed to allocate from state pool");
            }
            attempt++;
        } while (attempt < 2);
        return state;
    }

    // The inline "new AnimationState" block shared by 0096abd0, 0096b960 and 0096df20: count it, default material /
    // font, ui3DWindow = -1, and set the "AnimationState" metatable (luaL_getmetatable 006e7b40 + setmetatable
    // 00556de0) on the userdata the allocation pushed.
    public static void LUI_InitNewAnimationState(uint state, uint L)
    {
        LUI_animationStateCount++;
        SetU(state, HL.LUIAnimationState.material, LUI_CoD_whiteMaterial_desc);
        SetU(state, HL.LUIAnimationState.font, LUI_CoD_defaultFont_desc);
        SetI(state, HL.LUIAnimationState.ui3DWindow, -1);
        HksObject reg = getobj(L_G(L) + HL.global_State.registry);
        LUI_PushStringOrNil(L, LUI_animationStateTypeName_desc);
        LUI_GetTableReplaceKey(L, reg);
        uint top = L_top(L);
        if (L_stackBase(L) <= top - 16)
        {
            hks_setmetatable(L, top - 16, top - 8);
            L_settop(L, L_top(L) - 8);
        }
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 0096abd0: LUI::LUI_NewAnimationState (copy source in EAX: allocate, the new-state block, memcpy 0xc8
    // bytes from the source when there is one (registryRef included), then when keepReference registryRef =
    // luaL_ref(REGISTRY), which pops the userdata). Returns 0 when the allocation failed.
    // ---------------------------------------------------------------------------------------------------------
    public static uint LUI_NewAnimationState(uint copyFrom, bool keepReference, uint L)
    {
        uint state = LUI_AllocAnimationState_desc(L);
        if (state == 0)
            return 0;
        LUI_InitNewAnimationState(state, L);
        if (copyFrom != 0)
            HksVm.Current.Memory.Copy(state, copyFrom, AS_Size);
        if (keepReference)
            SetI(state, HL.LUIAnimationState.registryRef, hksi_luaL_ref(L, HKS_REGISTRYINDEX));
        return state;
    }

    // lua_getfield (004fc490) then the "present" test of 0096ac70: the value is below base (index resolution quirk)
    // or not nil.
    static bool LUIAnim_StateField(uint L, int idx, ReadOnlySpan<byte> key)
    {
        hks_getfield(L, idx, key);
        uint o = L_top(L) - 8;
        return o < L_stackBase(L) || (getobj(o).t & 0xf) != HKS_TNIL;
    }

    // tonumber of the top slot, 0 when it lies below base.
    static float LUIAnim_TopNumber(uint L)
    {
        uint o = L_top(L) - 8;
        return o >= L_stackBase(L) ? hks_tonumber_obj(L, o) : 0.0f;
    }

    // toboolean of the top slot, false when it lies below base.
    static bool LUIAnim_TopTruthy(uint L)
    {
        uint o = L_top(L) - 8;
        return o >= L_stackBase(L) && LUI_ObjTruthy(o);
    }

    // t6mp 00660940 on index -1: lua_tointeger (tonumber, then _ftol2_sse, a truncation); 0 below base.
    static int LUIAnim_TopInteger(uint L)
    {
        uint o = L_top(L) - 8;
        return o >= L_stackBase(L) ? hks_ftoi_trunc(hks_tonumber_obj(L, o)) : 0;
    }

    static void LUIAnim_Pop(uint L) => L_settop(L, L_top(L) - 8);

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00969010: LUI::LUI_GetVec4FromStack (for i = 1..4, rawgeti(top-1, i) (005a3f50) pushed, tonumber (0
    // below base), pop). 005a3f50 passes the slot's value word to 0054b8f0 as a table with no type test.
    // ---------------------------------------------------------------------------------------------------------
    public static void LUI_GetVec4FromStack(uint outVec, uint L)
    {
        int i = 0;
        int n;
        do
        {
            uint top = L_top(L);
            uint t = top - 8;
            n = i + 1;
            setobj(top, hksH_getint(getobj(t).v, (uint)n));
            L_settop(L, top + 8);
            float f = top >= L_stackBase(L) ? hks_tonumber_obj(L, top) : 0.0f;
            L_settop(L, L_top(L) - 8);
            SetF(outVec, i * 4, f);
            i++;
        } while (n < 4);
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 0096ac70: LUI::LUI_GetAnimationStateFromStack (L in EAX, state in EDI; idx on the stack). flags = 0,
    // then one getfield per key in this order, each present key setting its flag bit: left/leftAnchor/right/
    // rightAnchor (0x40), top/topAnchor/bottom/bottomAnchor (0x80), zoom, xRot, yRot, zRot, scale (stored - 1),
    // red, green, blue, alpha, alphaMultiplier (both alpha), spacing, shaderVector0..5 (the vec4 read), material
    // (pointer), font (touserdata), alignment and ui3DWindow (tointeger). The anchor keys are read only when their
    // coordinate is present. From shaderVector5 on retail tests with lua_isnil(-1) (005bb770).
    // ---------------------------------------------------------------------------------------------------------
    public static void LUI_GetAnimationStateFromStack(uint state, int idx, uint L)
    {
        const int S_flags = HL.LUIAnimationState.flags, S_anchors = HL.LUIAnimationState.anchors;
        void Or(uint bit) => SetU(state, S_flags, U(state, S_flags) | bit);
        void Anchor(uint bit, bool on) =>
            SetU(state, S_anchors, U(state, S_anchors) ^ ((U(state, S_anchors) ^ (on ? bit : 0u)) & bit));

        SetU(state, S_flags, 0);
        if (LUIAnim_StateField(L, idx, "left"u8))
        {
            Or(LUI_ANIM_LEFT_RIGHT);
            SetF(state, HL.LUIAnimationState.left, LUIAnim_TopNumber(L));
            LUIAnim_Pop(L);
            hks_getfield(L, idx, "leftAnchor"u8);
            Anchor(1, LUIAnim_TopTruthy(L));
            LUIAnim_Pop(L);
            hks_getfield(L, idx, "right"u8);
            SetF(state, HL.LUIAnimationState.right, LUIAnim_TopNumber(L));
            LUIAnim_Pop(L);
            hks_getfield(L, idx, "rightAnchor"u8);
            Anchor(4, LUIAnim_TopTruthy(L));
        }
        LUIAnim_Pop(L);
        if (LUIAnim_StateField(L, idx, "top"u8))
        {
            Or(LUI_ANIM_TOP_BOTTOM);
            SetF(state, HL.LUIAnimationState.top, LUIAnim_TopNumber(L));
            LUIAnim_Pop(L);
            hks_getfield(L, idx, "topAnchor"u8);
            Anchor(2, LUIAnim_TopTruthy(L));
            LUIAnim_Pop(L);
            hks_getfield(L, idx, "bottom"u8);
            SetF(state, HL.LUIAnimationState.bottom, LUIAnim_TopNumber(L));
            LUIAnim_Pop(L);
            hks_getfield(L, idx, "bottomAnchor"u8);
            Anchor(8, LUIAnim_TopTruthy(L));
        }
        LUIAnim_Pop(L);

        void Scalar(ReadOnlySpan<byte> key, uint bit, int offset, float bias)
        {
            if (LUIAnim_StateField(L, idx, key))
            {
                Or(bit);
                SetF(state, offset, LUIAnim_TopNumber(L) - bias);
            }
            LUIAnim_Pop(L);
        }

        // "scale" stores the value - 1; every other scalar is stored as read (x - 0.0f == x for every float but -0,
        // and -0 - 0 is -0: exact).
        if (LUIAnim_StateField(L, idx, "zoom"u8)) { Or(LUI_ANIM_ZOOM); SetF(state, HL.LUIAnimationState.zoom, LUIAnim_TopNumber(L)); }
        LUIAnim_Pop(L);
        if (LUIAnim_StateField(L, idx, "xRot"u8)) { Or(LUI_ANIM_XROT); SetF(state, HL.LUIAnimationState.xRot, LUIAnim_TopNumber(L)); }
        LUIAnim_Pop(L);
        if (LUIAnim_StateField(L, idx, "yRot"u8)) { Or(LUI_ANIM_YROT); SetF(state, HL.LUIAnimationState.yRot, LUIAnim_TopNumber(L)); }
        LUIAnim_Pop(L);
        if (LUIAnim_StateField(L, idx, "zRot"u8)) { Or(LUI_ANIM_ZROT); SetF(state, HL.LUIAnimationState.zRot, LUIAnim_TopNumber(L)); }
        LUIAnim_Pop(L);
        Scalar("scale"u8, LUI_ANIM_SCALE, HL.LUIAnimationState.scale, 1.0f);
        if (LUIAnim_StateField(L, idx, "red"u8)) { Or(LUI_ANIM_RED); SetF(state, HL.LUIAnimationState.red, LUIAnim_TopNumber(L)); }
        LUIAnim_Pop(L);
        if (LUIAnim_StateField(L, idx, "green"u8)) { Or(LUI_ANIM_GREEN); SetF(state, HL.LUIAnimationState.green, LUIAnim_TopNumber(L)); }
        LUIAnim_Pop(L);
        if (LUIAnim_StateField(L, idx, "blue"u8)) { Or(LUI_ANIM_BLUE); SetF(state, HL.LUIAnimationState.blue, LUIAnim_TopNumber(L)); }
        LUIAnim_Pop(L);
        if (LUIAnim_StateField(L, idx, "alpha"u8)) { Or(LUI_ANIM_ALPHA); SetF(state, HL.LUIAnimationState.alpha, LUIAnim_TopNumber(L)); }
        LUIAnim_Pop(L);
        if (LUIAnim_StateField(L, idx, "alphaMultiplier"u8)) { Or(LUI_ANIM_ALPHA); SetF(state, HL.LUIAnimationState.alpha, LUIAnim_TopNumber(L)); }
        LUIAnim_Pop(L);
        if (LUIAnim_StateField(L, idx, "spacing"u8)) { Or(LUI_ANIM_SPACING); SetF(state, HL.LUIAnimationState.spacing, LUIAnim_TopNumber(L)); }
        LUIAnim_Pop(L);
        if (LUIAnim_StateField(L, idx, "shaderVector0"u8)) { Or(0x20000); LUI_GetVec4FromStack(state + HL.LUIAnimationState.shaderVector + 0x00, L); }
        LUIAnim_Pop(L);
        if (LUIAnim_StateField(L, idx, "shaderVector1"u8)) { Or(0x40000); LUI_GetVec4FromStack(state + HL.LUIAnimationState.shaderVector + 0x10, L); }
        LUIAnim_Pop(L);
        if (LUIAnim_StateField(L, idx, "shaderVector2"u8)) { Or(0x80000); LUI_GetVec4FromStack(state + HL.LUIAnimationState.shaderVector + 0x20, L); }
        LUIAnim_Pop(L);
        if (LUIAnim_StateField(L, idx, "shaderVector3"u8)) { Or(0x100000); LUI_GetVec4FromStack(state + HL.LUIAnimationState.shaderVector + 0x30, L); }
        LUIAnim_Pop(L);
        if (LUIAnim_StateField(L, idx, "shaderVector4"u8)) { Or(0x200000); LUI_GetVec4FromStack(state + HL.LUIAnimationState.shaderVector + 0x40, L); }
        LUIAnim_Pop(L);
        hks_getfield(L, idx, "shaderVector5"u8);
        if (hks_isnil(L, -1) == 0)
        {
            Or(0x400000);
            LUI_GetVec4FromStack(state + HL.LUIAnimationState.shaderVector + 0x50, L);
        }
        LUIAnim_Pop(L);
        hks_getfield(L, idx, "material"u8);
        if (hks_isnil(L, -1) == 0)
        {
            uint o = L_top(L) - 8;
            Or(LUI_ANIM_MATERIAL);
            SetU(state, HL.LUIAnimationState.material, o >= L_stackBase(L) ? LUI_ObjPointer(o) : 0);
        }
        LUIAnim_Pop(L);
        hks_getfield(L, idx, "font"u8);
        if (hks_isnil(L, -1) == 0)
        {
            Or(LUI_ANIM_FONT);
            SetU(state, HL.LUIAnimationState.font, hksi_lua_touserdata(L, -1));
        }
        LUIAnim_Pop(L);
        hks_getfield(L, idx, "alignment"u8);
        if (hks_isnil(L, -1) == 0)
        {
            Or(LUI_ANIM_ALIGNMENT);
            SetI(state, HL.LUIAnimationState.alignment, LUIAnim_TopInteger(L));
        }
        LUIAnim_Pop(L);
        hks_getfield(L, idx, "ui3DWindow"u8);
        if (hks_isnil(L, -1) == 0)
        {
            Or(LUI_ANIM_UI3DWINDOW);
            SetI(state, HL.LUIAnimationState.ui3DWindow, LUIAnim_TopInteger(L));
        }
        LUIAnim_Pop(L);
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 009695f0: LUI::LUIElement_MakeAnimationStateCurrent (state in EAX, element in ECX: flags |= state.flags,
    // then every flagged field copied to the element, anchors bit by bit with their coordinates).
    // ---------------------------------------------------------------------------------------------------------
    public static void LUIElement_MakeAnimationStateCurrent(uint state, uint element)
    {
        uint sf = U(state, HL.LUIAnimationState.flags);
        SetFlags(element, Flags(element) | sf);
        void Anchor(uint bit) =>
            SetAnchors(element, Anchors(element) ^ ((U(state, HL.LUIAnimationState.anchors) ^ Anchors(element)) & bit));
        void Copy(int offset) => SetU(element, offset, U(state, offset));
        if ((sf & LUI_ANIM_LEFT_RIGHT) != 0)
        {
            Copy(HL.LUIElement.left);
            Anchor(1);
            Copy(HL.LUIElement.right);
            Anchor(4);
        }
        if ((sf & LUI_ANIM_TOP_BOTTOM) != 0)
        {
            Copy(HL.LUIElement.top);
            Anchor(2);
            Copy(HL.LUIElement.bottom);
            Anchor(8);
        }
        if ((sf & LUI_ANIM_ZOOM) != 0) Copy(HL.LUIElement.zoom);
        if ((sf & LUI_ANIM_XROT) != 0) Copy(HL.LUIElement.xRot);
        if ((sf & LUI_ANIM_YROT) != 0) Copy(HL.LUIElement.yRot);
        if ((sf & LUI_ANIM_ZROT) != 0) Copy(HL.LUIElement.zRot);
        if ((sf & LUI_ANIM_SCALE) != 0) Copy(HL.LUIElement.scale);
        if ((sf & LUI_ANIM_RED) != 0) Copy(HL.LUIElement.red);
        if ((sf & LUI_ANIM_GREEN) != 0) Copy(HL.LUIElement.green);
        if ((sf & LUI_ANIM_BLUE) != 0) Copy(HL.LUIElement.blue);
        if ((sf & LUI_ANIM_ALPHA) != 0) Copy(HL.LUIElement.alpha);
        if ((sf & LUI_ANIM_SPACING) != 0) Copy(HL.LUIElement.spacing);
        for (int n = 0; n < 6; ++n)
        {
            if ((sf & (0x20000u << n)) != 0)
            {
                int v = HL.LUIElement.shaderVector + n * 0x10;
                Copy(v);
                Copy(v + 4);
                Copy(v + 8);
                Copy(v + 12);
            }
        }
        if ((sf & LUI_ANIM_MATERIAL) != 0) Copy(HL.LUIElement.material);
        if ((sf & LUI_ANIM_FONT) != 0) Copy(HL.LUIElement.font);
        if ((sf & LUI_ANIM_ALIGNMENT) != 0) Copy(HL.LUIElement.alignment);
        if ((sf & LUI_ANIM_UI3DWINDOW) != 0) Copy(HL.LUIElement.ui3DWindow);
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 0096b900: LUI::LUI_LUIElement_BeginAnimation (L in EAX, element in ESI: prevAnimationState = a
    // referenced copy of the element's own first 0xc8 bytes (0096abd0(element, true)), then the target's material,
    // font, alignment and ui3DWindow take effect at once when it carries them).
    // ---------------------------------------------------------------------------------------------------------
    public static void LUI_LUIElement_BeginAnimation(uint L, uint element)
    {
        SetU(element, HL.LUIElement.prevAnimationState, LUI_NewAnimationState(element, true, L));
        uint target = CurState(element);
        uint tf = U(target, HL.LUIAnimationState.flags);
        if ((tf & LUI_ANIM_MATERIAL) != 0)
            SetU(element, HL.LUIElement.material, U(target, HL.LUIAnimationState.material));
        if ((tf & LUI_ANIM_FONT) != 0)
            SetU(element, HL.LUIElement.font, U(target, HL.LUIAnimationState.font));
        if ((tf & LUI_ANIM_ALIGNMENT) != 0)
            SetU(element, HL.LUIElement.alignment, U(target, HL.LUIAnimationState.alignment));
        if ((tf & LUI_ANIM_UI3DWINDOW) != 0)
            SetU(element, HL.LUIElement.ui3DWindow, U(target, HL.LUIAnimationState.ui3DWindow));
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 0096d9a0: LUI::LUIElement_CompleteAnimation (element in EAX, L in ESI: make the target current, release
    // both states' registry refs, the TU11 fix (dvar tu11_luiCompleteAnimationFix: also zero the time left and
    // duration), then the "transition_complete_<name>" event: the name is registry[animationNameRef] (released
    // afterwards), the handler is element.m_eventHandlers[event name], called as handler(element, {name, lateness =
    // -timeLeft, interrupted = true when interrupted}) through pcall(2, 0, 0) and LUI_Error("Error processing
    // event"). The name is formatted with the 0041aa60 snprintf into a 64-byte buffer (_vsnprintf + terminator).
    // ---------------------------------------------------------------------------------------------------------
    public static void LUIElement_CompleteAnimation(uint element, uint L, bool interrupted)
    {
        LUIElement_MakeAnimationStateCurrent(CurState(element), element);
        if (PrevState(element) != 0)
        {
            hksi_luaL_unref(L, HKS_REGISTRYINDEX, I(PrevState(element), HL.LUIAnimationState.registryRef));
            SetU(element, HL.LUIElement.prevAnimationState, 0);
        }
        hksi_luaL_unref(L, HKS_REGISTRYINDEX, I(CurState(element), HL.LUIAnimationState.registryRef));
        int lateness = I(element, HL.LUIElement.animationTimeLeft);
        SetU(element, HL.LUIElement.currentAnimationState, 0);
        if (LuiDvarBool("tu11_luiCompleteAnimationFix"u8))
        {
            SetI(element, HL.LUIElement.animationDuration, 0);
            SetI(element, HL.LUIElement.animationTimeLeft, 0);
        }
        uint top = LUI_PushRegistryRef(L, I(element, HL.LUIElement.animationNameRef));
        uint name = top >= L_stackBase(L) ? hks_tolstring(L, top, out _) : 0;
        byte[] buffer = LUIAnim_TransitionEventName(name);
        L_settop(L, L_top(L) - 8);
        hksi_luaL_unref(L, HKS_REGISTRYINDEX, I(element, HL.LUIElement.animationNameRef));
        SetI(element, HL.LUIElement.animationNameRef, -2);
        LUI_PutElementOnTopOfStack(element, L);
        HksObject t = getobj(L_top(L) - 8);
        hks_pushlstring(L, "m_eventHandlers"u8);
        LUI_GetTableReplaceKey(L, t);
        t = getobj(L_top(L) - 8);
        hks_pushlstring(L, buffer);
        LUI_GetTableReplaceKey(L, t);
        uint handler = L_top(L) - 8;
        if (handler < L_stackBase(L) || (getobj(handler).t & 0xf) != HKS_TNIL)
        {
            setobj(handler + 8, getobj(handler - 16));
            L_settop(L, handler + 16);
            hks_createtable(L, 0, 0);
            LUI_SetTableString("name"u8, buffer, L);
            L_push(L, HksObject.Number((float)-lateness));
            hks_setfield(L, -2, "lateness"u8);
            if (interrupted)
            {
                L_push(L, HksObject.Bool(true));
                hks_setfield(L, -2, "interrupted"u8);
            }
            if (hksi_lua_pcall(L, 2, 0, 0) != 0)
                LUI_Error("Error processing event"u8, L);
            L_settop(L, L_top(L) - 16);
            LUI_eventCount++;
        }
        else
        {
            L_settop(L, L_top(L) - 24);
        }
    }

    // _snprintf(buffer, 0x40, "transition_complete_%s", name); buffer[0x3f] = 0 (MSVC: a null %s prints "(null)";
    // the result is cut at 63 bytes).
    static byte[] LUIAnim_TransitionEventName(uint name)
    {
        ReadOnlySpan<byte> prefix = "transition_complete_"u8;
        ReadOnlySpan<byte> text = name != 0 ? HksVm.Current.Memory.CString(name) : "(null)"u8;
        int n = Math.Min(prefix.Length + text.Length, 0x3f);
        var buffer = new byte[n];
        prefix[..Math.Min(prefix.Length, n)].CopyTo(buffer);
        if (n > prefix.Length)
            text[..(n - prefix.Length)].CopyTo(buffer.AsSpan(prefix.Length));
        return buffer;
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00968360: LUI::LUIElement_CalculateAnimationFraction (element in ECX: count the time left down by delta,
    // fraction = 1 - left / duration (cvtsi2ss, divss), clamped to 1, eased with (sinf(f * pi + 3pi/2) + 1) * 0.5
    // when ease-in and f < 0.5 or ease-out and f > 0.5; 1.0 when no time is left). Constants: 00bf48ec pi,
    // 00bfa4b0 4.712389, 00bd2234 0.5. sinf is __libm_sse2_sinf (single precision).
    // ---------------------------------------------------------------------------------------------------------
    public static float LUIElement_CalculateAnimationFraction(uint element, int deltaMs)
    {
        int left = I(element, HL.LUIElement.animationTimeLeft);
        float f = 1.0f;
        if (left > 0)
        {
            left -= deltaMs;
            f = 1.0f - (float)left / (float)I(element, HL.LUIElement.animationDuration);
            SetI(element, HL.LUIElement.animationTimeLeft, left);
            if (f > 1.0f)
                f = 1.0f;
            uint flags = Flags(element);
            if (((flags & LUI_FLAG_EASE_IN) != 0 && 0.5f > f) || ((flags & LUI_FLAG_EASE_OUT) != 0 && f > 0.5f))
                f = (LUI_sse2_sinf(f * 3.14159274f + 4.71238899f) + 1.0f) * 0.5f;
        }
        return f;
    }

    /// <summary>
    /// __libm_sse2_sinf (the MSVC CRT's SSE2 single-precision sine): the double-precision sine of the float
    /// argument rounded to float (the CRT evaluates the polynomial in double and rounds once; for the arguments
    /// LUI passes, [3pi/2, 5pi/2], this is the correctly rounded float).
    /// </summary>
    public static float LUI_sse2_sinf(float x) => (float)Math.Sin(x);

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00969070: LUI::LUIElement_InterpolateAnimation (element in EAX, fraction in XMM0: blend the fields both
    // states carry (flags ANDed); the global rectangle lerps prev * (1 - f) + target * f, or takes prev's when a
    // side is not animated; the scalars likewise; the shader vectors as (target - prev) * f + prev).
    // ---------------------------------------------------------------------------------------------------------
    public static void LUIElement_InterpolateAnimation(uint element, float f)
    {
        uint a = PrevState(element);
        uint b = CurState(element);
        uint common = U(a, HL.LUIAnimationState.flags) & U(b, HL.LUIAnimationState.flags);
        float g = 1.0f - f;
        void Lerp(int off) => SetF(element, off, F(a, off) * g + F(b, off) * f);
        void Take(int off) => SetF(element, off, F(a, off));
        if ((common & LUI_ANIM_LEFT_RIGHT) == 0)
        {
            Take(HL.LUIElement.globalLeft);
            Take(HL.LUIElement.globalRight);
        }
        else
        {
            Lerp(HL.LUIElement.globalLeft);
            Lerp(HL.LUIElement.globalRight);
        }
        if ((common & LUI_ANIM_TOP_BOTTOM) != 0)
        {
            Lerp(HL.LUIElement.globalTop);
            Lerp(HL.LUIElement.globalBottom);
        }
        else
        {
            Take(HL.LUIElement.globalTop);
            Take(HL.LUIElement.globalBottom);
        }
        if ((common & LUI_ANIM_ZOOM) != 0) Lerp(HL.LUIElement.zoom);
        if ((common & LUI_ANIM_XROT) != 0) Lerp(HL.LUIElement.xRot);
        if ((common & LUI_ANIM_YROT) != 0) Lerp(HL.LUIElement.yRot);
        if ((common & LUI_ANIM_ZROT) != 0) Lerp(HL.LUIElement.zRot);
        if ((common & LUI_ANIM_SCALE) != 0) Lerp(HL.LUIElement.scale);
        if ((common & LUI_ANIM_RED) != 0) Lerp(HL.LUIElement.red);
        if ((common & LUI_ANIM_GREEN) != 0) Lerp(HL.LUIElement.green);
        if ((common & LUI_ANIM_BLUE) != 0) Lerp(HL.LUIElement.blue);
        if ((common & LUI_ANIM_ALPHA) != 0) Lerp(HL.LUIElement.alpha);
        if ((common & LUI_ANIM_SPACING) != 0) Lerp(HL.LUIElement.spacing);
        for (int n = 0; n < 6; ++n)
        {
            if ((common & (0x20000u << n)) != 0)
            {
                a = PrevState(element);
                b = CurState(element);
                for (int k = 0; k < 4; ++k)
                {
                    int off = HL.LUIElement.shaderVector + n * 0x10 + k * 4;
                    SetF(element, off, (F(b, off) - F(a, off)) * f + F(a, off));
                }
            }
        }
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00573230: LUI::LUIElement_CalculateCurrentAnimationState (the fraction 00968360 inlined: the delta is the
    // game-time one when anchors bit 4 is set, else the real-time one; a fraction below 1 interpolates (tail jump to
    // 00969070), otherwise the animation completes (0096d9a0, not interrupted) and the element's own global
    // rectangle is recomputed (006c3b10(element, element))).
    // ---------------------------------------------------------------------------------------------------------
    public static void LUIElement_CalculateCurrentAnimationState(uint element, int gameDeltaMs, int realDeltaMs, uint L)
    {
        int delta = (Anchors(element) & 0x10) != 0 ? gameDeltaMs : realDeltaMs;
        if (I(element, HL.LUIElement.animationTimeLeft) > 0)
        {
            float f = LUIElement_CalculateAnimationFraction(element, delta);
            if (1.0f > f)
            {
                LUIElement_InterpolateAnimation(element, f);
                return;
            }
        }
        LUIElement_CompleteAnimation(element, L, false);
        LUIElement_CalculateGlobalRectangle(element, element);
    }
}
