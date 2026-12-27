// bdPlatformMutex (recomp bdPlatform/bdPlatform_bdPlatformMutex-win32.cpp: 00948010 createMutex, 00948040 destroy, 00948020 unlock;
// lock = 009d2050 in the recomp's PlatformThread file).
#include "bd/platform/platform_mutex_win32.hpp"

#include <mutex>
#include <new>

namespace online_demonware::bd
{
void* PlatformMutex::create_mutex() { return new (std::nothrow) std::recursive_mutex(); }

void PlatformMutex::destroy(void** handle)
{
    if (handle == nullptr || *handle == nullptr) return;
    delete static_cast<std::recursive_mutex*>(*handle);
    *handle = nullptr;
}

void PlatformMutex::lock(void** handle)
{
    if (handle != nullptr && *handle != nullptr) static_cast<std::recursive_mutex*>(*handle)->lock();
}

void PlatformMutex::unlock(void** handle)
{
    if (handle != nullptr && *handle != nullptr) static_cast<std::recursive_mutex*>(*handle)->unlock();
}
} // namespace online_demonware::bd
