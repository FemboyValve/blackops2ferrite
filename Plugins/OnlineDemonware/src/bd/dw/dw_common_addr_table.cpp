// dwNet endpoint table (recomp game-side functions listed in dw_common_addr_table.hpp).
#include "bd/dw/dw_common_addr_table.hpp"

#include "bd/core/common_addr_info.hpp"
#include "bd/core/security_info.hpp"
#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
namespace
{
constexpr uint kNetPort = 0x1370; // the port the game's netadr carries for Demonware peers (4976)

void format_in_addr(uint in_addr, char* out, uint size)
{
    bd_snprintf(out, size, "%u.%u.%u.%u:%u", in_addr & 0xff, (in_addr >> 8) & 0xff, (in_addr >> 16) & 0xff, (in_addr >> 24) & 0xff, kNetPort);
}
} // namespace

DwCommonAddrTable::DwCommonAddrTable()
{
    init();
}

void DwCommonAddrTable::init()
{
    for (Slot& slot : m_slots) slot.m_groupIndex = -1;
}

int DwCommonAddrTable::find_group(const SecurityID& id) const
{
    for (uint index = 0; index < kMaxGroups; ++index)
        if (m_groups[index].m_active && m_groups[index].m_securityID == id) return static_cast<int>(index);
    return -1;
}

const char* DwCommonAddrTable::register_group(const SecurityID& id)
{
    // Retail scans all 64 groups: an active group with this id ends the scan (warning only); otherwise the LAST inactive group is used.
    int free_group = -1;
    for (uint index = 0; index < kMaxGroups; ++index)
    {
        if (!m_groups[index].m_active)
        {
            free_group = static_cast<int>(index);
        }
        else if (m_groups[index].m_securityID == id)
        {
            char text[0x12] = {};
            SecurityInfo::to_string(id, text, sizeof(text));
            BD_LOG(LogType::Warning, "warn/", "dw/net", "Security ID %s already registered.", text);
            return nullptr;
        }
    }
    if (free_group < 0)
    {
        print();
        return "No free addr handle groups";
    }
    Group& group = m_groups[free_group];
    ++group.m_useCount;
    group.m_active = true;
    group.m_securityID = id;
    return nullptr;
}

const char* DwCommonAddrTable::unregister_group(const SecurityID& id)
{
    const int group_index = find_group(id);
    if (group_index < 0) return nullptr;
    Group& group = m_groups[group_index];
    ++group.m_useCount;
    group.m_active = false;
    group.m_securityID = SecurityID(); // retail copies a default-constructed bdSecurityID over it
    for (Slot& slot : m_slots)
    {
        if (slot.m_groupIndex == group_index)
        {
            slot.m_addr.reset();
            slot.m_groupIndex = -1;
        }
    }
    return nullptr;
}

uint DwCommonAddrTable::to_in_addr(uint group_index, uint slot_index) const
{
    const Group& group = m_groups[group_index];
    const Slot& slot = m_slots[slot_index];
    const uint value = (((((group_index & 0x3fu) | (group.m_useCount << 7)) << 8 | (slot.m_useCount & 0xffu)) << 9) | (slot_index & 0x1ffu)) * 2;
    uint fix = 0;
    if ((value & 0xffu) == 0) fix = 0xffu;                // retail: (char)value == 0
    if ((value & 0xff000000u) == 0) fix |= 0xff000000u;   // retail: (value & 0xff000000) == 0
    return (fix & 0x1000001u) | value;
}

bool DwCommonAddrTable::from_in_addr(uint in_addr, uint* group_index, uint* slot_index) const
{
    const uint group = (in_addr >> 0x12) & 0x3f;
    if ((m_groups[group].m_useCount & 0x7f) != (in_addr >> 0x19)) return false;
    const uint slot = (in_addr >> 1) & 0x1ff;
    if (m_slots[slot].m_groupIndex != static_cast<int>(group)) return false;
    if (static_cast<uchar>(in_addr >> 10) != static_cast<uchar>(m_slots[slot].m_useCount)) return false;
    *group_index = group;
    *slot_index = slot;
    return true;
}

uint DwCommonAddrTable::register_endpoint(const Endpoint& endpoint, const char** error)
{
    const Reference<CommonAddr> address = endpoint.get_common_addr(); // holds the address for the whole call (retail AddRef)
    const int group_index = find_group(endpoint.get_security_id());
    if (group_index < 0)
    {
        print();
        *error = "Attempted to register an endpoint with an unregistered security ID";
        return 0;
    }
    uint slot_index = (address.get() != nullptr ? address->get_hash() : 0) & (kMaxSlots - 1);
    int free_slot = -1;
    for (uint probe = 0; probe < kMaxSlots; ++probe)
    {
        const Slot& slot = m_slots[slot_index];
        if (slot.m_groupIndex == group_index)
        {
            if (slot.m_addr.get() != nullptr && address.get() != nullptr && *slot.m_addr == *address)
                return to_in_addr(static_cast<uint>(group_index), slot_index);
        }
        else if (slot.m_groupIndex == -1 && free_slot == -1)
        {
            free_slot = static_cast<int>(slot_index);
        }
        if (++slot_index == kMaxSlots) slot_index = 0;
    }
    if (free_slot == -1)
    {
        print();
        *error = "No free common addr slots in group";
        return 0;
    }
    Slot& slot = m_slots[free_slot];
    ++slot.m_useCount;
    slot.m_groupIndex = group_index;
    slot.m_addr = address;
    return to_in_addr(static_cast<uint>(group_index), static_cast<uint>(free_slot));
}

const char* DwCommonAddrTable::deregister_endpoint(const Endpoint& endpoint)
{
    const Reference<CommonAddr> address = endpoint.get_common_addr();
    const int group_index = find_group(endpoint.get_security_id());
    if (group_index < 0)
    {
        print();
        return "Attempted to deregister an endpoint with an unregistered security ID";
    }
    uint slot_index = (address.get() != nullptr ? address->get_hash() : 0) & (kMaxSlots - 1);
    for (uint probe = 0; probe < kMaxSlots; ++probe)
    {
        Slot& slot = m_slots[slot_index];
        if (slot.m_groupIndex == group_index && slot.m_addr.get() != nullptr && address.get() != nullptr && *slot.m_addr == *address)
        {
            slot.m_addr.reset();
            slot.m_groupIndex = -1;
            return nullptr;
        }
        if (++slot_index == kMaxSlots) slot_index = 0;
    }
    print();
    return "Attempted to deregister common addr that was not registered";
}

std::vector<SecurityID> DwCommonAddrTable::get_active_group_ids() const
{
    std::vector<SecurityID> ids;
    for (const Group& group : m_groups)
        if (group.m_active) ids.push_back(group.m_securityID);
    return ids;
}

void DwCommonAddrTable::clear_slots()
{
    for (Slot& slot : m_slots)
    {
        slot.m_groupIndex = -1;
        slot.m_addr.reset();
        ++slot.m_useCount;
    }
}

uint DwCommonAddrTable::check_connections()
{
    uint in_use = 0;
    for (Slot& slot : m_slots)
    {
        if (slot.m_groupIndex == -1) continue;
        // Only the table itself references the address: no handle or connection uses it any more.
        if (slot.m_addr.get() != nullptr && slot.m_addr->get_reference_count() == 1)
        {
            slot.m_addr.reset();
            ++slot.m_useCount;
            slot.m_groupIndex = -1;
        }
        else
        {
            ++in_use;
        }
    }
    return in_use;
}

void DwCommonAddrTable::print() const
{
    uint groups_active = 0;
    uint slots_active = 0;
    for (uint group_index = 0; group_index < kMaxGroups; ++group_index)
    {
        const Group& group = m_groups[group_index];
        if (!group.m_active)
        {
            BD_LOG(LogType::Info, "info/", "dw/net", "%u: Inactive", group_index);
            continue;
        }
        ++groups_active;
        char sec_text[0x12] = {};
        SecurityInfo::to_string(group.m_securityID, sec_text, sizeof(sec_text));
        BD_LOG(LogType::Info, "info/", "dw/net", "%u: Active. useCount %u, securityID %s", group_index, group.m_useCount, sec_text);
        for (uint slot_index = 0; slot_index < kMaxSlots; ++slot_index)
        {
            const Slot& slot = m_slots[slot_index];
            if (slot.m_groupIndex != static_cast<int>(group_index) || slot.m_addr.get() == nullptr) continue;
            char brief[0x400] = {};
            CommonAddrInfo::get_brief_info(slot.m_addr, brief, sizeof(brief));
            char netadr[0x20] = {};
            format_in_addr(to_in_addr(group_index, slot_index), netadr, sizeof(netadr));
            BD_LOG(LogType::Info, "info/", "dw/net", "  %3u: useCount %u, refCount %d", slot_index, slot.m_useCount, slot.m_addr->get_reference_count());
            BD_LOG(LogType::Info, "info/", "dw/net", "       netadr: %s", netadr);
            BD_LOG(LogType::Info, "info/", "dw/net", "       commonaddr: %s", brief);
            ++slots_active;
        }
    }
    BD_LOG(LogType::Info, "info/", "dw/net", "%u/%u endpoints active", slots_active, kMaxSlots);
    BD_LOG(LogType::Info, "info/", "dw/net", "%u/%u groups active\n", groups_active, kMaxGroups);
}
} // namespace online_demonware::bd
