// bdAlignedOffsetMemory (recomp bdCore/bdCore_bdAlignedOffsetMemory.cpp: 00929180 bdAlignedOffsetMalloc, 009291d0 bdAlignedOffsetFree,
// 009291f0 bdAlignedOffsetRealloc). x64 change: the stored raw pointer slot is 8 bytes instead of 4.
#include "bd/core/aligned_offset_memory.hpp"

#include <cstdint>
#include <cstdlib>
#include <cstring>

namespace online_demonware::bd
{
void* aligned_offset_malloc(std::size_t size, std::size_t alignment, std::size_t offset)
{
    if (alignment == 0 || (alignment & (alignment - 1)) != 0) return nullptr;
    const std::size_t slack = alignment + sizeof(void*) + offset;
    void* raw = std::malloc(slack + size);
    if (raw == nullptr) return nullptr;
    const std::uintptr_t aligned = ((reinterpret_cast<std::uintptr_t>(raw) + slack) & ~(static_cast<std::uintptr_t>(alignment) - 1)) - offset;
    void* result = reinterpret_cast<void*>(aligned);
    reinterpret_cast<void**>(result)[-1] = raw;
    return result;
}

void aligned_offset_free(void* ptr)
{
    if (ptr == nullptr) return;
    std::free(reinterpret_cast<void**>(ptr)[-1]);
}

void* aligned_offset_realloc(void* ptr, std::size_t old_size, std::size_t new_size, std::size_t alignment, std::size_t offset)
{
    void* result = aligned_offset_malloc(new_size, alignment, offset);
    if (result == nullptr) return nullptr;
    if (ptr != nullptr)
    {
        std::memcpy(result, ptr, old_size <= new_size ? old_size : new_size);
        aligned_offset_free(ptr);
    }
    return result;
}
} // namespace online_demonware::bd
