// bdInetAddr (recomp bdCore/bdCore_bdInetAddr.cpp: 00925ec0 bdInetAddr(), 00925ee0 copy, 00926040 (const char*), 00926060 (uint),
// 00925ed0 ~bdInetAddr (poisons with 0xdeadbeef; not ported), 00926010 Any, 00925fe0 deserialize, 00925fa0 getInAddr, 00925f40 isValid,
// 00925fb0 serialize, 00925f10/00925f20 set, 00925f70 toString).
#include "bd/core/inet_addr.hpp"

#include "bd/core/byte_packer.hpp"

namespace online_demonware::bd
{
bool InetAddr::serialize(void* data, uint size, uint offset, uint* new_offset) const
{
    return BytePacker::append_buffer(data, size, offset, new_offset, m_addr.m_caddr, 4);
}

bool InetAddr::deserialize(const void* data, uint size, uint offset, uint* new_offset)
{
    return BytePacker::remove_buffer(data, size, offset, new_offset, m_addr.m_caddr, 4);
}

uint InetAddr::to_string(char* str, uint size) const { return is_valid() ? m_addr.to_string(str, size) : 0; }
} // namespace online_demonware::bd
