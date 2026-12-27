// bdRunnable (recomp bdCore/bdCore_bdRunnable.cpp: 009d0e90 bdRunnable, 009d0ea0 ~bdRunnable, 009d0ec0 start, 009d0eb0 stop).
#include "bd/core/runnable.hpp"

namespace online_demonware::bd
{
Runnable::Runnable() : m_stop(false) {}
Runnable::~Runnable() = default;
void Runnable::start() { m_stop = false; }
void Runnable::stop() { m_stop = true; }
} // namespace online_demonware::bd
