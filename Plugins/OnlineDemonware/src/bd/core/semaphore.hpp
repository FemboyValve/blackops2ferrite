// bdSemaphore (chunk C1): counting semaphore over the platform layer.
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class Semaphore
{
public:
    Semaphore(uint initial_count, uint max_count);
    ~Semaphore();
    Semaphore(const Semaphore&) = delete;
    Semaphore& operator=(const Semaphore&) = delete;
    // Retail destroy() also frees the object through bdMemory; here the destructor releases the handle and destroy() is the early release.
    void destroy();
    void release();
    bool wait();

private:
    void* m_handle;
};
} // namespace online_demonware::bd
