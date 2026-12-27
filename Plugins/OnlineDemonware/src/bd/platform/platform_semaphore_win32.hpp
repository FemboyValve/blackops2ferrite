// bdPlatformSemaphore (chunk C1): counting semaphore with a maximum count (Win32 CreateSemaphore semantics), portable.
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class PlatformSemaphore
{
public:
    static void* create_semaphore(uint initial_count, uint max_count);
    static void destroy(void** handle);
    // Adds one to the count (ignored when already at the maximum, like ReleaseSemaphore failing).
    static void release(void** handle);
    // Blocks until the count is above zero, then takes one; true on success.
    static bool wait(void** handle);
};
} // namespace online_demonware::bd
