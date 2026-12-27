// bdPlatformTiming (recomp bdPlatform/bdPlatform_bdPlatformTiming-win32.cpp: 00948060 getHiResTimeStamp, 00948080 getElapsedTime,
// 009480d0 getLoResTimeStamp, 009480e0 getLoResElapsedTime, 009480c0 sleep).
#include "bd/platform/platform_timing_win32.hpp"

#include <chrono>
#include <thread>

namespace online_demonware::bd
{
ulong64 PlatformTiming::get_hi_res_time_stamp()
{
    return static_cast<ulong64>(std::chrono::duration_cast<std::chrono::nanoseconds>(std::chrono::steady_clock::now().time_since_epoch()).count());
}

ulong64 PlatformTiming::get_hi_res_frequency() { return 1000000000ull; }

float PlatformTiming::get_elapsed_time(ulong64 start, ulong64 end)
{
    return static_cast<float>(static_cast<long double>(static_cast<longlong>(end - start)) / static_cast<long double>(get_hi_res_frequency()));
}

uint PlatformTiming::get_lo_res_time_stamp()
{
    return static_cast<uint>(std::chrono::duration_cast<std::chrono::milliseconds>(std::chrono::steady_clock::now().time_since_epoch()).count());
}

uint PlatformTiming::get_lo_res_elapsed_time(uint start, uint end)
{
    // RECOVERY FIX (retail 009480e0..94810b): the argument-less _aulldiv() lost its operands. Retail forms the 64-bit value
    // 0:end (when end < start: (end != 0):(end - 1)), subtracts 0:start and calls __aulldiv(value, 1000); the result is the low dword.
    ulong64 end64 = end;
    if (end < start) end64 = (static_cast<ulong64>(end != 0) << 32) | static_cast<uint>(end - 1);
    return static_cast<uint>((end64 - start) / 1000);
}

void PlatformTiming::sleep(uint milliseconds) { std::this_thread::sleep_for(std::chrono::milliseconds(milliseconds)); }
} // namespace online_demonware::bd
