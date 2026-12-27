// bdString (recomp bdCore/bdCore_bdString.cpp: 00926850 getEmptyStringData, 00926890 bdString(const bdString&), 00926940 bdString(const char*),
// 009269b0 ~bdString, 00926880 addReference, 009268d0 allocateBuffer, 00926920 freeBuffer, 00926870 getStringData, 009268b0 initialize,
// 009269c0 operator=, 00926990 removeReference).
// x64: StringData is 12 bytes (three uint32), the characters follow it directly (retail layout); a block is rounded up to a multiple of 64
// characters. Deviation: the block holding the first character is 4 byte aligned, which is all the header needs.
#include "bd/core/string.hpp"

#include "bd/core/memory.hpp"

#include <cstring>

namespace online_demonware::bd
{
namespace
{
struct EmptyStringBlock
{
    StringData header;
    char text[4];
};
EmptyStringBlock g_emptyString = {{0x7fffffffu, 0, 0}, {0, 0, 0, 0}};
} // namespace

StringData* String::get_empty_string_data()
{
    g_emptyString.text[0] = '\0';
    return &g_emptyString.header;
}

void String::initialize()
{
    StringData* empty = get_empty_string_data();
    m_string = reinterpret_cast<char*>(empty + 1);
    add_reference(get_string_data());
}

String::String() { initialize(); }

String::String(const String& other) : m_string(other.m_string) { add_reference(get_string_data()); }

String::String(const char* text)
{
    const std::size_t length = text != nullptr ? std::strlen(text) : 0;
    if (length != 0)
    {
        allocate_buffer(static_cast<uint>(length));
        std::memcpy(m_string, text, length + 1);
    }
    else initialize();
}

String::~String() { remove_reference(get_string_data()); }

String& String::operator=(const String& other)
{
    if (m_string != other.m_string)
    {
        remove_reference(get_string_data());
        m_string = other.m_string;
        add_reference(get_string_data());
    }
    return *this;
}

bool String::operator==(const String& other) const { return m_string == other.m_string || std::strcmp(m_string, other.m_string) == 0; }

void String::add_reference(StringData* data) { ++data->m_referenceCount; }

void String::remove_reference(StringData* data)
{
    --data->m_referenceCount;
    if (data->m_referenceCount == 0) free_buffer(data);
}

void String::allocate_buffer(uint length)
{
    uint blocks = (length + 1) >> 6;
    if (((length + 1) & 0x3f) != 0) ++blocks;
    auto* data = static_cast<StringData*>(Memory::allocate(blocks * 0x40 + static_cast<uint>(sizeof(StringData))));
    data->m_capacity = blocks * 0x40;
    data->m_length = length;
    data->m_referenceCount = 1;
    m_string = reinterpret_cast<char*>(data + 1);
}

void String::free_buffer(StringData* data) { Memory::deallocate(data); }
} // namespace online_demonware::bd
