using T6.Content.Hks;
using static T6.Content.Hks.Hks;
using static T6.Content.Lui.LuiRenderFields;

namespace T6.Content.Lui;

// ============================================================================
// The LUI quad cache (retail t6mp LUI_CoD.obj): the "UIQuadCache" userdata an element keeps its transformed quads
// in, so a frame whose layout did not change replays them instead of rebuilding them. C# transcription of the
// BlackOps2 reconstruction's modules/lui_pc/lui_quadcache.cpp (unit S7-RENDER; t6mp addresses in every banner).
//
// A cache chain: an element's cache (LUIElement +0xf0 registry ref, +0xf4 the payload) holds the glyph quads of its
// text; each inline icon of the text (^B / ^H / ^I) gets its own cache, referenced from the previous cache's
// nextRef, because an icon has its own material. Only the element's cache has the "UIQuadCache" metatable (and so
// the __gc below); the chained caches are plain userdata kept alive by the registry refs, and __gc of the head
// unrefs the rest of the chain. The payload is LUI_UIQuadCache (0x18 bytes) followed by quadCount * 0x30 xyz,
// quadCount * 0x20 st and quadCount * 4 colours.
// ============================================================================

internal static partial class Lui
{
    /// <summary>t6mp 0096e2f0: the "UIQuadCache".__gc C function LUI_CoD_Init registers.</summary>
    public const uint T6_LUI_CoD_LuaCall_QuadCache_GC = 0x0096e2f0;

    // The payload of a userdata / light userdata slot, 0 for anything else (the inline sequence after every
    // 005a3f50 in this file: tag 7 -> value + 0x10, tag 2 -> value).
    static uint LUI_QuadCacheFromObject(HksObject o)
    {
        if ((o.t & 0xf) == HKS_TUSERDATA)
            return o.v + 0x10;
        if ((o.t & 0xf) == HKS_TLIGHTUSERDATA)
            return o.v;
        return 0;
    }

    // registry[ref] pushed (005a3f50(L, &g->registry, ref, top)), read back and popped: the shared tail of
    // 0096e1f0 / 0096e250 / 0096e9c0.
    static uint LUI_QuadCacheFromRegistry(uint L, int reference)
    {
        uint top = LUI_PushRegistryRef(L, reference);
        uint cache = top < L_stackBase(L) ? 0 : LUI_QuadCacheFromObject(getobj(top));
        L_settop(L, L_top(L) - 8);
        return cache;
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 0096e1f0: LUI::LUI_CoD_GetNextQuadCache (cache in EAX, L in ESI). The next cache of a chain, or 0.
    // ---------------------------------------------------------------------------------------------------------
    public static uint LUI_CoD_GetNextQuadCache(uint L, uint cache)
    {
        if (cache == 0 || QcNextRef(cache) == -2)
            return 0;
        return LUI_QuadCacheFromRegistry(L, QcNextRef(cache));
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 0096e250: LUI::LUI_CoD_UnrefQuadCacheChain (L in EAX). Releases every ref after `cache`: each cache's
    // nextRef is unref'd and set to LUA_NOREF, walking with the (inlined) GetNextQuadCache.
    // ---------------------------------------------------------------------------------------------------------
    public static void LUI_CoD_UnrefQuadCacheChain(uint L, uint cache)
    {
        uint next = LUI_CoD_GetNextQuadCache(L, cache);
        while (next != 0)
        {
            hksi_luaL_unref(L, HKS_REGISTRYINDEX, QcNextRef(cache));
            SetQcNextRef(cache, -2);
            cache = next;
            if (QcNextRef(next) == -2)
                return;
            next = LUI_QuadCacheFromRegistry(L, QcNextRef(next));
        }
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 0096e2f0: LUI::LUI_CoD_LuaCall_QuadCache_GC (the "UIQuadCache".__gc). When LUI is up, uncount the cache
    // (count, and bytes 0x18 + quadCount * 0x54) and release the chain behind it. The argument is read without a
    // type check, as in retail (__gc always has its argument).
    // ---------------------------------------------------------------------------------------------------------
    public static int LUI_CoD_LuaCall_QuadCache_GC(uint L)
    {
        if (LUI_initialized == 0)
            return 0;
        uint cache = L_stackBase(L) < L_top(L) ? LUI_QuadCacheFromObject(getobj(L_stackBase(L))) : 0;
        if (cache == 0)
            throw new HksTrapException(T6_LUI_CoD_LuaCall_QuadCache_GC, "UIQuadCache.__gc on a null cache (retail faults)");
        LUI_quadCacheCount = LUI_quadCacheCount - 1;
        LUI_quadCacheBytes = LUI_quadCacheBytes + (-0x18 - QcCount(cache) * 0x54);
        LUI_CoD_UnrefQuadCacheChain(L, cache);
        return 0;
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 0096e9c0: LUI::LUI_CoD_DrawFromCache (cache in EAX, L in EDI). Replays a chain: one R_AddCmdDrawUIQuads
    // per non-empty cache with the current stencil value.
    // ---------------------------------------------------------------------------------------------------------
    public static void LUI_CoD_DrawFromCache(uint L, uint cache)
    {
        while (cache != 0)
        {
            short n = QcCount(cache);
            if (n > 0)
            {
                R_AddCmdDrawUIQuads(U(cache, HL.LUI_UIQuadCache.material), n,
                                    Floats(U(cache, HL.LUI_UIQuadCache.xyz), n * 12),
                                    Floats(U(cache, HL.LUI_UIQuadCache.st), n * 8),
                                    Uints(U(cache, HL.LUI_UIQuadCache.colors), n), LUI_CoD_stencilValue_desc);
            }
            if (QcNextRef(cache) == -2)
                return;
            cache = LUI_QuadCacheFromRegistry(L, QcNextRef(cache));
        }
    }

    // t6mp 006e7b40: luaL_getmetatable (descriptive): registry[tname] pushed through the API gettable (006191f0),
    // a nil key for a null name.
    static void LUI_QuadCache_GetMetatable(uint L, ReadOnlySpan<byte> tname)
    {
        HksObject reg = getobj(L_G(L) + HL.global_State.registry);
        hks_pushlstring(L, tname);
        HksObject key = getobj(L_top(L) - 8);
        setobj(L_top(L) - 8, hks_gettable(L, reg.t, reg.v, key.t, key.v));
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 0096ea70: LUI::LUI_CoD_CacheQuads (existing cache in EAX, the chain parent last). Reuses `existing` when
    // it has room for quadCount quads, else allocates a new userdata (counted in LUI_quadCacheCount / Bytes),
    // keeping the existing cache's nextRef:
    //   * parent == 0: the element's own cache. It gets the "UIQuadCache" metatable (when the userdata slot is at
    //     or above base) and replaces the element's registry ref (+0xf0) and pointer (+0xf4); its nextRef is reset.
    //   * else: a chained (icon) cache, referenced from parent->nextRef (the old ref is released only when an
    //     existing cache was replaced).
    // Then the three arrays are laid out after the header, the material set, the dirty flag cleared, and each
    // non-null source copied in (sources are passed as spans; an empty span is the null source).
    // ---------------------------------------------------------------------------------------------------------
    public static uint LUI_CoD_CacheQuads(uint element, uint L, short quadCount, ReadOnlySpan<float> xyz,
                                          ReadOnlySpan<float> st, ReadOnlySpan<uint> colors, uint material,
                                          uint parent, uint existing)
    {
        uint cache = existing;
        if (existing == 0 || QcCount(existing) < quadCount)
        {
            int size = quadCount * 0x54 + 0x18;
            cache = hksi_lua_newuserdata(L, (uint)size);
            LUI_quadCacheCount = LUI_quadCacheCount + 1;
            LUI_quadCacheBytes = LUI_quadCacheBytes + size;
            SetQcNextRef(cache, existing == 0 ? -2 : QcNextRef(existing));
            if (parent == 0)
            {
                LUI_QuadCache_GetMetatable(L, LuiCod.LuiCod.LUI_CoD_quadCacheMetatableName);
                uint top = L_top(L);
                if (L_stackBase(L) <= top - 16)
                {
                    hks_setmetatable(L, top - 16, top - 8);
                    L_settop(L, L_top(L) - 8);
                }
                if (I(element, HL.LUIElement.quadCacheRef) != -2)
                    hksi_luaL_unref(L, HKS_REGISTRYINDEX, I(element, HL.LUIElement.quadCacheRef));
                SetI(element, HL.LUIElement.quadCacheRef, hksi_luaL_ref(L, HKS_REGISTRYINDEX));
                SetU(element, HL.LUIElement.quadCache, cache);
                SetQcNextRef(cache, -2);
            }
            else
            {
                if (existing != 0)
                    hksi_luaL_unref(L, HKS_REGISTRYINDEX, QcNextRef(parent));
                SetQcNextRef(parent, hksi_luaL_ref(L, HKS_REGISTRYINDEX));
            }
        }
        int n = quadCount;
        SetU(cache, HL.LUI_UIQuadCache.st, cache + 0x18 + (uint)(n * 0x30));
        SetU16(cache, HL.LUI_UIQuadCache.quadCount, (ushort)quadCount);
        SetU(cache, HL.LUI_UIQuadCache.colors, cache + 0x18 + (uint)(n * 0x50));
        SetU(cache, HL.LUI_UIQuadCache.xyz, cache + 0x18);
        SetU(cache, HL.LUI_UIQuadCache.material, material);
        SetU8(cache, HL.LUI_UIQuadCache.dirty, 0);
        if (!xyz.IsEmpty)
            System.Runtime.InteropServices.MemoryMarshal.AsBytes(xyz[..(n * 12)]).CopyTo(Bytes(cache + 0x18, n * 0x30));
        if (!st.IsEmpty)
            System.Runtime.InteropServices.MemoryMarshal.AsBytes(st[..(n * 8)]).CopyTo(Bytes(U(cache, HL.LUI_UIQuadCache.st), n * 0x20));
        if (!colors.IsEmpty)
            System.Runtime.InteropServices.MemoryMarshal.AsBytes(colors[..n]).CopyTo(Bytes(U(cache, HL.LUI_UIQuadCache.colors), n * 4));
        return cache;
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00651920: LUI::LUI_Interface_RenderElementIfCached. Outside immediate rendering, an element whose cache
    // exists and is not dirty is replayed (DrawFromCache) and the render walk skips its render callback.
    // ---------------------------------------------------------------------------------------------------------
    public static bool LUI_Interface_RenderElementIfCached(uint element, uint L)
    {
        if (!LUI_IsRenderingImmediately())
        {
            uint cache = QuadCache(element);
            if (cache != 0 && QcDirty(cache) == 0)
            {
                LUI_CoD_DrawFromCache(L, cache);
                return true;
            }
        }
        return false;
    }
}
