// bdMallocMemory (recomp bdCore/bdCore_bdMallocMemory.cpp: 00928fb0 allocate, 00928fe0 reallocate, 00929030 alignedAllocate,
// 00929060 deallocate, 00929080 alignedReallocate, 00928ea0 recordMemory, 00928f10 eraseMemory; m_mutex initializer 00a47e10).
#include "bd/core/malloc_memory.hpp"

#include "bd/core/aligned_offset_memory.hpp"
#include "bd/platform/platform_log.hpp"

#include <mutex>

namespace online_demonware::bd
{
namespace
{
std::mutex g_mutex;
MemoryChainElement* g_memoryChain = nullptr;
ulong64 g_allocatedBytes = 0;
uint g_numAllocations = 0;
constexpr std::size_t kHeader = sizeof(MemoryChainElement);
MemoryChainElement* header_of(void* user) { return static_cast<MemoryChainElement*>(user) - 1; }
} // namespace

void* MallocMemory::record_memory(MemoryChainElement* element, uint size, bool aligned)
{
    if (element == nullptr) return nullptr;
    std::lock_guard<std::mutex> guard(g_mutex);
    element->m_magic = kMagic;
    element->m_size = size;
    element->m_aligned = aligned;
    element->m_next = g_memoryChain;
    element->m_prev = nullptr;
    if (g_memoryChain != nullptr) g_memoryChain->m_prev = element;
    g_allocatedBytes += size;
    ++g_numAllocations;
    g_memoryChain = element;
    return element + 1;
}

void MallocMemory::erase_memory(MemoryChainElement* element)
{
    std::unique_lock<std::mutex> guard(g_mutex);
    if (element->m_magic != kMagic)
    {
        guard.unlock();
        BD_LOG(LogType::Error, "err/", "mallocmemory", " BD_MEMORY_MAGIC is incorrect.");
        guard.lock();
    }
    if (element->m_prev == nullptr) g_memoryChain = element->m_next;
    else element->m_prev->m_next = element->m_next;
    if (element->m_next != nullptr) element->m_next->m_prev = element->m_prev;
    g_allocatedBytes -= element->m_size;
    --g_numAllocations;
}

void* MallocMemory::allocate(uint size)
{
    auto* raw = static_cast<MemoryChainElement*>(aligned_offset_malloc(size + kHeader, 8, kHeader));
    return record_memory(raw, size, false);
}

void* MallocMemory::aligned_allocate(uint size, uint alignment)
{
    auto* raw = static_cast<MemoryChainElement*>(aligned_offset_malloc(size + kHeader, alignment, kHeader));
    return record_memory(raw, size, true);
}

void MallocMemory::deallocate(void* ptr)
{
    if (ptr == nullptr) return;
    MemoryChainElement* element = header_of(ptr);
    erase_memory(element);
    aligned_offset_free(element);
}

void* MallocMemory::reallocate(void* ptr, uint size)
{
    if (ptr == nullptr) return allocate(size);
    MemoryChainElement* element = header_of(ptr);
    const uint old_size = element->m_size;
    erase_memory(element);
    auto* raw = static_cast<MemoryChainElement*>(aligned_offset_realloc(element, old_size + kHeader, size + kHeader, 8, kHeader));
    return record_memory(raw, size, false);
}

void* MallocMemory::aligned_reallocate(void* ptr, uint size, uint alignment)
{
    if (ptr == nullptr) return aligned_allocate(size, alignment);
    MemoryChainElement* element = header_of(ptr);
    const uint old_size = element->m_size;
    erase_memory(element);
    auto* raw = static_cast<MemoryChainElement*>(aligned_offset_realloc(element, old_size + kHeader, size + kHeader, alignment, kHeader));
    return record_memory(raw, size, true);
}

ulong64 MallocMemory::allocated_bytes()
{
    std::lock_guard<std::mutex> guard(g_mutex);
    return g_allocatedBytes;
}

uint MallocMemory::allocation_count()
{
    std::lock_guard<std::mutex> guard(g_mutex);
    return g_numAllocations;
}
} // namespace online_demonware::bd
