// bdPlatformSemaphore (recomp bdPlatform/bdPlatform_bdPlatformSemaphore-win32.cpp: 009d1f80 createSemaphore, 009d1fa0 destroy,
// 009d1fc0 release, 009d1fe0 wait). Retail destroy calls ReleaseSemaphore(1) before CloseHandle, which wakes one waiter; this
// port wakes every waiter (wait() then returns false) so no thread blocks forever on a destroyed semaphore.
#include "bd/platform/platform_semaphore_win32.hpp"

#include <condition_variable>
#include <mutex>
#include <new>

namespace online_demonware::bd
{
namespace
{
struct SemaphoreState
{
    std::mutex mutex;
    std::condition_variable cv;
    uint count = 0;
    uint max = 0;
    bool destroyed = false;
};
} // namespace

void* PlatformSemaphore::create_semaphore(uint initial_count, uint max_count)
{
    if (max_count == 0 || initial_count > max_count) return nullptr;
    auto* state = new (std::nothrow) SemaphoreState();
    if (state == nullptr) return nullptr;
    state->count = initial_count;
    state->max = max_count;
    return state;
}

void PlatformSemaphore::destroy(void** handle)
{
    if (handle == nullptr || *handle == nullptr) return;
    auto* state = static_cast<SemaphoreState*>(*handle);
    {
        std::lock_guard<std::mutex> lock(state->mutex);
        state->destroyed = true;
    }
    state->cv.notify_all();
    // The owner guarantees no thread is still inside wait() when it frees the object (same contract as CloseHandle).
    delete state;
    *handle = nullptr;
}

void PlatformSemaphore::release(void** handle)
{
    if (handle == nullptr || *handle == nullptr) return;
    auto* state = static_cast<SemaphoreState*>(*handle);
    {
        std::lock_guard<std::mutex> lock(state->mutex);
        if (state->count >= state->max) return;
        ++state->count;
    }
    state->cv.notify_one();
}

bool PlatformSemaphore::wait(void** handle)
{
    if (handle == nullptr || *handle == nullptr) return false;
    auto* state = static_cast<SemaphoreState*>(*handle);
    std::unique_lock<std::mutex> lock(state->mutex);
    state->cv.wait(lock, [state] { return state->count > 0 || state->destroyed; });
    if (state->count == 0) return false;
    --state->count;
    return true;
}
} // namespace online_demonware::bd
