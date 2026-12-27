// bdThread (recomp bdCore/bdCore_bdThread.cpp: 009d0f60 bdThread, 009d0f90 ~bdThread, 009d10b0 cleanup, 009d0fc0 join, 009d1020 start,
// 009d1000 threadProc, 009d0ff0 wakeupJoiningThread).
// Recomp note: join() is "bdPlatformMutex::lock(&m_handle)" there (an ICF alias of the thread join wait); cleanup() frees the
// argument copy and the object; here the owner deletes the object.
#include "bd/core/thread.hpp"

#include "bd/core/memory.hpp"
#include "bd/platform/platform_thread_win32.hpp"

#include <cstring>

namespace online_demonware::bd
{
Thread::Thread(Runnable* runnable, int priority, uint stack_size)
    : m_runnable(runnable), m_handle(nullptr), m_isRunning(false), m_stackSize(stack_size), m_priority(static_cast<uint>(priority))
{
    m_threadArgs.m_runnable = m_runnable;
    m_threadArgs.m_thread = this;
}

Thread::~Thread()
{
    if (m_threadArgs.m_args != nullptr)
    {
        Memory::deallocate(m_threadArgs.m_args);
        m_threadArgs.m_args = nullptr;
    }
    PlatformThread::delete_thread(&m_handle); // joins a still running thread (a std::thread must not die joinable)
    m_runnable = nullptr;
}

uint Thread::thread_proc(void* thread_args)
{
    auto* args = static_cast<ThreadArgs*>(thread_args);
    const uint result = args->m_runnable->run(args->m_args);
    args->m_thread->wakeup_joining_thread();
    return result;
}

void Thread::wakeup_joining_thread() { m_isRunning = false; }

bool Thread::start(const void* args, uint size)
{
    const bool can_start = m_runnable != nullptr && !m_isRunning;
    m_threadArgs.m_args = nullptr;
    if (!can_start) return false;
    if (size != 0)
    {
        m_threadArgs.m_args = Memory::allocate(size);
        if (m_threadArgs.m_args == nullptr) return false;
        std::memcpy(m_threadArgs.m_args, args, size);
    }
    m_isRunning = true;
    m_runnable->start();
    if (PlatformThread::create_thread(&Thread::thread_proc, &m_threadArgs, &m_handle, static_cast<int>(m_priority), m_stackSize, nullptr) &&
        PlatformThread::start_thread(&m_handle, &m_threadArgs, static_cast<uint>(sizeof(ThreadArgs))))
        return true;
    m_isRunning = false;
    return false;
}

void Thread::join()
{
    PlatformThread::join(&m_handle);
    if (m_threadArgs.m_args != nullptr)
    {
        Memory::deallocate(m_threadArgs.m_args);
        m_threadArgs.m_args = nullptr;
    }
}

void Thread::cleanup()
{
    if (m_threadArgs.m_args != nullptr)
    {
        Memory::deallocate(m_threadArgs.m_args);
        m_threadArgs.m_args = nullptr;
    }
}
} // namespace online_demonware::bd
