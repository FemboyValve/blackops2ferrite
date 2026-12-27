// dwYouTube glue. Recomp: dw/dwYouTube.cpp (00536c50, 00536cd0, 00536d40).
#include "bd/dw/dw_you_tube.hpp"

#include "bd/dw/dw_utils.hpp"
#include "bd/lobby/lobby_service.hpp"
#include "bd/lobby/you_tube.hpp"

namespace online_demonware::bd
{
namespace
{
YouTube* get_you_tube(uint controller_index)
{
    LobbyService* lobby = dw_get_lobby(controller_index);
    return lobby != nullptr ? lobby->get_service<YouTube>("bdLobbyService::getYouTube") : nullptr;
}
} // namespace

Reference<RemoteTask> dw_you_tube_register_account(uint controller_index, YouTubeAuthorizationCode* auth_code)
{
    YouTube* you_tube = get_you_tube(controller_index);
    if (you_tube == nullptr) return Reference<RemoteTask>();
    return you_tube->start_account_registration(auth_code);
}

Reference<RemoteTask> dw_you_tube_unregister_account(uint controller_index)
{
    YouTube* you_tube = get_you_tube(controller_index);
    if (you_tube == nullptr) return Reference<RemoteTask>();
    return you_tube->unregister();
}

Reference<RemoteTask> dw_you_tube_upload(uint controller_index, ulong64 file_id, bool is_private)
{
    YouTube* you_tube = get_you_tube(controller_index);
    if (you_tube == nullptr) return Reference<RemoteTask>();
    return you_tube->upload_video(file_id, is_private, 0, nullptr);
}
} // namespace online_demonware::bd
