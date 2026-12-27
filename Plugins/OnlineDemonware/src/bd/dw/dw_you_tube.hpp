// dwYouTube (chunk C5b; recomp dw/dwYouTube.cpp: 00536c50 dwYouTubeRegisterAccount, 00536cd0 dwYouTubeUnregisterAccount, 00536d40 dwYouTubeUpload).
// Thin glue between the title and bdYouTube (see dw_twitch.hpp). All three calls are refused writes (service 0x21): the returned task is empty and the
// refusal is logged by the allowlist dispatcher. The upload passes no developer tags (retail: a null tag list).
#pragma once

#include "bd/lobby/remote_task.hpp"
#include "bd/lobby/you_tube_authorization_code.hpp"

namespace online_demonware::bd
{
Reference<RemoteTask> dw_you_tube_register_account(uint controller_index, YouTubeAuthorizationCode* auth_code);
Reference<RemoteTask> dw_you_tube_unregister_account(uint controller_index);
Reference<RemoteTask> dw_you_tube_upload(uint controller_index, ulong64 file_id, bool is_private);
} // namespace online_demonware::bd
