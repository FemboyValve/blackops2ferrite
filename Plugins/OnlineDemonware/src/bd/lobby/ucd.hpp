// bdUCD (chunk C5b; recomp bdLobby/bdLobby_bdUCD.cpp: 00934070 dtor, 009340d0 setPublicKey). Service object (Demonware "UCD", the publisher account
// service). The recomp client keeps only the key plumbing of it: the remote tasks of the account service are not present in the retail client, so this
// class can emit NO remote task (no dispatcher rows). The RSA key arrives from the server in a UCDPublicKeyInfo reply; nothing is embedded.
#pragma once

#include "bd/core/rsa_key.hpp"
#include "bd/lobby/remote_task_manager.hpp"
#include "bd/lobby/ucd_public_key_info.hpp"

namespace online_demonware::bd
{
class UCD
{
public:
    explicit UCD(RemoteTaskManager* remote_task_manager) : m_remoteTaskManager(remote_task_manager) { m_initPublicKeyResult.m_requestingUCDService = this; }
    UCD(const UCD&) = delete;
    UCD& operator=(const UCD&) = delete;

    // Imports the server public key. Sets m_keySet to the result; logs "Unable to import server public key - UCD will be unavailable" on a failed
    // import. A null key leaves the service unavailable and returns false.
    bool set_public_key(const uchar* key, uint key_size);
    bool is_key_set() const { return m_keySet; }
    UCDPublicKeyInfo* get_init_public_key_result() { return &m_initPublicKeyResult; }
    const RSAKey& get_rsa_key() const { return m_rsaKey; }

private:
    RemoteTaskManager* m_remoteTaskManager;
    UCDPublicKeyInfo m_initPublicKeyResult;
    RSAKey m_rsaKey;
    bool m_keySet = false;
};
} // namespace online_demonware::bd
