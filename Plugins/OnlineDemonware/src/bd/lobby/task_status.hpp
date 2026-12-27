// Shared status enums of the lobby layer (chunk C4). Values are the recomp enums (ghidra_types.h): bdStatus (remote task), Status
// (lobby connection), RecvState, and the bdAuthService status.
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
// bdStatus of a remote task / HTTP operation (BD_EMPTY .. BD_MAX_STATUS; BD_CANCELLED shares its value with BD_FAILED_TO_START).
enum class TaskStatus : int
{
    Empty = 0,
    Pending = 1,
    Done = 2,
    Failed = 3,
    TimedOut = 4,
    FailedToStart = 5,
    Cancelled = 5,
    MaxStatus = 6,
};

// bdLobbyConnection::Status.
enum class LobbyConnectionStatus : int
{
    NotConnected = 0,
    Connecting = 1,
    Connected = 2,
    Disconnecting = 3,
    Disconnected = 4,
};

// bdLobbyConnection::RecvState.
enum class RecvState : int
{
    ReadInit = 0,
    ReadSize = 1,
    ReadEncrypt = 2,
    ReadMessage = 3,
    ReadComplete = 4,
};

// bdAuthService status (BD_READY, BD_CONNECTING (= LobbyConnectionStatus::Connecting), BD_PENDING_REPLY).
enum class AuthStatus : int
{
    Ready = 0,
    Connecting = 1,
    PendingReply = 2,
};

// Message types of the lobby framing, byte after the header (bdLobbyService::pump / bdAuthService reply types).
enum class LobbyMessageType : uchar
{
    TaskReply = 1,         // BD_LOBBY_SERVICE_TASK_REPLY
    PushMessage = 2,       // BD_LOBBY_SERVICE_PUSH_MESSAGE
    LsgError = 3,          // received LSG error: uint32 error code
    LsgConnectionId = 4,   // received LSG connection id: uint64
    LsgTaskReply = 5,      // BD_LSG_SERVICE_TASK_REPLY
};
} // namespace online_demonware::bd
