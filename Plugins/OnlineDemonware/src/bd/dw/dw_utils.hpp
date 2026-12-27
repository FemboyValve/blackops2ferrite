// dwUtils (chunk C4; recomp dw/dwUtils.cpp: 00536520 bdStrlcpy, 00536900 dwConnectionErrorHandler, 005365e0 dwCreateLobby, 005367c0
// dwGetAuthService, 00536650 dwGetContentStreaming, 00536840 dwGetEventLog, 00536570 dwGetLobby, 00536710 dwGetLocalCommonAddr, 005366b0
// dwGetPooledStorage, 00536860 / 00536890 dwLobbyErrorCodeToString, 00536a10 dwRecordIPAddress, 00536af0 / 00536ac0 dwRecordIPAddressFailure /
// Success, 00536980 dwRecordIPAddressRequest).
//
// Thin glue between the engine and the lobby classes. Ported: bdStrlcpy, the auth service singleton (title id + port 0xc02), the per controller
// lobby services (dwGetLobby / dwCreateLobby), dwGetLocalCommonAddr and the error code text. NOT ported (recomp game glue): dwConnectionErrorHandler
// (UI string + Com_Error), dwRecordIPAddress* (TaskManager2 / LiveStorage glue; bdDML::recordIP is a Telemetry write, Refused by the allowlist),
// dwGetContentStreaming / dwGetEventLog / dwGetPooledStorage (they are lobby->get_service<T>() of the C5 service classes).
#pragma once

#include "bd/core/addr.hpp"
#include "bd/core/common_addr.hpp"
#include "bd/core/inet_addr.hpp"
#include "bd/core/referencable.hpp"
#include "bd/core/types.hpp"
#include "bd/lobby/auth_service.hpp"
#include "bd/lobby/lobby_error_code.hpp"
#include "bd/lobby/lobby_event_handler.hpp"
#include "bd/lobby/lobby_service.hpp"

#include <memory>

namespace online_demonware::bd
{
// bdStrlcpy: copies at most size-1 characters, always terminates (when size != 0), returns strlen(source).
uint bd_strlcpy(char* destination, const char* source, uint size);

// dwLobbyErrorCodeToString: text of an error code ("Unknown bdLobbyErrorCode" when it has none). The buffer variant copies at most 63 characters.
const char* dw_lobby_error_code_to_string(LobbyErrorCode code);
void dw_lobby_error_code_to_string(LobbyErrorCode code, char* buffer);

// dwGetAuthService: the process wide authentication service (created on first use for `title_id` at auth_addr:0xc02).
AuthService* dw_get_auth_service(const InetAddr& auth_addr, uint title_id);
void dw_destroy_auth_service();

// dwGetLobby / dwCreateLobby: one LobbyService per controller index (kMaxControllers). dwCreateLobby replaces the existing one. The event handler
// (retail: s_eventHandler[controller]) is registered with the service.
constexpr uint kMaxControllers = 4;
LobbyService* dw_get_lobby(uint controller_index, LobbyEventHandler* event_handler = nullptr);
LobbyService* dw_create_lobby(uint controller_index, LobbyEventHandler* event_handler = nullptr);
void dw_destroy_lobbies();

// dwGetLocalCommonAddr: the local node's common address (public IP included). The owner of the network singleton (chunk C3a's bdNet, wired by the
// ABI adapter) installs the provider; it must pump the net until it is no longer pending (retail 00536710 did) and return the address.
//
// RECOVERY FIX (retail 00536769-005367a1): the by-value result of bdNet::getLocalCommonAddr is owned by the caller's Reference; the recomp released
// the temporary through a lost stack slot (an access violation writing into .text). Here the Reference simply owns the object.
using LocalCommonAddrProvider = Reference<CommonAddr> (*)(void* user);
void dw_set_local_common_addr_provider(LocalCommonAddrProvider provider, void* user);
Reference<CommonAddr> dw_get_local_common_addr();

// RECOVERY FIX 7 of the build 163 report (LiveStats_GetConsoleDetails, 007e32d0): the console details report carries the REAL public IP, taken
// from dwGetLocalCommonAddr()'s owned Reference and bdInetAddr::getInAddr() of its public address. False (and *address untouched) when the local
// address is not known yet. `internal_address` receives the 4 address bytes as the u64 the report field expects (network order bytes in the low
// dword, like retail's bdInAddr value).
bool dw_get_local_public_in_addr(InAddr* address);
bool dw_get_local_public_address_u64(ulong64* internal_address);
} // namespace online_demonware::bd
