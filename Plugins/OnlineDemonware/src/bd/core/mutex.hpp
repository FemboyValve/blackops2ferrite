// bdMutex (chunk C1): recursive mutex over the platform layer (Mutex::lock/unlock; an RAII guard is added for convenience).
#pragma once

namespace online_demonware::bd
{
class Mutex
{
public:
    Mutex();
    ~Mutex();
    Mutex(const Mutex&) = delete;
    Mutex& operator=(const Mutex&) = delete;
    void lock();
    void unlock();

private:
    void* m_handle;
};

// Not in the recomp: scoped lock for the transliterated lock()/unlock() pairs.
class MutexGuard
{
public:
    explicit MutexGuard(Mutex& mutex) : m_mutex(mutex) { m_mutex.lock(); }
    ~MutexGuard() { m_mutex.unlock(); }
    MutexGuard(const MutexGuard&) = delete;
    MutexGuard& operator=(const MutexGuard&) = delete;

private:
    Mutex& m_mutex;
};
} // namespace online_demonware::bd
