// bdStopwatch (recomp bdCore/bdCore_bdStopwatch.cpp: 009d0440 bdStopwatch, 009d03f0 start, 009d0400 reset, 009d0410 getElapsedTimeInSeconds).
#include "bd/core/stopwatch.hpp"

#include "bd/platform/platform_timing_win32.hpp"

namespace online_demonware::bd
{
void Stopwatch::start() { m_start = PlatformTiming::get_hi_res_time_stamp(); }

float Stopwatch::get_elapsed_time_in_seconds() const
{
    if (m_start == 0) return 0.0f;
    return PlatformTiming::get_elapsed_time(m_start, PlatformTiming::get_hi_res_time_stamp());
}
} // namespace online_demonware::bd
