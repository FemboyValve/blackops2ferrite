// bdPlatformThread (chunk C1): create suspended / start / join / delete, portable (std::thread behind an opaque handle).
// The stack size and priority of retail's CreateThread are accepted and ignored.
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class PlatformThread
{
public:
    using ThreadProc = uint (*)(void* argument);

    // Creates the thread object (not running yet); `*handle` receives it. False when `proc` is null.
    static bool create_thread(ThreadProc proc, void* argument, void** handle, int priority, uint stack_size, void* reserved);
    // Starts a thread created by create_thread (retail: ResumeThread).
    static bool start_thread(void** handle, void* argument, uint argument_size);
    // bdPlatformThread::join (009d2050 in retail, the same wait as bdPlatformMutex::lock): blocks until the thread proc returned.
    static void join(void** handle);
    // Releases the handle (joins first when the thread still runs: a std::thread must not be destroyed joinable).
    static void delete_thread(void** handle);
};
} // namespace online_demonware::bd
