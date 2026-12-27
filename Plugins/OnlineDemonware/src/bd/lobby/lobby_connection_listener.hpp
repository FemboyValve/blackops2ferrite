// bdLobbyConnectionListener (chunk C4; recomp bdLobby/bdLobbyConnectionListener.cpp: 0093f780 ctor, 0093f790 dtor). Header only.
// Retail vtable: slot 0 dtor, 1 onConnect, 2 onConnectFailed, 3 onDisconnect (all take the connection by bdReference).
#pragma once

#include "bd/core/referencable.hpp"

namespace online_demonware::bd
{
class LobbyConnection;

class LobbyConnectionListener
{
public:
    LobbyConnectionListener() = default;
    virtual ~LobbyConnectionListener() = default;
    virtual void on_connect(Reference<LobbyConnection> connection) = 0;
    virtual void on_connect_failed(Reference<LobbyConnection> connection) = 0;
    virtual void on_disconnect(Reference<LobbyConnection> connection) = 0;
};
} // namespace online_demonware::bd
