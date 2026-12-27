// bdSecurityKeyMap (recomp Engine/Demonware/bdSocket/bdSocket_bdSecurityKeyMap.cpp: 0094d600, 0094d570, 0094d7c0, 0094d6f0, 0094d840,
// 0094d4a0, 0094d630; the hash map instantiation 0094cf30 put / 0094d090 remove / 0094d240 getIterator / 0094d3c0 resize is HashMap).
#include "bd/socket/security_key_map.hpp"

#include "bd/core/security_info.hpp"
#include "bd/core/truly_random.hpp"
#include "bd/platform/platform_log.hpp"

#include <vector>

namespace online_demonware::bd
{
uint SecurityIDHashingClass::get_hash(const SecurityID& id)
{
    // Retail 0094d240: ((((((ab1 * 0x1f + ab2) * 0x1f + ab3) * 0x1f + ab4) * 0x1f + ab5) * 0x1f + ab6) * 0x1f) + ab0 * 0x67e12cdf + ab7
    uint hash = id.ab[1];
    for (int index = 2; index <= 6; ++index) hash = hash * 0x1f + id.ab[index];
    return hash * 0x1f + static_cast<uint>(id.ab[0]) * 0x67e12cdfu + id.ab[7];
}

bool SecurityKeyMap::init_key(SecurityID* id, SecurityKey* key)
{
    TrulyRandomImpl::get_instance().get_random_ubyte8(id->ab, sizeof(id->ab));
    TrulyRandomImpl::get_instance().get_random_ubyte8(key->ab, sizeof(key->ab));
    char text[0x24] = {};
    SecurityInfo::to_string(*id, text, sizeof(text));
    BD_LOG(LogType::Info, "info/", "bdSocket/bdSecurityKeyMap", "Created bdSecurityID: %s", text);
    return true; // the key is deliberately not logged (retail logged it)
}

bool SecurityKeyMap::register_key(const SecurityID& id, const SecurityKey& key)
{
    char text[0x24] = {};
    SecurityInfo::to_string(id, text, sizeof(text));
    BD_LOG(LogType::Info, "info/", "bdSocket/bdSecurityKeyMap", "Putting bdSecurityID: %s", text);
    // bdHashMap::put: false (and the stored key kept) when the id already exists.
    if (m_map.contains(id))
    {
        BD_LOG(LogType::Info, "info/", "bdSocket/bdSecurityKeyMap", "bdSecurityID already present.");
        return false;
    }
    return m_map.put(id, key);
}

bool SecurityKeyMap::unregister_key(const SecurityID& id)
{
    if (m_listener != nullptr && m_map.contains(id)) m_listener->on_security_key_remove(id);
    const bool removed = m_map.remove(id);
    char text[0x24] = {};
    SecurityInfo::to_string(id, text, sizeof(text));
    BD_LOG(LogType::Info, "info/", "bdSocket/bdSecurityKeyMap", "Removing bdSecurityID: %s", text);
    if (!removed) BD_LOG(LogType::Info, "info/", "bdSocket/bdSecurityKeyMap", "bdSecurityID not present.");
    return removed;
}

bool SecurityKeyMap::get(const SecurityID& id, SecurityKey* key) const
{
    const bool found = m_map.get(id, key);
    char text[0x24] = {};
    SecurityInfo::to_string(id, text, sizeof(text));
    BD_LOG(LogType::Info, "info/", "bdSocket/bdSecurityKeyMap", "Searching for bdSecurityID: %s", text);
    if (!found) BD_LOG(LogType::Info, "info/", "bdSocket/bdSecurityKeyMap", "bdSecurityID not present");
    return found;
}

bool SecurityKeyMap::contains(const SecurityID& id) const
{
    const bool found = m_map.contains(id);
    char text[0x24] = {};
    SecurityInfo::to_string(id, text, sizeof(text));
    BD_LOG(LogType::Info, "info/", "bdSocket/bdSecurityKeyMap", found ? "Found bdSecurityID: %s" : "bdSecurityID: %s not present.", text);
    return found;
}

void SecurityKeyMap::clear()
{
    if (m_listener != nullptr)
    {
        // The listener may call back into the map (the router unregisters addresses); iterate a snapshot of the ids.
        std::vector<SecurityID> ids;
        for (const auto& entry : m_map) ids.push_back(entry.first);
        for (const SecurityID& id : ids) m_listener->on_security_key_remove(id);
    }
    m_map.clear();
}
} // namespace online_demonware::bd
