// bdPlatformMutex (chunk C1). Retail uses an unnamed Win32 mutex object (recursive); this port uses a heap std::recursive_mutex
// behind the same opaque handle shape (void*), so bdMutex and bdThread keep their structure.
#pragma once

namespace online_demonware::bd
{
class PlatformMutex
{
public:
    static void* create_mutex();
    static void destroy(void** handle);
    // bdPlatformMutex::lock (009d2050) is the same wait as bdPlatformThread::join in retail (ICF); both exist here.
    static void lock(void** handle);
    static void unlock(void** handle);
};
} // namespace online_demonware::bd
