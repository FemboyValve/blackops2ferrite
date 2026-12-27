// dwSetRichPresence glue. Recomp: Game/Client/src/PC/cl_party_pc/cl_live_frame.cpp (CL_dwSetRichPresence_desc, retail 005a1850).
#include "bd/dw/dw_rich_presence.hpp"

#include "bd/dw/dw_utils.hpp"

namespace online_demonware::bd
{
Reference<RemoteTask> dw_set_rich_presence(uint controller_index, const void* rich_presence, uint count)
{
    if (rich_presence == nullptr || count == 0) return Reference<RemoteTask>();
    LobbyService* lobby = dw_get_lobby(controller_index);
    RichPresenceService* service = lobby != nullptr ? lobby->get_service<RichPresenceService>("bdLobbyService::getRichPresence") : nullptr;
    if (service == nullptr) return Reference<RemoteTask>();
    return service->set_info(rich_presence, count);
}
} // namespace online_demonware::bd
