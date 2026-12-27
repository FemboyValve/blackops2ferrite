// bdString (chunk C1): reference counted immutable-ish string. The characters live right behind a 12 byte header
// {referenceCount, length, capacity}; copies share the block. The empty string is a shared static block. Not thread safe (like retail).
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
struct StringData
{
    uint m_referenceCount;
    uint m_length;
    uint m_capacity;
};

class String
{
public:
    String();
    String(const String& other);
    String(const char* text);
    ~String();
    String& operator=(const String& other);

    const char* c_str() const { return m_string; }
    uint length() const { return get_string_data()->m_length; }
    bool operator==(const String& other) const;

    // Retail internals, kept public for the transliterated callers.
    StringData* get_string_data() const { return reinterpret_cast<StringData*>(m_string) - 1; }
    static StringData* get_empty_string_data();

private:
    void initialize();
    void allocate_buffer(uint length);
    void add_reference(StringData* data);
    void remove_reference(StringData* data);
    void free_buffer(StringData* data);

    char* m_string;
};
} // namespace online_demonware::bd
