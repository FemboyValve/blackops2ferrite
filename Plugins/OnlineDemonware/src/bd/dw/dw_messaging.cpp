// dwMessaging glue. Recomp: dw/dwMessaging.cpp. The task starts in bdMessaging through the allowlist RemoteTaskDispatcher (Messaging / Refused).
#include "bd/dw/dw_messaging.hpp"

#include "bd/dw/dw_utils.hpp"
#include "bd/platform/platform_log.hpp"

#include <cstring>
#include <vector>

namespace online_demonware::bd
{
Reference<RemoteTask> dw_instant_send_message(uint controller_index, ulong64 recipient_uid, char msg_type, const void* message, uint message_size)
{
    if (message_size > kDwMaxInstantMessage)
    {
        BD_LOG(LogType::Error, "err/", "dw", "Message too large in dwInstantSendMessage, max is %u, tried %u", kDwMaxInstantMessage, message_size);
        return Reference<RemoteTask>();
    }
    LobbyService* lobby = dw_get_lobby(controller_index);
    Messaging* messaging = lobby != nullptr ? lobby->get_service<Messaging>("bdLobbyService::getMessaging") : nullptr;
    if (messaging == nullptr) return Reference<RemoteTask>();
    std::vector<uchar> framed(message_size + 2);
    framed[0] = '1';
    framed[1] = static_cast<uchar>(msg_type);
    if (message_size != 0 && message != nullptr) std::memcpy(framed.data() + 2, message, message_size);
    Reference<RemoteTask> task = messaging->send_global_instant_messages(&recipient_uid, 1, framed.data(), static_cast<uint>(framed.size()));
    if (!task) BD_LOG(LogType::Error, "err/", "dw", "DW call failed immediately in dwInstantSendMessage.");
    return task;
}
} // namespace online_demonware::bd
