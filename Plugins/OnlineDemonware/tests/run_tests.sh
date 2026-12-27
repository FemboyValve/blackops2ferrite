#!/bin/sh
# POSIX counterpart of run_tests.ps1: builds the standalone OnlineDemonware tests into $TMPDIR/od_tests and runs them.
set -e
here="$(cd "$(dirname "$0")" && pwd)"; plugin="$(dirname "$here")"
out="${TMPDIR:-/tmp}/od_tests"; mkdir -p "$out"
cxx="${CXX:-c++}"; cc="${CC:-cc}"
tp="$plugin/Thirdparty"
flags="-std=c++20 -Wall -Wextra -I$plugin/src -I$plugin/src/bd/dispatch -pthread"
tp_objs=""
if [ -f "$tp/libtomcrypt/src/headers/tomcrypt.h" ]; then
  # Unmodified upstream C (same selection as Thirdparty/online_demonware_thirdparty.buildscript), compiled once into $out/tp.
  flags="$flags -I$tp/libtomcrypt/src/headers -I$tp/libtommath -DLTM_DESC -DUSE_LTM -DLTC_NO_FILE"
  if [ ! -f "$out/tp/done_o2" ]; then
    mkdir -p "$out/tp"
    for f in $(find "$tp/libtomcrypt/src" "$tp/libtommath" -maxdepth 8 -name '*.c'         ! -name aes_tab.c ! -name safer_tab.c ! -name twofish_tab.c ! -name whirltab.c ! -name sober128tab.c ! -name gmp_desc.c ! -name tfm_desc.c         ! -path '*/math/fp/*'); do
      $cc -c -w -O2 -DLTC_SOURCE -DLTM_DESC -DUSE_LTM -DLTC_NO_FILE -I"$tp/libtomcrypt/src/headers" -I"$tp/libtommath" "$f"         -o "$out/tp/$(echo "$f" | md5sum | cut -c1-12)_$(basename "$f" .c).o"
    done
    touch "$out/tp/done_o2"
  fi
  tp_objs="$(ls "$out"/tp/*.o)"
fi
$cxx $flags "$plugin/tests/remote_task_dispatcher_tests.cpp" "$plugin/src/bd/dispatch/remote_task_dispatcher.cpp" -o "$out/dispatcher_tests"
"$out/dispatcher_tests"
$cxx $flags "$plugin/tests/c1_foundation_tests.cpp" "$plugin"/src/bd/core/*.cpp "$plugin"/src/bd/platform/*.cpp $tp_objs -o "$out/c1_tests"
"$out/c1_tests"
# C3a: the router parts that need no DTLS association / NAT client, plus the dwNet endpoint table.
$cxx $flags "$plugin/tests/c3a_router_tests.cpp" "$plugin/src/bd/dw/dw_common_addr_table.cpp" \
    "$plugin/src/bd/socket/addr_handle_ref_wrapper.cpp" "$plugin/src/bd/socket/address_map.cpp" "$plugin/src/bd/socket/packet_buffer.cpp" \
    "$plugin/src/bd/socket/security_key_map.cpp" "$plugin/src/bd/socket/service_bandwidth_arbitrator.cpp" "$plugin/src/bd/socket/socket_router_config.cpp" \
    "$plugin"/src/bd/core/*.cpp "$plugin"/src/bd/platform/*.cpp $tp_objs -o "$out/c3a_tests"
"$out/c3a_tests"
# C3b: NAT traversal / NAT type / IP discovery / QoS / UPnP / dwQoS (loopback UDP sockets only, no internet).
c3b_socket=""
for name in ip_discovery_client ip_discovery_config ip_discovery_packet ip_discovery_packet_reply nat_trav_client nat_trav_client_data nat_trav_listener \
    nat_traversal_packet nat_type_discovery_client nat_type_discovery_config nat_type_discovery_packet nat_type_discovery_packet_reply qos_payload \
    qos_probe qos_probe_listener qos_reply_packet qos_request_packet service_bandwidth_arbitrator; do c3b_socket="$c3b_socket $plugin/src/bd/socket/$name.cpp"; done
$cxx $flags "$plugin/tests/c3b_nat_qos_tests.cpp" "$plugin/src/bd/dw/dw_qos.cpp" $c3b_socket \
    "$plugin/src/bd/net/upnp.cpp" "$plugin/src/bd/net/upnp_config.cpp" "$plugin/src/bd/net/upnp_device.cpp" \
    "$plugin"/src/bd/core/*.cpp "$plugin"/src/bd/platform/*.cpp $tp_objs -o "$out/c3b_tests"
"$out/c3b_tests"
# C4: lobby core, auth, remote tasks, anticheat, HTTP wrapper (POSIX backend is a stub), dwUtils (loopback TCP only, no internet).
c4_lobby=""
for name in task_byte_buffer remote_task remote_task_manager lobby_connection lobby_service lobby_error_code auth_common auth_ticket auth_service \
    auth_service_steam anti_cheat anti_cheat_challenge anti_cheat_challenge_param anti_cheat_challenges anti_cheat_responses client_anticheat_report \
    title_utilities http_wrapper_base http_wrapper_curl; do c4_lobby="$c4_lobby $plugin/src/bd/lobby/$name.cpp"; done
$cxx $flags "$plugin/tests/c4_lobby_tests.cpp" "$plugin/src/bd/dw/dw_utils.cpp" "$plugin/src/bd/dispatch/remote_task_dispatcher.cpp" $c4_lobby \
    "$plugin"/src/bd/core/*.cpp "$plugin"/src/bd/platform/*.cpp $tp_objs -o "$out/c4_tests"
"$out/c4_tests"
# C2: connection layer + DTLS packets/association. The classes that need the socket router chunk are compiled only when its sources exist
# (then src/bd/socket/*.cpp is linked too and the test is built with -DC2_FULL). Loopback only, no network.
c2_srcs=""
c2_extra=""
for f in "$plugin"/src/bd/connection/*.cpp "$plugin"/src/bd/dtls/*.cpp; do
  name="$(basename "$f" .cpp)"
  if [ ! -f "$plugin/src/bd/socket/socket_router.cpp" ]; then
    case "$name" in connection|loopback_connection|dispatcher|unicast_connection|connection_store|dtls_association) continue;; esac
  fi
  c2_srcs="$c2_srcs $f"
done
if [ -f "$plugin/src/bd/socket/socket_router.cpp" ]; then
  c2_srcs="$c2_srcs $(ls "$plugin"/src/bd/socket/*.cpp | tr '\n' ' ')"
  c2_extra="-DC2_FULL"
fi
$cxx $flags $c2_extra "$plugin/tests/c2_connection_tests.cpp" $c2_srcs "$plugin"/src/bd/core/*.cpp "$plugin"/src/bd/platform/*.cpp $tp_objs -o "$out/c2_tests"
"$out/c2_tests"
# C5b: leagues, Twitch, YouTube, UCD, content streaming, vote rank, Misc/*, extra push decoder, dispatcher rows (needs C4 lobby core + C5a StatsInfo/FileMetaData).
c5b_srcs=""
for name in task_byte_buffer remote_task remote_task_manager lobby_connection lobby_service lobby_error_code auth_common auth_ticket auth_service \
    auth_service_steam anti_cheat anti_cheat_challenge anti_cheat_challenge_param anti_cheat_challenges anti_cheat_responses client_anticheat_report \
    title_utilities http_wrapper_base http_wrapper_curl league twitch you_tube vote_rank ucd ucd_account_info ucd_public_key_info content_streaming \
    content_streaming_base extra_push_handler stats_info file_meta_data; do c5b_srcs="$c5b_srcs $plugin/src/bd/lobby/$name.cpp"; done
for name in dw_utils dw_twitch dw_you_tube dw_vote match_recorder; do c5b_srcs="$c5b_srcs $plugin/src/bd/dw/$name.cpp"; done
$cxx $flags "$plugin/tests/c5b_extra_tests.cpp" "$plugin/src/bd/dispatch/remote_task_dispatcher.cpp" $c5b_srcs \
    "$plugin"/src/bd/core/*.cpp "$plugin"/src/bd/platform/*.cpp $tp_objs -o "$out/c5b_tests"
"$out/c5b_tests"
# C5a: matchmaking search, stats read, storage + pooled storage, key archive, DML, group, event log, messaging, bandwidth test, the dw glue and the
# dispatcher rows (rules_lobby_services.inc). Needs the C4 lobby core. No network (a fake lobby link).
c5a_lobby=""
for name in task_byte_buffer remote_task remote_task_manager lobby_connection lobby_service lobby_error_code auth_common auth_ticket auth_service \
    auth_service_steam anti_cheat anti_cheat_challenge anti_cheat_challenge_param anti_cheat_challenges anti_cheat_responses client_anticheat_report \
    title_utilities http_wrapper_base http_wrapper_curl match_making match_making_info stats stats_info storage file_meta_data pooled_storage \
    key_archive dml group event_log messaging bandwidth_test bandwidth_test_results; do c5a_lobby="$c5a_lobby $plugin/src/bd/lobby/$name.cpp"; done
c5a_dw=""
for name in dw_utils dw_match_making dw_stats dw_storage dw_messaging dw_record_event; do c5a_dw="$c5a_dw $plugin/src/bd/dw/$name.cpp"; done
$cxx $flags "$plugin/tests/c5a_services_tests.cpp" "$plugin/src/bd/dispatch/remote_task_dispatcher.cpp" $c5a_dw $c5a_lobby \
    "$plugin"/src/bd/core/*.cpp "$plugin"/src/bd/platform/*.cpp $tp_objs -o "$out/c5a_tests"
"$out/c5a_tests"
# D2: the sign-in decisions (src/login_flow.cpp) against a fake engine host, plus the auth request / reply of the C4 lobby core. No network.
abi="$plugin/../../../../FerriteEngine/include/FerriteRuntime/online"
$cxx $flags -I"$abi" "$plugin/tests/d2_login_tests.cpp" "$plugin/src/login_flow.cpp" "$plugin/src/bd/dw/dw_utils.cpp" \
    "$plugin/src/bd/dispatch/remote_task_dispatcher.cpp" $c4_lobby \
    "$plugin"/src/bd/core/*.cpp "$plugin"/src/bd/platform/*.cpp $tp_objs -o "$out/d2_tests"
"$out/d2_tests"
# E3: the retail packet framing of the Demonware transport (src/platform_wire.cpp). No engine, no network.
$cxx $flags "$plugin/tests/e3_transport_tests.cpp" "$plugin/src/platform_wire.cpp" -o "$out/e3_tests"
"$out/e3_tests"
# product argument (header only)
$cxx $flags "$plugin/tests/product_argument_tests.cpp" -o "$out/product_argument_tests"
"$out/product_argument_tests"
# E3: the DTLS DATA packet against the recomp's formulas (golden bytes). No network.
$cxx $flags "$plugin/tests/e3_dtls_data_tests.cpp" "$plugin/src/platform_wire.cpp" "$plugin"/src/bd/dtls/dtls_data.cpp "$plugin"/src/bd/dtls/dtls_header.cpp \
    "$plugin"/src/bd/core/*.cpp "$plugin"/src/bd/platform/*.cpp $tp_objs -o "$out/e3_dtls_tests"
"$out/e3_dtls_tests"
