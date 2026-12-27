// dwRecordEvent (chunk C5a; recomp dw/dwRecordEvent.cpp: 00534eb0 dwRecordEventFormat, 00534e80 dwRecordEventString; dwRecordEventMixed 00534db0 is in
// the recomp's source_part49.cpp). Glue between the title and bdEventLog. Allowlist: every record = (0x43, 5) Telemetry / REFUSED (this client sends no
// telemetry); the functions exist so the title's call sites have a destination and the refusal is counted.
// RECOVERY FIX kept (dwRecordEventMixed, S9-WIRE): the bdEventInfo and bdEventLogID objects live on the stack of the call (the recovered code constructed
// them inside buffers that were too small); here they are ordinary locals, and the task result row is NOT registered for a single event (retail passes a
// null id array).
#pragma once

#include "bd/lobby/event_log.hpp"

#include <cstdarg>

namespace online_demonware::bd
{
Reference<RemoteTask> dw_record_event_mixed(uint controller_index, uint category, bool is_binary, const uchar* event_desc, uint length);
Reference<RemoteTask> dw_record_event_string(uint controller_index, uint category, const char* event);
Reference<RemoteTask> dw_record_event_format(uint controller_index, uint category, const char* format, ...);
} // namespace online_demonware::bd
