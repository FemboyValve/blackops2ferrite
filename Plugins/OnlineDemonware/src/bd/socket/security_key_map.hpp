// bdSecurityKeyMap (chunk C3a): security id -> session key table of the socket router. The lobby service hands out (id, key) pairs
// (dwRegisterSecIDAndKey); the DTLS associations look the keys up when they derive their session keys. When a key is removed the
// registered listener (the router) is told first so it can drop the association that used it.
// Recomp: Engine/Demonware/bdSocket/bdSocket_bdSecurityKeyMap.cpp (0094d600 ctor, 0094d570 clear, 0094d7c0 contains, 0094d6f0 get,
// 0094d840 initKey, 0094d4a0 registerKey, 0094d630 unregisterKey; bdHashMap<bdSecurityID,bdSecurityKey,bdHashingClass> is HashMap here).
//
// NOT RETAIL, security: retail logged the security KEY (hex) on every registerKey / get / initKey at info level. Session keys are never
// logged here; the ids still are (they are not secret).
#pragma once

#include "bd/core/containers.hpp"
#include "bd/core/security_id.hpp"
#include "bd/core/security_key.hpp"
#include "bd/core/types.hpp"

namespace online_demonware::bd
{
// bdSecurityKeyMapListener: notified before a key leaves the map (unregister_key for a present id, and once per entry in clear()).
class SecurityKeyMapListener
{
public:
    virtual ~SecurityKeyMapListener() = default;
    virtual void on_security_key_remove(const SecurityID& id) = 0;
};

// bdHashingClass for bdSecurityID: retail hash h = ((((((ab[1]*31 + ab[2])*31 + ab[3])*31 + ab[4])*31 + ab[5])*31 + ab[6])*31
// + ab[0]*0x67e12cdf + ab[7]) (the odd association of the decompiled expression is kept; the value only picks the bucket).
struct SecurityIDHashingClass
{
    static uint get_hash(const SecurityID& id);
};

class SecurityKeyMap
{
public:
    SecurityKeyMap() : m_listener(nullptr) {}
    SecurityKeyMap(const SecurityKeyMap&) = delete;
    SecurityKeyMap& operator=(const SecurityKeyMap&) = delete;

    // Fills `id` (8 bytes) and `key` (16 bytes) from the OS entropy source (TrulyRandomImpl). Always true.
    static bool init_key(SecurityID* id, SecurityKey* key);

    // False (logged "bdSecurityID already present.") when the id exists; the stored key is then left unchanged.
    bool register_key(const SecurityID& id, const SecurityKey& key);
    // Calls the listener first when the id is present. False when absent (logged).
    bool unregister_key(const SecurityID& id);
    bool get(const SecurityID& id, SecurityKey* key) const;
    bool contains(const SecurityID& id) const;
    // Notifies the listener for every entry, then empties the map.
    void clear();

    void set_listener(SecurityKeyMapListener* listener) { m_listener = listener; }
    SecurityKeyMapListener* get_listener() const { return m_listener; }
    uint size() const { return m_map.size(); }

private:
    HashMap<SecurityID, SecurityKey, SecurityIDHashingClass> m_map;
    SecurityKeyMapListener* m_listener;
};
} // namespace online_demonware::bd
