// bdCore::init (recomp bdCore/bdCore_bdCore.cpp: 00927920).
#include "bd/core/core.hpp"

#include "bd/core/malloc_memory.hpp"
#include "bd/core/memory.hpp"
#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
namespace
{
bool g_initialized = false;
} // namespace

void Core::init(bool install_default_allocator)
{
    if (g_initialized)
    {
        BD_LOG(LogType::Warning, "warn/", "core", "init() has been called twice without an intermediate quit()");
        return;
    }
    if (install_default_allocator)
    {
        Memory::set_allocate_func(&MallocMemory::allocate);
        Memory::set_aligned_allocate_func(&MallocMemory::aligned_allocate);
        Memory::set_deallocate_func(&MallocMemory::deallocate);
        Memory::set_aligned_deallocate_func(&MallocMemory::deallocate);
        Memory::set_reallocate_func(&MallocMemory::reallocate);
        Memory::set_aligned_reallocate_func(&MallocMemory::aligned_reallocate);
    }
    g_initialized = true;
}

void Core::quit() { g_initialized = false; }
bool Core::is_initialized() { return g_initialized; }
} // namespace online_demonware::bd
