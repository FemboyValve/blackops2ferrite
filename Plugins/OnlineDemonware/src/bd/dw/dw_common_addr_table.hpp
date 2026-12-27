// dwNet's endpoint table (chunk C3a). The game addresses a Demonware peer through a netadr whose IPv4 field is a PSEUDO address: a handle
// that encodes (security-id group, slot in the group, use counts) and is resolved back to the peer's bdCommonAddr + security id.
// Recomp (game side, called only from dwNet): RegisterCommonAddrGroup 00533020 (source_part114.cpp), UnregisterCommonAddrGroup 00533260,
// FindCommonAddrGroup 00532ee0, RegisterEndpoint 005332f0, DeregisterEndpoint 00533520, CommonAddrToInAddr 00532f30,
// InAddrToCommonAddr 00532fb0, ClearCommonAddrGroups 00532e10, dwCheckConnections 005336c0, dwPrintAddrGroups 00534260.
//
// Layout of the pseudo address (kept; an address round-trips through to_in_addr / from_in_addr):
//   bit 0       forced 1 when the low byte would be zero (no zero octet at the end)
//   bits 1..9   slot index (512 slots)
//   bits 10..17 the slot's use count (low 8 bits): a re-registered slot invalidates the old address
//   bits 18..23 group index (64 groups; one group per registered security id)
//   bit 24      forced 1 when the top byte would be zero
//   bits 25..31 the group's use count (low 7 bits)
//
// RECOVERY FIX (retail, CommonAddrToInAddr): the decompile derived the slot index from the absolute address of the retail s_commonAddrs
// array, so InAddrToCommonAddr never found the entry and every lookup failed. This table owns its slots and uses the slot index.
// The probe order of the slot search starts at the common address' hash & 0x1ff (retail's client image uses 128 slots; the recomp's server
// image and this port use 512, which the encoding above has room for).
#pragma once

#include "bd/core/common_addr.hpp"
#include "bd/core/endpoint.hpp"
#include "bd/core/referencable.hpp"
#include "bd/core/security_id.hpp"
#include "bd/core/types.hpp"

#include <vector>

namespace online_demonware::bd
{
class DwCommonAddrTable
{
public:
    static constexpr uint kMaxGroups = 0x40;
    static constexpr uint kMaxSlots = 0x200;

    struct Group
    {
        SecurityID m_securityID;
        bool m_active = false;
        uint m_useCount = 0;
    };
    struct Slot
    {
        int m_groupIndex = -1; // -1 = free
        uint m_useCount = 0;
        Reference<CommonAddr> m_addr;
    };

    DwCommonAddrTable();

    // dwNetInit: every slot free.
    void init();
    // Index of the active group of `id`, or -1.
    int find_group(const SecurityID& id) const;
    // Activates a group for `id` (the highest free group index is used, like retail). Null on success (also when the id is already
    // registered: only a warning); an error text when all 64 groups are taken (the table is printed to the log).
    const char* register_group(const SecurityID& id);
    // Deactivates the group of `id` (its use count advances so old pseudo addresses stop resolving) and frees its slots. Always null.
    const char* unregister_group(const SecurityID& id);
    // Registers (or finds) the endpoint's slot in its security id's group and returns its pseudo address. 0 and *error set on failure.
    uint register_endpoint(const Endpoint& endpoint, const char** error);
    // Frees the endpoint's slot. Null on success, else an error text (the table is printed to the log).
    const char* deregister_endpoint(const Endpoint& endpoint);

    uint to_in_addr(uint group_index, uint slot_index) const;
    // False when the pseudo address does not resolve (unregistered, stale use counts or a free slot).
    bool from_in_addr(uint in_addr, uint* group_index, uint* slot_index) const;

    const Group& get_group(uint index) const { return m_groups[index]; }
    const Slot& get_slot(uint index) const { return m_slots[index]; }
    // The security ids of every active group.
    std::vector<SecurityID> get_active_group_ids() const;
    // First half of ClearCommonAddrGroups: frees every slot (use counts advance). Groups stay (the caller unregisters their keys).
    void clear_slots();
    // dwCheckConnections: frees every used slot whose common address nobody else references; returns the number of slots still in use.
    uint check_connections();
    // dwPrintAddrGroups: logs every group and its slots.
    void print() const;

private:
    Group m_groups[kMaxGroups];
    Slot m_slots[kMaxSlots];
};
} // namespace online_demonware::bd
