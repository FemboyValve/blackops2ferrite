// bdPlatformTiming (chunk C1). Despite the "-win32" file name (kept for the 1:1 file map) the implementation is portable:
// the high resolution clock is std::chrono::steady_clock (frequency 1e9), the low resolution clock is its millisecond count.
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class PlatformTiming
{
public:
    // QueryPerformanceCounter equivalent; the unit is 1/get_hi_res_frequency() seconds.
    static ulong64 get_hi_res_time_stamp();
    static ulong64 get_hi_res_frequency();
    // Seconds between two hi-res stamps (float, like the retail result).
    static float get_elapsed_time(ulong64 start, ulong64 end);
    // GetTickCount equivalent (milliseconds, 32 bit, wraps).
    static uint get_lo_res_time_stamp();
    // RECOVERY FIX (retail 009480e0..94810b): see the .cpp. Returns (end - start) / 1000 as a 64-bit division, low dword.
    static uint get_lo_res_elapsed_time(uint start, uint end);
    static void sleep(uint milliseconds);
};
} // namespace online_demonware::bd
