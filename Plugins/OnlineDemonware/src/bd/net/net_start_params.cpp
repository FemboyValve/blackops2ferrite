// bdNetStartParams (recomp Engine/Demonware/bdNet/bdNet_bdNetStartParams.cpp: 009446d0).
#include "bd/net/net_start_params.hpp"

namespace online_demonware::bd
{
NetStartParams::NetStartParams()
    : m_onlineGame(false),
      m_gamePort(0xc02),
      m_socket(nullptr),
      m_natTravPort(0xc02),
      m_overrideNATType(NATType::Open),
      m_useAnyIP(true),
      m_threadStackSize(0)
{
    m_natTravHosts.push_back(String("stun.us.demonware.net"));
    m_natTravHosts.push_back(String("stun.eu.demonware.net"));
    m_natTravHosts.push_back(String("stun.jp.demonware.net"));
    m_natTravHosts.push_back(String("stun.au.demonware.net"));
}
} // namespace online_demonware::bd
