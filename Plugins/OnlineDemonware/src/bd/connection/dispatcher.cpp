// bdDispatcher (recomp bdConnection_bdDispatcher.cpp: 0094cc50 ctor, 009c7ec0 process).
#include "bd/connection/dispatcher.hpp"

namespace online_demonware::bd
{
void Dispatcher::process(const Reference<Connection>& connection)
{
    Reference<Message> message;
    while (connection->get_message_to_dispatch(&message))
    {
        const ReceivedMessage received(message, connection);
        for (uint index = 0; index < m_interceptors.size(); ++index)
        {
            if (m_interceptors[index]->receive_message(received)) break;
        }
    }
}

void Dispatcher::unregister_interceptor(DispatchInterceptor* interceptor)
{
    for (uint index = 0; index < m_interceptors.size(); ++index)
    {
        if (m_interceptors[index] == interceptor)
        {
            m_interceptors.remove_at(index);
            return;
        }
    }
}
} // namespace online_demonware::bd
