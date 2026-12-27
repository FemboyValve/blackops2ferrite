// bdAuthTicket (chunk C4; recomp bdLobby/bdLobby_bdAuthTicket.cpp: 009419d0 bdAuthTicket, 00941a30 deserialize).
//
// The decrypted 128 byte (packed) auth ticket. Packed wire layout, little endian (4+1+4+4+4+8+8+64+24+3+4 = 128):
//   magic u32, type u8, titleID u32, timeIssued u32, timeExpires u32, licenseID u64, userID u64, username[64], sessionKey[24],
//   usingHashMagicNumber[3] (default "U3\""), hash[4].
// RECOVERY FIX (client online research, 2026-12-02): the parser must read BOTH complete 64-bit ids and the 24 byte session key; a
// recovered stack alias in the ticket parser made the client not copy the server-issued session key -> BD_LOBBY_PROTOCOL_ERROR (113).
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
struct AuthTicket
{
    static constexpr uint kSerializedSize = 128;

    uint m_magicNumber = 0;
    uchar m_type = 0;
    uint m_titleID = 0;
    uint m_timeIssued = 0;
    uint m_timeExpires = 0;
    ulong64 m_licenseID = 0;
    ulong64 m_userID = 0;
    char m_username[64] = {};
    uchar m_sessionKey[24] = {};
    uchar m_usingHashMagicNumber[3] = {'U', '3', '"'};
    uchar m_hash[4] = {};

    // Reads the packed ticket from `buffer` (kSerializedSize bytes). Stops at the first short field like retail (the fields read before it
    // stay set). A null buffer is ignored. Returns whether the whole ticket was read (retail returned void).
    bool deserialize(const void* buffer);
};
} // namespace online_demonware::bd
