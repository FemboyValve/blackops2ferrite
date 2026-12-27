// dwMessaging (chunk C5a; recomp dw/dwMessaging.cpp: 005324c0 dwInstantSendMessage; dwInstantSendTestMessage / dwProcessNotifications and the
// dwLobbyEventHandler overrides are game glue (console command, notification list, UI toasts) and are not ported). Glue between the title and
// bdMessaging. Allowlist: dwInstantSendMessage = (6, 0x12) Messaging / REFUSED.
// The message is framed as [ '1' (0x31), msgType, payload ] (at most 0xffe payload bytes) and sent to ONE recipient.
#pragma once

#include "bd/lobby/messaging.hpp"

namespace online_demonware::bd
{
constexpr uint kDwMaxInstantMessage = 0xffe;
// Refused by the allowlist; also refused when the payload exceeds kDwMaxInstantMessage (an error is logged, like retail).
Reference<RemoteTask> dw_instant_send_message(uint controller_index, ulong64 recipient_uid, char msg_type, const void* message, uint message_size);
} // namespace online_demonware::bd
