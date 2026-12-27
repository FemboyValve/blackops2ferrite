// dwNet (chunk C3a): the glue between the game's network layer and bdNet. The game addresses peers through a netadr (DwNetAdr here)
// whose IPv4 field is a pseudo address from the endpoint table (dw_common_addr_table.hpp); dwNet sends/receives through the socket router
// with the wire framing [length uint16 little endian][payload] and keeps the title's start/stop/pump sequence.
// Recomp: Engine/Demonware/dw/dwNet.cpp (005336c0 dwCheckConnections, 00533df0 dwCloseConnection, 005340d0 dwCommonAddrToInAddr,
// 00533a00 dwCommonAddrToNetadr, 00533fe0 dwCommonAddrToString, 005341b0 dwGetConnectionTaskStatus, 00533c40 dwNetadrToAddrHandle,
// 00533f20 dwNetadrToCommonAddr, 00532c10 dwNetInit, 00532d20 dwNetPump, 00532930 dwNetStart, 00532cb0 dwNetStop, 00534260 dwPrintAddrGroups,
// 005338f0 dwRecvFrom, 00533740 dwRegisterSecIDAndKey, 005337c0 dwSendTo, 00533d80 dwUnregisterSecIDAndKey).
//
// Differences from the recomp (the C file used engine globals and engine calls):
//  * The global critical section is a std::recursive_mutex owned by DwNet; the endpoint table and the status variables are members.
//  * Com_Error / Live_DelayedComError become the error handler (set_error_handler); the default logs the message. As in retail the lock
//    is released BEFORE the handler runs.
//  * dwPlatformInit (the game's local address lookup) is replaced by default_platform_init, overridable with set_platform_init.
//  * The console command "dwPrintAddrs" is not registered here (print_addr_groups() is the command body).
//  * The G_ExitAfterConnectPaths early-out of dwRecvFrom is a game switch and is not part of the protocol client.
#pragma once

#include "bd/core/common_addr.hpp"
#include "bd/core/referencable.hpp"
#include "bd/core/security_id.hpp"
#include "bd/core/security_key.hpp"
#include "bd/core/types.hpp"
#include "bd/dw/dw_common_addr_table.hpp"
#include "bd/net/net.hpp"
#include "bd/socket/addr_handle.hpp"

#include <mutex>

namespace online_demonware::bd
{
// DWNetStatus.
enum class DwNetStatus : int
{
    ErrorStartFailed = 0,
    ErrorNoLocalIp = 1,
    NotStarted = 2,
    StartingLan = 3,
    StartedLan = 4,
    StartingOnline = 5,
    StartedOnline = 6,
    LinkReset = 7,
};

// netadrtype_t.
enum class DwNetAdrType : int
{
    Bot = 0,
    Bad = 1,
    Loopback = 2,
    Broadcast = 3,
    Ip = 4,
};

// taskCompleteResults.
enum class DwTaskResult : int
{
    NotComplete = 0,
    Complete = 1,
    Error = 2,
};

// The parts of the game's netadr_t that dwNet reads and writes.
struct DwNetAdr
{
    DwNetAdrType m_type = DwNetAdrType::Bad;
    uint m_inaddr = 0; // the pseudo address of the endpoint table (loopback: 127.0.0.1)
    ushort m_port = 0;
    ushort m_serverID = 0;
};

// Values dwNet writes into a netadr for a Demonware peer.
constexpr ushort kDwNetAdrPort = 0x1370;  // 4976
constexpr ushort kDwNetServerId = 0x457;
constexpr uint kDwLoopbackInAddr = 0x7f000001u;
// Largest payload dwSendTo accepts (the framed packet must fit the 0x4f0 byte buffer: 2 bytes length + payload).
constexpr uint kDwMaxSendPayload = 0x4ee;

// Severity of a dwNet error report (retail: Com_Error ERR_FATAL / ERR_DROP and Live_DelayedComError).
enum class DwNetErrorKind : int
{
    Fatal = 0,
    Drop = 1,
    Delayed = 2,
};

class DwNet
{
public:
    using ErrorHandler = void (*)(DwNetErrorKind kind, const char* message);
    // Fills the params' local addresses; 0 = success (retail dwPlatformInit contract: non-zero makes dwNet fall back to 127.0.0.1).
    using PlatformInit = int (*)(NetStartParams* params);

    static DwNet& get_instance();

    // Retail dwPlatformInit of the client: the first IPv4 address of the machine's own host name.
    static int default_platform_init(NetStartParams* params);

    void set_error_handler(ErrorHandler handler) { m_errorHandler = handler; }
    void set_platform_init(PlatformInit init) { m_platformInit = init != nullptr ? init : &DwNet::default_platform_init; }

    void net_init();
    // Starts LAN (online = false) or online networking; a start request that matches the running mode is ignored, the other mode
    // restarts bdNet.
    void net_start(bool online);
    void net_stop();
    void net_pump();
    DwNetStatus get_net_status() const { return m_netStatus; }
    bool get_online_failed() const { return m_onlineFailed; }

    // Frees endpoint slots nobody uses any more; returns the number of slots in use.
    int check_connections();
    bool close_connection(const DwNetAdr& adr);
    // Pseudo / real IPv4 (network order dword) of the common address in a 37 byte buffer; 0 when it cannot be read.
    uint common_addr_to_in_addr(const uchar* common_addr_buf);
    // Registers the common address as an endpoint of `id`, connects to it and fills `adr`.
    bool common_addr_to_netadr(DwNetAdr* adr, const uchar* common_addr_buf, const SecurityID& id);
    // Writes the brief description of the common address into `out` (cleared first, up to 0x100 bytes) and returns its length.
    uint common_addr_to_string(const uchar* common_addr_buf, char* out, uint out_size);
    DwTaskResult get_connection_task_status(const DwNetAdr& adr);
    Reference<AddrHandle> netadr_to_addr_handle(const DwNetAdr& adr);
    // Serializes the peer's common address (37 bytes) and security id (optional).
    bool netadr_to_common_addr(const DwNetAdr& adr, uchar* common_addr_buf, SecurityID* id);
    void print_addr_groups();
    // Receives one framed packet: the length prefix is removed from `data`, `adr` identifies the sender. Negative = socket error / no data.
    int recv_from(DwNetAdr* adr, void* data, uint size);
    bool register_sec_id_and_key(const SecurityID& id, const SecurityKey& key);
    // Like register_sec_id_and_key, but an id that is already registered with the SAME key counts as registered (true): a session join followed by the
    // connection to its host, or a second connect to the same peer, registers the same pair twice. A different key for a known id stays false.
    bool ensure_sec_id_and_key(const SecurityID& id, const SecurityKey& key);
    // Sends `length` bytes framed as [length16][payload]. -9 not ready, -7 unknown address, -6 too large, -10 connection lost,
    // 0 connection still pending (nothing sent), else the router's send result.
    int send_to(uint length, const void* data, const DwNetAdr& adr);
    void unregister_sec_id_and_key(const SecurityID& id);
    Reference<CommonAddr> get_local_common_addr();

    DwCommonAddrTable& get_table() { return m_table; }

private:
    DwNet();
    void report_error(DwNetErrorKind kind, const char* message);
    // ClearCommonAddrGroups: frees every slot, unregisters the key and the group of every active security id.
    void clear_common_addr_groups();
    Reference<AddrHandle> netadr_to_addr_handle_locked(const DwNetAdr& adr);

    std::recursive_mutex m_lock;
    DwCommonAddrTable m_table;
    DwNetStatus m_netStatus;
    bool m_onlineFailed;
    bool m_inited;
    ErrorHandler m_errorHandler;
    PlatformInit m_platformInit;
};
} // namespace online_demonware::bd
