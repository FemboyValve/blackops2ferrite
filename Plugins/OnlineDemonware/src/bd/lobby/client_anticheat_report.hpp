// client_anticheat_report (chunk C4; recomp bdLobby/bdLobby_client_anticheat_report.cpp + client_anticheat_report.h: the reconstructed
// SDK function ClientAntiCheat_ReportConsoleDetails, MP 00a42de0 / ZM 00a3f5f0 in the older images). Evidence:
// docs/CLIENT_ANTICHEAT_RESTORATION_NOTES.md of the recomp.
//
// reportConsoleDetails = service 0x26 task 4 (allowlist kind ConsoleDetailsReport, Allowed). Wire (typed buffer, service byte raw, task byte
// typed): blob(16) platform id, u32 platform, u32 build, u64 identifier, u64 controllerId, u64 internalAddress, blob(6) MAC.
//  * Default platform id (the PC getter at MP 00a4a670): first 8 bytes = 0x756b5b3 (little endian u64), the other 8 bytes zero.
//  * RECOVERY FIX 7 of the build 163 report (LiveStats_GetConsoleDetails, 007e32d0): the caller must keep dwGetLocalCommonAddr()'s
//    owned bdReference and bdInetAddr::getInAddr() results alive while it fills internalAddress, so consoleinfo carries the REAL public IP
//    (dw_utils.hpp: dw_get_local_public_in_addr). This function only serialises what it is given.
//  * Retail: platform 2 / build 0x1cf6f4 (multiplayer), platform 3 / build 0x1d0723 (zombies); the build comes from the title update.
#pragma once

#include "bd/core/exe_keys.hpp"
#include "bd/lobby/anti_cheat.hpp"

namespace online_demonware::bd
{
struct ConsoleDetailsDefaults
{
    uint platform;
    uint build;
};
// The platform/build values the retail client reports (CLIENT_ANTICHEAT_RESTORATION_NOTES.md); protocol facts of the title update.
ConsoleDetailsDefaults console_details_defaults(GameProduct product);

struct ConsoleDetails
{
    uint platform = 0;
    uint build = 0;
    ulong64 identifier = 0;
    uchar mac[6] = {};
    ulong64 controller_id = 0;
    ulong64 internal_address = 0;
    // 16 platform id bytes; null = the default PC id.
    const uchar* platform_id = nullptr;
};

// Serialises and starts the report; the returned task is empty when the writes failed, the dispatcher refused or the start failed.
Reference<RemoteTask> client_anticheat_report_console_details(AntiCheat* service, const ConsoleDetails& details);
} // namespace online_demonware::bd
