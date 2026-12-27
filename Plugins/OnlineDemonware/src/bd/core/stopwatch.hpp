// bdStopwatch (chunk C1): elapsed seconds since start() (hi-res clock); 0 when not started.
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class Stopwatch
{
public:
    Stopwatch() : m_start(0) {}
    void start();
    void reset() { m_start = 0; }
    float get_elapsed_time_in_seconds() const;

private:
    ulong64 m_start;
};
} // namespace online_demonware::bd
