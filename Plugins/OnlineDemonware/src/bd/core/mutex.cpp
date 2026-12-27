// bdMutex (recomp bdCore/bdCore_bdMutex.cpp: 00928850 bdMutex, 00928860 ~bdMutex, 00928870 lock, 00928880 unlock).
#include "bd/core/mutex.hpp"

#include "bd/platform/platform_mutex_win32.hpp"

namespace online_demonware::bd
{
Mutex::Mutex() : m_handle(PlatformMutex::create_mutex()) {}
Mutex::~Mutex() { PlatformMutex::destroy(&m_handle); }
void Mutex::lock() { PlatformMutex::lock(&m_handle); }
void Mutex::unlock() { PlatformMutex::unlock(&m_handle); }
} // namespace online_demonware::bd
