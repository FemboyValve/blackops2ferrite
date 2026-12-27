// bdMallocMemory (chunk C1): the default allocator behind bdMemory: malloc with a tracking header chain (magic 0xbdbd, size,
// aligned flag, prev/next) so leaks and corruption can be found. Installed by bdCore::init(true).
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
// The header in front of every block (retail 0x14 bytes on x86; pointer-sized links make it 32 bytes on x64).
struct MemoryChainElement
{
    uint m_magic;
    uint m_size;
    bool m_aligned;
    MemoryChainElement* m_next;
    MemoryChainElement* m_prev;
};

class MallocMemory
{
public:
    static constexpr uint kMagic = 0xbdbd; // BD_MEMORY_MAGIC

    static void* allocate(uint size);
    static void* aligned_allocate(uint size, uint alignment);
    static void deallocate(void* ptr);
    static void* reallocate(void* ptr, uint size);
    static void* aligned_reallocate(void* ptr, uint size, uint alignment);

    // Statistics of the live chain.
    static ulong64 allocated_bytes();
    static uint allocation_count();

private:
    static void* record_memory(MemoryChainElement* element, uint size, bool aligned);
    static void erase_memory(MemoryChainElement* element);
};
} // namespace online_demonware::bd
