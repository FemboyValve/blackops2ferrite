// bdPlatformThread (recomp bdPlatform/bdPlatform_bdPlatformThread-win32.cpp: 009d2000 createThread (CREATE_SUSPENDED), 009d2030
// startThread (ResumeThread), 009d2050 "bdPlatformMutex::lock" = WaitForSingleObject(handle, INFINITE) = join, 009d2070 deleteThread).
#include "bd/platform/platform_thread_win32.hpp"

#include <new>
#include <thread>

namespace online_demonware::bd
{
namespace
{
struct ThreadState
{
    PlatformThread::ThreadProc proc = nullptr;
    void* argument = nullptr;
    std::thread thread;
};
} // namespace

bool PlatformThread::create_thread(ThreadProc proc, void* argument, void** handle, int, uint, void*)
{
    if (handle == nullptr) return false;
    *handle = nullptr;
    if (proc == nullptr) return false;
    auto* state = new (std::nothrow) ThreadState();
    if (state == nullptr) return false;
    state->proc = proc;
    state->argument = argument;
    *handle = state;
    return true;
}

bool PlatformThread::start_thread(void** handle, void*, uint)
{
    if (handle == nullptr || *handle == nullptr) return false;
    auto* state = static_cast<ThreadState*>(*handle);
    if (state->thread.joinable()) return false;
    try
    {
        state->thread = std::thread([state] { state->proc(state->argument); });
    }
    catch (...)
    {
        return false;
    }
    return true;
}

void PlatformThread::join(void** handle)
{
    if (handle == nullptr || *handle == nullptr) return;
    auto* state = static_cast<ThreadState*>(*handle);
    if (state->thread.joinable() && state->thread.get_id() != std::this_thread::get_id()) state->thread.join();
}

void PlatformThread::delete_thread(void** handle)
{
    if (handle == nullptr || *handle == nullptr) return;
    auto* state = static_cast<ThreadState*>(*handle);
    if (state->thread.joinable())
    {
        if (state->thread.get_id() == std::this_thread::get_id()) state->thread.detach();
        else state->thread.join();
    }
    delete state;
    *handle = nullptr;
}
} // namespace online_demonware::bd
