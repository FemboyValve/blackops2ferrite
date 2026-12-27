// bdSemaphore (recomp bdCore/bdCore_bdSemaphore.cpp: 009d0f00 bdSemaphore, 009d0f40 destroy, 009d0f20 release, 009d0f30 wait).
// Retail destroy() = platform destroy + bdMemory::deallocate(this); the object lifetime is the C++ owner's here.
#include "bd/core/semaphore.hpp"

#include "bd/platform/platform_semaphore_win32.hpp"

namespace online_demonware::bd
{
Semaphore::Semaphore(uint initial_count, uint max_count) : m_handle(PlatformSemaphore::create_semaphore(initial_count, max_count)) {}
Semaphore::~Semaphore() { destroy(); }
void Semaphore::destroy() { PlatformSemaphore::destroy(&m_handle); }
void Semaphore::release() { PlatformSemaphore::release(&m_handle); }
bool Semaphore::wait() { return PlatformSemaphore::wait(&m_handle); }
} // namespace online_demonware::bd
