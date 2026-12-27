// dwSetRichPresence glue (retail 005a1850, recomp commit 2cbd09a Game/Client/src/PC/cl_party_pc/cl_live_frame.cpp CL_dwSetRichPresence_desc):
// bdLobbyService::getRichPresence (009e6130, created on first use while the lobby is connected) then bdRichPresenceService::setInfo (009e8c40).
// The ONE Demonware write the plugin sends (owner decision 2026-12-04); see lobby/rich_presence.hpp.
#pragma once

#include "bd/lobby/rich_presence.hpp"

namespace online_demonware::bd
{
// Publishes `count` presence bytes; a null reference when the lobby is not connected (retail: no service, returns) or the dispatcher refused the pair.
Reference<RemoteTask> dw_set_rich_presence(uint controller_index, const void* rich_presence, uint count);
} // namespace online_demonware::bd
