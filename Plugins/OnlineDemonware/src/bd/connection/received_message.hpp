// bdReceivedMessage (chunk C2, recomp bdConnection_bdReceivedMessage.cpp: 009cb380 ctor; 00948730 dtor). A message together with the
// connection it arrived on, handed to the dispatch interceptors.
#pragma once

#include "bd/connection/connection.hpp"
#include "bd/connection/message.hpp"

namespace online_demonware::bd
{
class ReceivedMessage
{
public:
    ReceivedMessage(const Reference<Message>& message, const Reference<Connection>& connection) : m_message(message), m_connection(connection) {}

    const Reference<Message>& get_message() const { return m_message; }
    const Reference<Connection>& get_connection() const { return m_connection; }

private:
    Reference<Message> m_message;
    Reference<Connection> m_connection;
};
} // namespace online_demonware::bd
