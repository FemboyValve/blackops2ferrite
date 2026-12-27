// bdDispatcher + bdDispatchInterceptor (chunk C2, recomp bdConnection_bdDispatcher.cpp: 0094cc50 ctor, 009c7ec0 process).
// The connection store calls process() for every connection; each message that arrived in order goes to the interceptors in registration
// order until one of them consumes it (returns true).
#pragma once

#include "bd/connection/received_message.hpp"
#include "bd/core/containers.hpp"

namespace online_demonware::bd
{
// bdDispatchInterceptor (vtable +4 = the receive hook; the recomp's class has no source file of its own).
class DispatchInterceptor
{
public:
    virtual ~DispatchInterceptor() = default;
    // True = the message was consumed (the remaining interceptors do not see it).
    virtual bool receive_message(const ReceivedMessage& message) = 0;
};

class Dispatcher
{
public:
    Dispatcher() = default;

    void process(const Reference<Connection>& connection);
    // Not in the recomp (registration is inlined in bdSocketRouter / bdNet callers): the array behind m_interceptors.
    void register_interceptor(DispatchInterceptor* interceptor) { m_interceptors.push_back(interceptor); }
    void unregister_interceptor(DispatchInterceptor* interceptor);
    // Forgets every interceptor (bdConnectionStore shutdown calls bdDispatcher::reset, an inlined array clear).
    void reset() { m_interceptors.clear(); }
    uint get_interceptor_count() const { return m_interceptors.size(); }

private:
    FastArray<DispatchInterceptor*> m_interceptors;
};
} // namespace online_demonware::bd
