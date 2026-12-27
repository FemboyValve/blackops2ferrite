// bdMemory (chunk C1): the raw-buffer allocation hooks (allocate / deallocate / reallocate and the aligned set), serialized by a
// global lock exactly like retail (g_MemoryThreadLock). Objects use ordinary new/delete in this port; bdMemory is used for the
// byte buffers, strings and arrays whose capacity the protocol code manipulates.
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class Memory
{
public:
    using AllocateFunc = void* (*)(uint size);
    using DeallocateFunc = void (*)(void* ptr);
    using ReallocateFunc = void* (*)(void* ptr, uint size);
    using AlignedAllocateFunc = void* (*)(uint size, uint alignment);
    using AlignedReallocateFunc = void* (*)(void* ptr, uint size, uint alignment);

    // Non-retail: when no allocator is installed (Core::init not called) these use the C heap (retail returned null). Install the
    // allocators once at start (Core::init(true)) before the first allocation: blocks are not portable between the two sources.
    static void* allocate(uint size);
    static void deallocate(void* ptr);
    static void* reallocate(void* ptr, uint size);

    static void set_allocate_func(AllocateFunc func);
    static void set_deallocate_func(DeallocateFunc func);
    static void set_reallocate_func(ReallocateFunc func);
    static void set_aligned_allocate_func(AlignedAllocateFunc func);
    static void set_aligned_deallocate_func(DeallocateFunc func);
    static void set_aligned_reallocate_func(AlignedReallocateFunc func);

    static AllocateFunc get_allocate_func();
    static DeallocateFunc get_deallocate_func();
    static ReallocateFunc get_reallocate_func();
};
} // namespace online_demonware::bd
