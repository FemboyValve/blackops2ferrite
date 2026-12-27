// bdRandom (recomp bdCore/bdCore_bdRandom.cpp: 009d0ad0 bdRandom, 009d0a30 nextUInt, 009d0a60 nextUBytes, 009d0a90 setSeed).
// RECOVERY notes kept: nextUBytes calls nextUInt on the same object every iteration (the raw Ghidra `this_ = extraout_ECX` reloaded
// an uninitialised local); setSeed's replacement seed is the immediate 0xba15b9 = 12,195,257 (matching the log text), which Ghidra
// rendered as an unrelated address.
#include "bd/core/random.hpp"

#include "bd/platform/platform_log.hpp"
#include "bd/platform/platform_timing_win32.hpp"

namespace online_demonware::bd
{
Random::Random() { set_seed(static_cast<uint>(PlatformTiming::get_hi_res_time_stamp())); }

uint Random::next_uint()
{
    uint next = (m_val % 0x1f31du) * 0x41a7u + (m_val / 0x1f31du) * static_cast<uint>(-0xb14);
    if (static_cast<int>(next) < 1) next += 0x7fffffffu;
    m_val = next;
    return next;
}

void Random::next_ubytes(uchar* out, int length)
{
    for (int i = 0; i < length; ++i) out[i] = static_cast<uchar>(next_uint());
}

void Random::set_seed(uint seed)
{
    m_val = seed;
    if (seed == 0)
    {
        BD_LOG(LogType::Warning, "warn/", "random", "Shouldn't use 0 for seed. 12,195,257 used instead.");
        m_val = 0xba15b9;
    }
}
} // namespace online_demonware::bd
