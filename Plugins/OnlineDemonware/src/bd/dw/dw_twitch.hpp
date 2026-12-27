// dwTwitch (chunk C5b; recomp dw/dwTwitch.cpp: 00536410 dwTwitchRegisterAccount, 005364a0 dwTwitchUnregisterAccount).
// Thin glue between the title and bdTwitch: finds the controller's lobby service, calls the Twitch service. The retail functions then hand the remote
// task to the title's TaskManager2 (not a Demonware class); here the task is returned to the caller. Both calls are refused writes (service 0x1f):
// the returned task is empty and the refusal is logged by the allowlist dispatcher.
#pragma once

#include "bd/lobby/remote_task.hpp"

namespace online_demonware::bd
{
// Null when the controller has no connected lobby service or no token.
Reference<RemoteTask> dw_twitch_register_account(uint controller_index, const char* auth_token);
Reference<RemoteTask> dw_twitch_unregister_account(uint controller_index);
} // namespace online_demonware::bd
