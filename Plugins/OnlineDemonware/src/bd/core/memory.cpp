// bdMemory (recomp bdCore/bdCore_bdMemory.cpp: 00925e00 allocate, 00925e40 deallocate, 00925e70 reallocate, 00925d70..00925dc0 setters,
// 00925dd0..00925df0 getters; g_MemoryThreadLock initializer 00a47df0).
#include "bd/core/memory.hpp"

#include <cstdlib>
#include <mutex>

namespace online_demonware::bd
{
namespace
{
std::recursive_mutex& memory_lock()
{
    static std::recursive_mutex lock;
    return lock;
}
Memory::AllocateFunc g_allocate = nullptr;
Memory::DeallocateFunc g_deallocate = nullptr;
Memory::ReallocateFunc g_reallocate = nullptr;
Memory::AlignedAllocateFunc g_alignedAllocate = nullptr;
Memory::DeallocateFunc g_alignedDeallocate = nullptr;
Memory::AlignedReallocateFunc g_alignedReallocate = nullptr;
} // namespace

void* Memory::allocate(uint size)
{
    // Non-retail: without an installed allocator (bdCore::init not called yet) the C heap is used instead of returning null.
    if (g_allocate == nullptr) return std::malloc(size);
    std::lock_guard<std::recursive_mutex> guard(memory_lock());
    return g_allocate(size);
}

void Memory::deallocate(void* ptr)
{
    if (g_deallocate == nullptr)
    {
        std::free(ptr);
        return;
    }
    std::lock_guard<std::recursive_mutex> guard(memory_lock());
    g_deallocate(ptr);
}

void* Memory::reallocate(void* ptr, uint size)
{
    if (g_reallocate == nullptr) return std::realloc(ptr, size);
    std::lock_guard<std::recursive_mutex> guard(memory_lock());
    return g_reallocate(ptr, size);
}

void Memory::set_allocate_func(AllocateFunc func) { g_allocate = func; }
void Memory::set_deallocate_func(DeallocateFunc func) { g_deallocate = func; }
void Memory::set_reallocate_func(ReallocateFunc func) { g_reallocate = func; }
void Memory::set_aligned_allocate_func(AlignedAllocateFunc func) { g_alignedAllocate = func; }
void Memory::set_aligned_deallocate_func(DeallocateFunc func) { g_alignedDeallocate = func; }
void Memory::set_aligned_reallocate_func(AlignedReallocateFunc func) { g_alignedReallocate = func; }
Memory::AllocateFunc Memory::get_allocate_func() { return g_allocate; }
Memory::DeallocateFunc Memory::get_deallocate_func() { return g_deallocate; }
Memory::ReallocateFunc Memory::get_reallocate_func() { return g_reallocate; }
} // namespace online_demonware::bd
