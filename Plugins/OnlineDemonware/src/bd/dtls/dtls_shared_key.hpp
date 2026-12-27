// The shared key derivation of bdDTLSAssociation::calculateSharedKey (recomp bdSocket_bdDTLSAssociation.cpp 00954fa0), split out of the class so
// it can be tested without a socket router (chunk C2; not a recomp class of its own).
//
// RECOVERY FIX (retail frame ebp-0x40..ebp-0x15, recomp comment): the hashed buffer is ONE contiguous 0x2c byte block: bdECCKey::generateSharedSecret
// zero pads the 28 byte ECDH secret up to the 0x2c byte buffer, the 16 byte security key is copied over bytes 28..43, and all 0x2c bytes are hashed
// with Tiger-192. As separate locals the pad overran the first one and cleared `this` (an access violation in tiger_done on COOKIE_ACK). The result
// (24 bytes) is the key of the association's 3DES cypher and its first 8 bytes are the "key tag" carried in every DTLS data packet.
#pragma once

#include "bd/core/ecc_key.hpp"
#include "bd/core/security_key.hpp"
#include "bd/core/types.hpp"

namespace online_demonware::bd
{
constexpr uint kDtlsSharedKeyBlockSize = 0x2c;
constexpr uint kDtlsSharedKeySize = 0x18;

// False (logged) when the ECDH computation or the hash fails. `shared_key` receives kDtlsSharedKeySize bytes.
bool derive_dtls_shared_key(ECCKey& ecc_key, const uchar* peer_public_key, uint peer_key_length, const SecurityKey& security_key, uchar* shared_key);
} // namespace online_demonware::bd
