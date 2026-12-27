// bdRunnable (chunk C1): the work object a bdThread executes. run() returns the thread exit code.
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class Runnable
{
public:
    Runnable();
    virtual ~Runnable();
    // Retail vtable slot 1: uint run(void* args). `args` is the copy made by Thread::start.
    virtual uint run(void* args) = 0;
    // start() clears the stop flag, stop() sets it (cooperative cancellation: run() polls m_stop).
    void start();
    void stop();
    bool is_stop_requested() const { return m_stop; }

protected:
    volatile bool m_stop;
};
} // namespace online_demonware::bd
