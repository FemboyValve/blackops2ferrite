// bdCommonAddrInfo (recomp bdCore/bdCore_bdCommonAddrInfo.cpp: 009263f0 getBriefInfo(bdCommonAddr*), 00926560 getBriefInfo(bdReference),
// 009265f0 getInfo(bdCommonAddr*), 009267c0 getInfo(bdReference)). In retail getInfo reads the NAT type through the ICF-folded
// getter named bdConnectionStore::getStatus (= bdCommonAddr::m_natType, offset 0x1c) and the hash through bdConnection::getStatus
// (offset 0x20 = m_hash); the labels BD_NAT_OPEN / BD_NAT_MODERATE / BD_NAT_STRICT are the retail strings.
#include "bd/core/common_addr_info.hpp"

#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
namespace
{
// Retail "advance" step after each snprintf: a failed or overlong write cuts the text at the end of the buffer.
void advance(char*& cursor, char* end, int written, uint capacity)
{
    if (written < 1 || static_cast<std::ptrdiff_t>(end - cursor) < written)
    {
        cursor = end - 1;
        if (capacity != 0) *cursor = '\0';
    }
    else cursor += written;
}
} // namespace

uint CommonAddrInfo::get_brief_info(const CommonAddr& addr, char* out, uint size)
{
    char* const end = out + size;
    char text[24];
    int written;
    if (addr.get_public_addr().get_address().is_valid())
    {
        addr.get_public_addr().to_string(text, 0x16);
        written = bd_snprintf(out, size, "Public Addr: %s\n", text);
    }
    else if (addr.get_local_addrs().size() == 0) written = bd_snprintf(out, size, "Empty Common Addr\n");
    else
    {
        char list[120];
        char* cursor = list;
        char* const list_end = list + sizeof(list);
        for (uint i = 0; i < addr.get_local_addrs().size(); ++i)
        {
            cursor += addr.get_local_addr_by_index(i).to_string(cursor, static_cast<uint>(list_end - cursor));
            cursor += bd_snprintf(cursor, static_cast<uint>(list_end - cursor), ", ");
        }
        cursor[-2] = '\0'; // drop the trailing ", "
        written = bd_snprintf(out, size, "Local Addr: %s\n", list);
    }
    char* cursor = out;
    advance(cursor, end, written, size);
    return static_cast<uint>(cursor - out);
}

uint CommonAddrInfo::get_brief_info(const Reference<CommonAddr>& addr, char* out, uint size)
{
    return addr.get() != nullptr ? get_brief_info(*addr.get(), out, size) : 0;
}

uint CommonAddrInfo::get_info(const CommonAddr& addr, char* out, uint size)
{
    char* const end = out + size;
    char* cursor = out;
    const char* nat = "**UNKNOWN**";
    switch (addr.get_nat_type())
    {
    case NATType::Open: nat = "BD_NAT_OPEN"; break;
    case NATType::Moderate: nat = "BD_NAT_MODERATE"; break;
    case NATType::Strict: nat = "BD_NAT_STRICT"; break;
    default: break;
    }
    advance(cursor, end, bd_snprintf(cursor, static_cast<uint>(end - cursor), "NAT Type: %s\n", nat), size);
    advance(cursor, end, bd_snprintf(cursor, static_cast<uint>(end - cursor), "%u Local Addrs Found: \n", addr.get_local_addrs().size()), size);
    char text[24];
    for (uint i = 0; i < addr.get_local_addrs().size(); ++i)
    {
        addr.get_local_addrs()[i].to_string(text, 0x16);
        advance(cursor, end, bd_snprintf(cursor, static_cast<uint>(end - cursor), "Local Addr %u :  %s \n", i, text), size);
    }
    addr.get_public_addr().to_string(text, 0x16);
    advance(cursor, end, bd_snprintf(cursor, static_cast<uint>(end - cursor), "Public Addr :  %s \n", text), size);
    advance(cursor, end,
        bd_snprintf(cursor, static_cast<uint>(end - cursor), "Addr is loopback : %s  -- Addr Hash : %u \n", addr.is_loopback() ? "TRUE" : "FALSE",
            addr.get_hash()),
        size);
    return static_cast<uint>(cursor - out);
}

uint CommonAddrInfo::get_info(const Reference<CommonAddr>& addr, char* out, uint size)
{
    return addr.get() != nullptr ? get_info(*addr.get(), out, size) : 0;
}
} // namespace online_demonware::bd
