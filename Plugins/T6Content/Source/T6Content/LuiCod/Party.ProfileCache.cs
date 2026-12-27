using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The remote user-data cache Party_UpdateProfile reads (the "profile" of every party member, fetched from Demonware
// user storage), transcribed from the decrypted t6mp image. Its state lives at the retail addresses: the 64-entry
// hopscotch table 02f43020 (0x30 each: xuid +0 / +4, controller +8, neighbourhood mask +0xc, home +0x10, last use
// +0x14 (_time64), the four per-type data pointers +0x18..+0x24, +0x28), and the per-type pools of the table
// 01020a60 ({count, stride, array, timeout seconds, free callback}; type 0 = 0x40 x 0x420 at 02f43c20, timeout 900).
// A pool entry's flags (+0x18): bit 1 (2) = the data is ready, set only when the Demonware fetch completes; bit 4
// (0x10) = requested, bit 2 (4) = stale. The cache's read lock (Sys_LockRead 006eca20 -> 006e47e0 on 02f382a8 /
// the unlock 00644600) guards against the Demonware thread; the port runs no such thread.
// ============================================================================
internal static partial class LuiCodParty
{
    public const uint s_userDataCache = 0x02f43020;          // 0x40 x 0x30
    public const uint s_userDataProfilePool = 0x02f43c20;    // type 0: 0x40 x 0x420
    const uint UserDataCacheEnd = 0x02f54420;

    static void UserDataCache_Map_desc(HksMemory mem) =>
        mem.Map(s_userDataCache, UserDataCacheEnd - s_userDataCache, "t6mp .bss 02f43020 user-data cache + profile pool");

    // _time64(0) (00a73f3d), the cache's clock.
    static int Time64_desc() => (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0069d3b0: UserDataCache_Find(controller, xuidLo, xuidHi): home h = (hi ^ lo) & 0x3f. Every bit k of the home
    // entry's mask (+0xc), highest first, names entry (h + k) & 0x3f: controller / xuid equal -> its last use (+0x14) =
    // now, returned; an entry whose home (+0x10) is not h has its bit cleared from the home mask. Not found: the first of
    // the 32 entries from h with a zero xuid, else the least recently used; it gets bit 0 of its own mask cleared, home h,
    // the xuid and controller, last use now, the four pointers and +0x28 zeroed, and bit k set in the home mask.
    // ---------------------------------------------------------------------------------------------------------------
    static uint UserDataCache_Find_desc(int controller, uint lo, uint hi)
    {
        uint h = (hi ^ lo) & 0x3f;
        uint home = s_userDataCache + h * 0x30;
        uint mask = M.U32(home + 0xc);
        while (mask != 0)
        {
            int k = 31 - System.Numerics.BitOperations.LeadingZeroCount(mask);
            uint bit = 1u << k;
            mask &= ~bit;
            uint entry = s_userDataCache + ((uint)(k + h) & 0x3f) * 0x30;
            if (M.I32(entry + 8) == controller && M.U32(entry) == lo && M.U32(entry + 4) == hi)
            {
                M.W32(entry + 0x14, Time64_desc());
                return entry;
            }
            if (M.U32(entry + 0x10) != h)
                M.W32(home + 0xc, M.U32(home + 0xc) & ~bit);
        }
        int slot = -1;
        uint oldest = 0xffffffff;
        for (int k = 0; k < 0x20; ++k)
        {
            uint entry = s_userDataCache + ((uint)(k + h) & 0x3f) * 0x30;
            if ((M.U32(entry) | M.U32(entry + 4)) == 0)
            {
                slot = k;
                break;
            }
            uint used = M.U32(entry + 0x14);
            if (used < oldest)
            {
                slot = k;
                oldest = used;
            }
        }
        uint chosen = s_userDataCache + ((uint)(slot + (int)h) & 0x3f) * 0x30;
        M.W32(chosen + 0xc, M.U32(chosen + 0xc) & 0xfffffffe);
        M.W32(chosen + 0x10, h);
        M.W32(chosen, lo);
        M.W32(chosen + 4, hi);
        M.W32(chosen + 8, controller);
        M.W32(chosen + 0x14, Time64_desc());
        MemZero(chosen + 0x18, 0x10);
        M.W32(chosen + 0x28, 0);
        M.W32(home + 0xc, M.U32(home + 0xc) | (1u << slot));
        return chosen;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00456e40: UserDataCache_Get(controller, lo, hi, type): the cache entry (0069d3b0); its type pointer (+0x18 +
    // type * 4) kept when it names the same xuid and controller, else 00548050(entry controller, entry xuid, type) and
    // stored. Only type 0 (the profile pool) is modelled.
    // ---------------------------------------------------------------------------------------------------------------
    static uint UserDataCache_Get_desc(int controller, uint lo, uint hi, int type)
    {
        if (type != 0)
            throw new HksTrapException(0x00456e40, $"the user-data cache type {type} (only the profile pool is modelled)");
        uint entry = UserDataCache_Find_desc(controller, lo, hi);
        uint data = M.U32(entry + 0x18 + (uint)type * 4);
        if (data != 0 && M.U32(entry + 8) == M.U32(data + 8) && M.U32(entry) == M.U32(data) && M.U32(entry + 4) == M.U32(data + 4))
            return data;
        data = UserDataPool_Acquire_desc(M.I32(entry + 8), M.U32(entry), M.U32(entry + 4), type);
        M.W32(entry + 0x18 + (uint)type * 4, data);
        return data;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00548050: UserDataPool_Acquire(controller, lo, hi, type) over the type's pool (01020a60: type 0 = 0x40 x
    // 0x420 at 02f43c20): the entry with that xuid and controller is returned. Otherwise, among the entries whose flags
    // (+0x18) have neither bit 0 nor bit 3, an empty one (xuid 0) is preferred, else the smallest last use (+0x14, one
    // more for a controller other than -1); the type's free callback (none for type 0); zeroed (the stride); xuid,
    // controller (+8), last use _time64, +0x10 = 0, type (+0xc).
    // ---------------------------------------------------------------------------------------------------------------
    static uint UserDataPool_Acquire_desc(int controller, uint lo, uint hi, int type)
    {
        const int count = 0x40;
        const uint stride = 0x420;
        uint best = 0;
        uint bestAge = 0xffffffff;
        for (int i = 0; i < count; ++i)
        {
            uint e = s_userDataProfilePool + (uint)i * stride;
            int ctrl = M.I32(e + 8);
            uint age = M.U32(e + 0x14);
            if (ctrl != -1)
                ++age;
            if (M.U32(e) == lo && M.U32(e + 4) == hi && ctrl == controller)
                return e;
            if ((M.U32(e + 0x18) & 9) != 0)
                continue;
            if ((M.U32(e) | M.U32(e + 4)) == 0)
            {
                if (bestAge > 0)
                {
                    bestAge = 0;
                    best = e;
                }
            }
            else if (age < bestAge)
            {
                bestAge = age;
                best = e;
            }
        }
        if (best == 0)
            throw new HksTrapException(0x005480ff, "the user-data pool is full of busy entries (retail clears NULL)");
        MemZero(best, (int)stride);
        M.W32(best, lo);
        M.W32(best + 4, hi);
        M.W32(best + 8, controller);
        M.W32(best + 0x14, Time64_desc());
        M.W32(best + 0x10, 0);
        M.W32(best + 0xc, (uint)type);
        return best;
    }

    // t6mp 00579bb0: UserData_IsReady(data): flags (+0x18) |= 0x10 (requested); last use (+0x14) = now; older than the
    // type's timeout since the fetch (+0x10) -> flags |= 4 (stale); returns bit 1 (ready).
    static bool UserData_IsReady_desc(uint data)
    {
        int now = Time64_desc();
        M.W32(data + 0x18, M.U32(data + 0x18) | 0x10);
        M.W32(data + 0x14, now);
        const uint timeout = 0x384;
        if ((uint)(now - M.I32(data + 0x10)) > timeout)
            M.W32(data + 0x18, M.U32(data + 0x18) | 4);
        return ((M.U32(data + 0x18) >> 1) & 1) != 0;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005c8f40: Party_UpdateProfile(party, controller): the member with status >= 2 and the controller's Live xuid
    // (0054fbd0); none: nothing. Its profile slot (+0x1a60 + i * 0x410). Under the cache's read lock the member's
    // profile (00456e40(controller, xuid, 0)); not ready (00579bb0): unlock (00644600), return. Ready: the 0x400 bytes
    // compared with the slot and copied, a hosting party stamps the slot and sends it (006cdaa0), the unlock, and the
    // profile resend to the host ("%iprofile %d"). The ready bit is set only by the Demonware fetch: a loud trap.
    // ---------------------------------------------------------------------------------------------------------------
    static void Party_UpdateProfile_desc(uint party, int controller)
    {
        ulong xuid = Live_UserGetXuid_desc(controller);
        int index = -1;
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            if (M.U8(member) >= 2 && M.U32(member + 0x38) == (uint)xuid && M.U32(member + 0x3c) == (uint)(xuid >> 32))
            {
                index = i;
                break;
            }
        }
        if (index < 0)
            return;
        uint m = Member(party, index);
        uint data = UserDataCache_Get_desc(controller, M.U32(m + 0x38), M.U32(m + 0x3c), 0);
        if (!UserData_IsReady_desc(data))
            return;
        throw new HksTrapException(0x005c8fde, "Party_UpdateProfile with a fetched profile (Demonware user storage)");
    }
}
