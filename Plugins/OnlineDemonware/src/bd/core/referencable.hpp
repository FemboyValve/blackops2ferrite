// bdReferencable + bdReference<T>: intrusive reference counting (chunk C1; header only, recomp 00927a80 ~bdReferencable).
//
// x64 transliteration: the retail objects keep an int vtable slot + refcount; here the count is an atomic and the virtual
// destructor deletes the object when the last Reference goes away (retail: vtable slot 0 with flag 1 = scalar deleting dtor).
#pragma once

#include <atomic>
#include <utility>

namespace online_demonware::bd
{
class Referencable
{
public:
    Referencable() : m_refCount(0) {}
    Referencable(const Referencable&) : m_refCount(0) {}
    Referencable& operator=(const Referencable&) { return *this; }
    virtual ~Referencable() = default;

    void add_reference() const { m_refCount.fetch_add(1, std::memory_order_relaxed); }
    // Returns the new count; the owner deletes the object when it reaches 0 (Reference<T> does this).
    int release_reference() const { return m_refCount.fetch_sub(1, std::memory_order_acq_rel) - 1; }
    int get_reference_count() const { return m_refCount.load(std::memory_order_relaxed); }

private:
    mutable std::atomic<int> m_refCount;
};

// bdReference<T>: smart pointer (AtomicIncrement on copy, AtomicDecrement + delete at zero, like retail).
template <class T>
class Reference
{
public:
    Reference() : m_ptr(nullptr) {}
    Reference(T* ptr) : m_ptr(ptr) { acquire(); }
    Reference(const Reference& other) : m_ptr(other.m_ptr) { acquire(); }
    Reference(Reference&& other) noexcept : m_ptr(other.m_ptr) { other.m_ptr = nullptr; }
    template <class U>
    Reference(const Reference<U>& other) : m_ptr(other.get()) { acquire(); }
    ~Reference() { release(); }

    Reference& operator=(const Reference& other)
    {
        if (m_ptr != other.m_ptr)
        {
            T* old = m_ptr;
            m_ptr = other.m_ptr;
            acquire();
            release(old);
        }
        return *this;
    }
    Reference& operator=(Reference&& other) noexcept
    {
        if (this != &other)
        {
            release();
            m_ptr = other.m_ptr;
            other.m_ptr = nullptr;
        }
        return *this;
    }
    Reference& operator=(T* ptr)
    {
        T* old = m_ptr;
        m_ptr = ptr;
        acquire();
        release(old);
        return *this;
    }

    T* get() const { return m_ptr; }
    T* operator->() const { return m_ptr; }
    T& operator*() const { return *m_ptr; }
    explicit operator bool() const { return m_ptr != nullptr; }
    bool is_null() const { return m_ptr == nullptr; }
    bool operator==(const Reference& other) const { return m_ptr == other.m_ptr; }
    bool operator!=(const Reference& other) const { return m_ptr != other.m_ptr; }
    void reset() { release(); m_ptr = nullptr; }

private:
    void acquire() const
    {
        if (m_ptr != nullptr) m_ptr->add_reference();
    }
    void release() { release(m_ptr); }
    static void release(T* ptr)
    {
        if (ptr != nullptr && ptr->release_reference() == 0) delete ptr;
    }
    T* m_ptr;
};

template <class T, class... Args>
Reference<T> make_reference(Args&&... args)
{
    return Reference<T>(new T(std::forward<Args>(args)...));
}
} // namespace online_demonware::bd
