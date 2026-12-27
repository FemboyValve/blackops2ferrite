// bdThread (chunk C1): runs a Runnable on a platform thread with a copy of the start arguments.
#pragma once

#include "bd/core/runnable.hpp"
#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class Thread
{
public:
    // `runnable` must outlive the thread. priority and stack size are accepted for 1:1 signatures (ignored by the portable platform layer).
    Thread(Runnable* runnable, int priority, uint stack_size);
    ~Thread();
    Thread(const Thread&) = delete;
    Thread& operator=(const Thread&) = delete;

    // Copies `size` bytes of `args` (allocated through Memory), marks the thread running, calls runnable->start() and starts the
    // platform thread. False when there is no runnable, the thread already runs, or the platform start failed.
    bool start(const void* args, uint size);
    // Blocks until the thread proc returned and frees the argument copy.
    void join();
    // Retail cleanup(): frees the argument copy (the C++ owner deletes the object).
    void cleanup();
    bool is_running() const { return m_isRunning; }

private:
    struct ThreadArgs
    {
        Runnable* m_runnable = nullptr;
        void* m_args = nullptr;
        Thread* m_thread = nullptr;
    };
    static uint thread_proc(void* thread_args);
    void wakeup_joining_thread();

    Runnable* m_runnable;
    ThreadArgs m_threadArgs;
    void* m_handle;
    volatile bool m_isRunning;
    uint m_stackSize;
    uint m_priority;
};
} // namespace online_demonware::bd
