// bdAlignedOffsetMemory (chunk C1): malloc with an alignment applied to (pointer + offset). The raw malloc pointer is stored in
// the pointer-sized slot right before the returned address.
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
// Returns nullptr when `alignment` is not a power of two or malloc fails. (result + offset) is `alignment` aligned.
void* aligned_offset_malloc(std::size_t size, std::size_t alignment, std::size_t offset);
void aligned_offset_free(void* ptr);
// Allocates the new block, copies min(old_size, new_size) bytes and frees the old one (retail copies old_size bytes only when
// old_size <= new_size, else new_size).
void* aligned_offset_realloc(void* ptr, std::size_t old_size, std::size_t new_size, std::size_t alignment, std::size_t offset);
} // namespace online_demonware::bd
