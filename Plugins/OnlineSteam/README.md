# OnlineSteam

A process-scoped native runtime plugin that registers the `STEAM` online platform with the engine's online services
(`ferrite_online_platform_abi.h`, contract 1.0) over the Steamworks SDK 1.63. It lives in this project only: the Steamworks
SDK under `Thirdparty/steamworks-1.63` is never copied into the engine, the editor, the templates or the SDK.

## What it implements

| Service | Mapping |
|---|---|
| Identity | One local user per context (Client: the Steam user; GameServer: the dedicated server identity). Ids are the 8 byte little-endian SteamID64, text form is the decimal SteamID64. Sign-in state follows `BLoggedOn`. |
| Auth | `GetAuthSessionTicket` (Audience `SERVER_IDENTITY` binds the ticket to the server's SteamID; `NONCE` gives an unbound ticket; `SERVICE` is not supported). `BeginAuthSession` + `ValidateAuthTicketResponse_t`, `EndAuthSession`, `CancelAuthTicket`. |
| Privileges | `MULTIPLAYER` is allowed while logged on to Steam; every other privilege is `NOT_SUPPORTED`. |
| Moderation | Block list and `is_blocked` from the friend relationship (blocked / ignored). No text filter. |
| Sessions | Party and Match are both Steam lobbies (one regular lobby per user: `CONCURRENT_PARTY_AND_MATCH` is false). Search uses `RequestLobbyList` with a bucket filter. Details below. |
| Matchmaking | None (null table): Steam has no service matchmaking; the engine matchmaker searches lobbies. |
| Connections | `ISteamNetworkingSockets` P2P (Steam relay): one listen socket per purpose, batched `SendMessages`, one poll group per receive group, lanes, real-time status, ping locations. |
| Presence | Rich presence (`status`, free key/values, `connect` for the join info). |
| Social | Friends list, overlay invite dialog, lobby invite, profile and store overlay, played-with marks. |
| Process state | `SteamServersConnected/Disconnected`, overlay activation, relay network failure. |

Not provided: kick enforcement, service matchmaking, localized presence tokens, login / sign-in UI / linked accounts, several
local users, text filter, dedicated server listing (a `create` from a GameServer context is `NOT_SUPPORTED`).

### Sessions as lobbies

Visibility: `invite_only` is Private; advertised + friends is Public; friends only is FriendsOnly; advertised but not to friends
is Invisible. Lobby data: `ferrite_kind`, `ferrite_bucket`, `ferrite_inprogress`, `ferrite_game_host`, session attributes as
`a.<key>` with a type prefix (`s:`, `i:`, `d:`, `b:`), and a plain decimal twin `n.<key>` for INT64 (32 bit range) and BOOL
attributes so numeric lobby list filters work. Member attributes are `m.<key>` plus `ferrite_mkeys`. Filters: STRING with
EQ / NE, INT64 (32 bit range) and BOOL with EQ NE LT LE GT GE NEAR; DOUBLE filters answer `NOT_SUPPORTED`. The lobby owner is
reported only to members (`owner_known`). The game host is stored in `ferrite_game_host` and announced through
`SetLobbyGameServer` (`LobbyGameCreated_t`).

### Connections: purpose to virtual port

`""` is virtual port 0, otherwise `0x100 + (FNV-1a-32(purpose) & 0x3FFFFFFF)` (`game` is 38393863, `party` is 507358871).
The remote identity of a connection is reported as authenticated unless Steam flags it unauthenticated.

### Launch and join

`+connect_lobby <id>` becomes an `INVITE_ACCEPTED` intent and `+connect <string>` a `JOIN_REQUESTED` intent after the first
pump. `set_join_info` writes the rich presence `connect` key (Steam passes it as `+connect <string>`, so keep it free of
spaces and at most 255 bytes).

## Settings (`Plugins[OnlineSteam].Settings`, project scope)

| Id | Default | Meaning |
|---|---|---|
| `AppIds` | (absent) | Per-product app ids, an object in the project file: `{"multiplayer": 202990, "zombies": 212910}`. When present, the product is chosen by the launch argument (below) and `AppId` is not used. The object is edited in the `.femproj` (the settings page cannot show an object). |
| `ProductArgument` | `product` | The launch argument that names the product: `--product=multiplayer` or `--product multiplayer` (the last one wins). |
| `ProductAliases` | (absent) | Optional short names, `{"mp": "multiplayer", "zm": "zombies"}`. |
| `AppId` | 480 | The Steam app id when `AppIds` is absent. The plugin sets `SteamAppId` / `SteamGameId` in the process environment before `SteamAPI_InitFlat`; there is no `steam_appid.txt`. |
| `GameServerPort`, `QueryPort` | 27015, 27016 | Ports a dedicated server reports to Steam. |
| `RelayNetworkAccess` | true | Starts the relay probes at startup. |
| `RestartIfNotLaunchedBySteam` | false | Calls `SteamAPI_RestartAppIfNecessary`. Never done for app 480. |

## One process, one product

A game with several Steam apps (Black Ops II: Multiplayer 202990, Zombies 212910) runs one product per process, because
Steam is initialised once per process, before the graphics device (so the overlay can hook), and never again. `pre_init` reads
the product from the process command line and sets `SteamAppId` / `SteamGameId` for it. With `AppIds` configured and no
product argument the plugin does not initialise Steam at all: `pre_init` does nothing and `initialize` answers
`SERVICE_UNAVAILABLE`, so identity falls back as routed (`Online.Fallback`, offline). The game shows its product chooser
first and starts again with the argument (`Engine.RequestRelaunch("--product=zombies")`); switching product later is the same
relaunch. A dedicated server needs the argument too. An unknown product name is treated like none. The decision lives in
`src/product_selection.hpp` (no Steamworks needed); `tests/product_selection_tests.cpp` checks it (the build line is at the top
of that file).

## App 480 limits (a project without `AppIds`)

480 is Valve's shared test app (Spacewar). There is no store page, no depots of your own, lobbies and lobby searches are shared
with every developer using 480 (the `ferrite_bucket` filter keeps this game's lobbies apart), and the Steam client must be
running and logged in. A dedicated server logs on anonymously; no Steam client is needed for it.

## Packaging

`steam_api64.dll` (Windows), `libsteam_api.so` (Linux) or `libsteam_api.dylib` (macOS) must sit next to the plugin binary
(`Binaries/`). The build stages it from `Thirdparty/steamworks-1.63/redistributable_bin`; the library is loaded at runtime from
`Binaries/`, then from the vendored redistributable folder (development checkout), then from the system loader path. A missing
library or symbol fails `initialize` with a message and the engine falls back as routed (`Online.Fallback`). The plugin is not
built for Android.

## Licensing

The Steamworks SDK is under Valve's Steamworks SDK Access Agreement and stays inside this project plugin
(`Thirdparty/steamworks-1.63`). It is never copied into the engine or the SDK, and the engine and SDK carry no Steam headers or
libraries.
