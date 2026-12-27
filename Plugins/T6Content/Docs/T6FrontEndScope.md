# T6 MP front end (LUI) — scope for the Ferrite C# port

Research summary (2026-09-25). Retail addresses are t6mp.exe; `BO2:` = E:\GitHub\BlackOps2, `mods` =
BO2:\Game\Client\Executable\modules. The retail reconstruction already draws and navigates the MP main menu
(commits 7aa2469, a4d5bbc, 5fb72e8): its C++ transcription in mods\{hks_pc,lui_pc,lui_cod_pc,cl_*} (with t6mp address
banners) is the reference to port — the Ghidra work does not need redoing.

## Facts
- Menu = LUI Lua on HavokScript: 324 compiled chunks, RawFile assets (0x29) in patch_mp + patch_ui_mp; retail VM
  (float32 numbers, lookup3 string hash, bytecode checksum, 52 opcodes used, no debug info). Stock Lua/MoonSharp can't
  run them (LUI_SCOPING.md:31-37,117-126; LUI_PORT_WORKBREAKDOWN.md:30-33).
- Init: LUI_CoD_Init 006bbf80 (lui_cod_init.cpp:195-308): white material + default font; LUI_Init 005501e0 (gcPause 100,
  stepMul 1000, 6 MB heap, openlibs, 15 globals, LUI_InitLuaStructures, require "LUI.LUI"); Engine table
  (LUI_CoD_RegisterFunctions 005f0710: 608 Engine.*, UIExpression 444 names, Dvar metatable); abort unless patch_ui_mp
  (0x8000000) is loaded; require T6.CoDRoot; root UIRootFull (720-unit height x aspect, perspective tanHalfFovY
  0.26602155 near 2 far 100); require T6.main, T6.ffotdmp; LUI_AddMenu(root,"main"). package.path
  "ui_mp/?.lua; ui/?.lua;" lowercased, DB_FindXAssetHeader(0x29,...).
- Open: UI_SetActiveMenu(lc,1) 005c2cb0 sends `open_menu {menuName="MainMenu"}`; opens one frame later.
- Frame: SCR_UpdateScreen -> ... -> LUI_CoD_RunFrame 004f58c0: Layout 006fc680 (systems idle offline, stick input,
  process_events, time deltas * lui_timescale, LUI_Layout) -> Render 006dad60 (LUI_CoD_RenderRoot 0096e610, element walk
  LUIElement_Render 0096b4c0, blur, ProjectionSet2D) -> incremental GC step.
- Element: LUIElement 0x148 (pool 0xc00) with LUIAnimationState 0xc8 (anchors, rect, zoom, rot, scale, RGBA,
  shaderVectors, material, font, ui3DWindow), 131-method table (~52 for first draw), quad cache.
- Rendering: ONE primitive R_AddCmdDrawUIQuads(material, n, xyz[4], st[4], color, stencil) for rects and glyphs
  (LUI builds glyph quads from Font_s itself, ^ colour codes, ^B fonticons, [{binding}], wrap/align) + scissor,
  viewport, clear, BeginView, ProjectionSet2D, shader constants, UI3D push/pop (r_rendercmds_lui.h:27-50).
- Engine API tiers (tools\lui\golden\tiers.json): T0 16/11/3, T1 27/13/4, T2 64/29/9 (+LockInput, SetUIActive,
  PlayMenuMusic, GetMaxControllerCount). Offline Live/stats constants; missing Engine names are silent no-ops via
  CoD.NullFunction — register the rest as loud traps.
- Input: keys -> LUI_CoD_KeyEvent 004aac20 -> `gamepad_button`/`key_shortcut` (arrows/Esc/wheel need key catcher 0x10
  set by Engine.LockInput); mouse -> `mousemove`/`mousedown`/`mouseup` in root units; sticks per frame. Focus logic is
  Lua. Needs raw key/char/pointer/wheel events in managed code + HID->BO2 keynum table.
- Sound: PlaySound/PlayMenuMusic can be no-ops initially.
- Pitfalls: LUI errors are swallowed in retail (add real logging); float32 semantics; patch_ui_mp required; game time 0
  on the front end; MainMenu opens a frame after UI_SetActiveMenu; retail cursor unresolved.

## Ferrite gap (fact)
Managed plugins/scripts have no UI/frame/raw-input access (GamePlugin.cs:7-15, ProjectInput.cs, Script.cs:22-27), but
native generic UI services exist (flat_host_client_services_factory.hpp: vertex :377, frame/texture/geometry/scissor/
blend/blur ~:696-708, play/stop sound ~:750, dispatch_input ~:781).

## Components (reference size)
A engine managed UI host bridge (M); A2 perspective/stencil UI vertices (S-M); B front-end zones + asset lookups (S);
C HKS VM in C# (XL, ~10-12k ref lines); D LUI core (L, ~7-8k); E LUI_CoD (M, ~3k); F bindings T0+T1 (M, ~3-4k);
G client glue/input (S-M); H sound (defer); I UI3D/blur/globe/lobbies (defer).
Acceptance: tools\lui\golden modules.txt (324), opcodes.txt, tiers.json; headless target "frame 2 builds MainMenu
(49 elements), 14 DrawUIQuads (lui_bkg, menu_mp_title_screen, labels)".

## HKS VM and UI Lua (research 2)
- UI Lua = RawFile (XAssetType 41) `*.lua` (always compiled HKS, no debug info): patch_mp 326 chunks / 2.78 MB,
  patch_ui_mp 153 / 2.02 MB (479 total, 12 duplicates); none in ui_mp/en_ui_mp/code_post_gfx/common. Front-end require
  closure (tools/lui/golden/modules.txt) = 324 chunks / 3.51 MB (185 patch_mp + 139 patch_ui_mp), 4,598 functions
  (T1 first draw 543, T2 main-menu 711). T6Content needs a DB_InitFrontendXAssets step (patch_ui_mp 0x8000000, ui_mp,
  en_ companions; confirm against 0051f880).
- Header 14 bytes: 1B 'Lua' 51 0D(HKS fmt 13) 01(LE) 04 04(size_t, 8 accepted) 04 04(float32) 00 00 00; then int 13 +
  13 type records. Function: nups, numparams, is_vararg, maxstack, sizecode, pad to 4, code, constants (tags 0 nil,
  1 bool, 3 float32, 4 string len incl NUL), int dbg (+hash), nprotos (hks_undump.cpp:419-510, readBytecode 00460080).
- Load path: LUI_RequireModule 004406d0 -> package_require 00961440 (lowercase, _LOADED, loaders) -> vm_loader 00967f30
  ('.'->'/', package.path "ui_mp/?.lua; ui/?.lua;") -> LUI_FindLuaRawFileAsset 00579380 -> hksL_loadfile_FastFile
  005822c0 -> hks_RawFileReader 005d1440 (lui_checksum_enabled zlib crc32) -> readBytecode.
- Reference VM: mods\hks_pc (21 files, 15,325 lines, t6mp-address banners; 53 loud HKS_TRAPs for unused features).
  HKS vs Lua 5.1: 8-byte tagged values, float32 numbers (cvtss2si/fistp int conversion), 92 opcodes (op = ins>>25, A 8b,
  C 9b@8, B 8b@17, Bx 17b@8, sBx = Bx-0xffff), _S/_N/_BK/_I/_C/_M/_R1 forms, DATA words, self-specialising CALL/GETTABLE/
  SETTABLE/TAILCALL (mutable code), 52 opcodes used, vararg rotation, status codes, _VERSION "2011.3.1 r10778", hpairs,
  tables hash string keys by POINTER (pairs order depends on heap addresses; 18 chunks use pairs), tostring "%0.8g" and
  MSVC printf semantics.
- Recommendation (a1): transcribe hks_pc 1:1 to C# over an emulated 32-bit address space (uint pointers, dlmalloc over a
  6 MB LUI_Main block, like XMemory) so pointer-hashed iteration order, tostring addresses and GC order match. Rejected:
  Lua-5.1 reimplementation (guessing), MoonSharp/KeraLua/NLua (cannot load HKS), decompiling (loses fidelity).
- Acceptance gates: all 479 chunks parse exactly; LUI.LUI + T6.CoDRoot load; 259/324 modules without bindings, 324/324
  with; checksum aab960f7 (LUI.LUI+CoDRoot); MainMenu builds headlessly.
- Open: LUI_Main block base/alignment (affects pointer-hashed order); whether the C++ reconstruction is address-faithful;
  HUD checksum 0x30a5f3; unread binding bodies; exact front-end zone list/flags.

## UI assets and 2D rendering (research 3; measured with the plugin)
- Front-end zone set (DB_InitFrontendXAssets): patch_ui_mp (0x8000000), ui_mp (0x2000000), en_ui_mp (0x4000000);
  en_patch_ui_mp (1 asset) has no companion rule. Currently excluded by XAssetDatabase.Mp.cs:28-29.
- Inventory: fonts in en_code_post_gfx_mp `fonts/720/{consoleFont(16),extraSmallFont(20),smallItalicFont(20),smallFont(25),
  italicFont(25),normalFont(30),boldFont(38),bigFont(48),extraBigFont(60)}` (246/255 glyphs, no kerning, isScalingAllowed 0),
  material `fonts/720/gamefonts_pc` (techset sw4_2d_alphafont, atlas gamefonts_pc_720 512x1024 A8_UNORM, IPAK) + glow
  material; dev fonts in code_post_gfx/common. FontIcon `fonticon/buttons.csv` live in patch_mp (53 entries, 115 aliases).
  LocalizeEntry 13,726 live (en_patch 2475, en_code_post_gfx 11300, en_ui 306); 335 with ^n colours, 312 with ^B icons,
  167 with [{+bind}], 1448 with &&n. String tables (patch_mp): mp/mapstable.csv 17x34, gametypestable 11x42,
  rankicontable, didyouknow(1x89), statstable, attachmenttable... ui_mp holds 133 legacy menuDefs (not used by LUI).
- Font_s 36 B {fontName, pixelHeight, isScalingAllowed, glyphCount, kerningPairsCount, material, glowMaterial, glyphs,
  kerningPairs}; Glyph 24 B {u16 letter, s8 x0, s8 y0, u8 dx, u8 pw, u8 ph, pad, float s0,t0,s1,t1}; glyphs[0..95] =
  32..127 direct, [96..] sorted 1..31/128..255 (binary search), fallback glyphs[14] (R_GetCharacterGlyph,
  gfx_d3d_r_font.obj source.cpp:108-137). Path "fonts/%d/%s" with r_fontResolution forced 720. LUI default font smallFont
  (normalFont for languages 0xb/0xd). FontIcon lookup: Com_HashString or alias buttonHash, binary search, first entry
  with fontIconSize >= size, else $default.
- Every UI image is IPAK-streamed (plugin decodes all: BC1/2/3/5, RGBA8, A8). Key materials: white (code_post_gfx,
  $white), lui_loader (patch_mp, anim icon), logo, spinner_wedge, $default (patch_mp), menu_mp_background_main,
  lui_bkg/lui_glow_point/lui_grid (ui_mp); loadscreen_mp_<map> resident (code_post_gfx overridden by patch_mp; DLC in
  dlcN_load_mp).
- 2D draw: R_AddCmdDrawUIQuads (id 0x17) etc. all use RB_SetTessTechnique(material, 2) = TECHNIQUE_UNLIT; quads
  xyzw (x,y,0,1), one colour per vertex, indices (3,0,2)(2,0,1); batching by material/stencil/UI3D. Technique-2 state bits
  (ui_mp): 19288165/E00E0002 (alpha blend, cull back, no depth) 360, 19284165 (cull none) 164, 19218922 additive 38.
  Premultiplied materials (gameFlags & 0x1000) multiply RGB by alpha. LUI clip = scissor, else stencil rect
  (RB_SetUIStencilState source_part113.cpp:2033). Shaders: trivial = vertex colour * texture; alphafont = vertex colour
  with atlas coverage in alpha (A8, not SDF; sampler hash D2EEEEB8 unresolved); special sw4_2d_* shaders (yuv420, anim_icon
  (GAMETIME + FirstFrame/NumFrames/AnimSpeed), tile, globe, heatmap, crossfade...) — trivial+alphafont cover ~97%.
- LUI text (LUI_DrawText_desc lui_render.cpp:902-1180): scale = height/pixelHeight; per glyph quad (x+x0*s, y+y0*s,
  pw*s, ph*s), advance dx*s; font->material only (no glow); wrap at whitespace; align 2 centre / 3 right; tokens: skip
  0x14/0x15, ^0-^9 via CL_LookupColor keeping alpha (^7 restores base), ^B<name>^ FontIcon (size pixelHeight*xScale*s x
  pixelHeight*yScale*s on the baseline, white with text alpha), ^H/^I inline materials, UTF-8; [{+cmd}] replaced by key
  bindings first. g_color_table (server 00ad1960): ^0 000, ^1 (1,.2,.2), ^2 green, ^3 (1,1,.5), ^4 blue, ^5 cyan,
  ^6 (1,.36,1), ^7 white, ^8/^9 team colours at runtime.
- Screen space: LUI root = (0,0, displayHeight*aspect, displayHeight), perspective tan 0.26602155 near 2 far 100,
  elements in a 720-unit-high space scaled rootHeight/720. Legacy 640x480 ScrPlace not needed for LUI.
- Boot loader screen: SCR_DrawLoadingAndLogo (while cls.uiStarted == 0) clears black, draws lui_loader + logo.
- Plugin status (c37f0be9, 7ca1201d): front-end zones load/unload retail-faithfully (XAssetDatabase.FrontEnd.cs);
  asset APIs in Source/T6Content/Ui (T6UiAssets: raw files, fonts + glyph lookup, fonticons, localize, string tables,
  technique-2 materials with premultiplied flag and sampler resolution, image decode); T6MaterialExtractor handles
  technique 2 and the font sampler. Remaining: 2D special-shader semantics (GAMETIME, scriptVectors, sw4_2d_*), audio.

## Loading screen and menu -> match (research 4)
- Drawn entirely by LUI Lua: `ui_mp/t6/hud/loading.lua` (patch_mp, 22,921 B) `LUI.createMenu.Loading`, created as a child
  of the in-game `HUD` menu (ui_mp/t6/hud.lua) and removed on the LUI `first_snapshot` event (HUD_FirstSnapshot ->
  removeAllChildren). Native side only: loadscreen material + ls_* dvars, DB_GetLoadedFraction, async zone loading while
  frames draw, first_snapshot.
- Sequence (lobby START MATCH, PartyHost_StartMatch 006981c0 -> preload CL_Client_LevelLoadRestart_desc 007f4e50,
  cl_map_client.cpp:756-780): Com_SyncThreads; Com_Client_UnloadFrontEnd frees 0x1e000000 (ui_mp, en_ui_mp, patch_ui_mp)
  and re-inits LUI; CL_InitLoad (UI_SetMap); UI_SetLoadingScreenMaterial ("loadscreen_%s", music mus_load_%s);
  CL_MapLoading (connectionState 5); CL_ShutdownAll + R_Shutdown + Com_Restart + CL_InitRenderer; CL_InitUI ->
  LUI_CoD_Init(true) not-frontend branch: require T6.HUD, T6.ffotdmp, LUI_AddMenu(root,"HUD"); hud.lua creates Loading;
  CL_Com_LoadLevelFastFiles 005b4790 queues map + faction zones ASYNC on DB_Thread; frames keep drawing
  (CL_SCR_DrawScreenField: UI_DrawConnectScreen sets ls_gametype/ls_mapname/ls_maplocation/ls_status, LUI layout/render);
  when g_loadingAssets == 0 Party_RunFrame issues `map %s 1 %i` -> SV_SpawnServer(preloaded) (CM/world load, game VM);
  client connect -> CA_PRIMED holds until DB_GetLoadedFraction()==1.0 -> CL_FirstSnapshot -> first_snapshot -> HUD.
- Visuals (720-unit space): full-screen `loadscreen_<ui_mapname>` UIStreamedImage fading black->white over 1000 ms;
  gradient_top/bottom; map name (Big font, CoD.BOIIOrange), location (Condensed), gametype (Condensed, alpha .6); bottom
  panel with "did you know" tip (Default font; CoD.Loading.DidYouKnow tables, math.random, Engine.Localize), progress bar
  (setupLoadingBar: frac = cur*0.4 + min(prev,cur)*0.6 of DB_GetLoadedFraction), status label (ls_status, set only once
  fraction >= 1.0: EXE_AWAITING*), spinner lui_loader_32 after 19 s; timers start_loading 2000 ms, start_spinner 19000 ms.
- Strings: map display from mp/mapsTable.csv (col 0 load name, col 3 name, +_CAPS, _LOC), gametype from gametypesTable.
- DB_GetLoadedFraction: progress only for 0x8000 zones in 128 KB units; first zone weight 0.89-(n-1)*0.11, later zones
  0.11, +0.01; 1.0 when the last is complete (mp_raid n=3: map + 2 factions).
- Engine needs: async level-zone load with per-zone progress, 2D-only frames during load (retail keeps drawing on the
  render thread during blocking steps), no world while loading.
- MVP: set ui_mapname/ui_gametype, unload front end, load HUD+Loading via LUI, async map batch with retail progress,
  ls_* dvars, then enter the map and remove the menu at first frame. Open: bar container height, CoD colour constants,
  UIStreamedImage readiness.

## Ferrite viewport integration (2026-09-25, 31513a6d)
- `Source/T6Content/Ferrite/` (namespace `T6.Content.FerriteUi`): `LuiCanvasRenderSink` (ILuiRenderSink -> display-space
  canvas draws: BeginView viewProjection / ProjectionSet2D, RB_DrawUIQuadsCmd triangles, technique-2 pass-0 blend /
  colour write / image, RB_SetUIStencilState as exact clip rectangles, scissor), `LuiMaterialState`, `LuiStencilRegion`,
  `LuiCanvasPainter` (Canvas replay + texture cache), `T6KeyMap` (retail MapKey), `T6Client` (retail boot order; was
  T6FrontEnd).
  `T6ContentPlugin.FrontEnd.cs` registers the viewport client (UiOnly, OS cursor) when the project has no DefaultMap and
  no Gameplay.GameInstanceClass; the front end shares the plugin's XAssetDatabase and is retired before a level load.
- Shaders by pixel shader (zone bytecode): vertcolorsimple (technique set trivial_*) = tex * colour; sw4_2d_alphafont =
  (1,1,1,tex.a) * colour. UI3D windows and the blur: see "UI3D windows and the popup blur".

## Special 2D shaders (2026-09-25)
- sw4_2d_holotable_grid (ui_holotable_grid), sw4_2d_holotable_grid2 (ui_holotable_grid2/3) and sw4_2d_scrolling_smoke
  (ui_smoke) draw as Ferrite UI materials (SDK `UiMaterial`, docs/csharp_scripting.md "UI materials").
  `Ferrite/LuiSpecialShaders.cs` is generated by `Tools/transcribe_ps4.py` from the zone ps_4_0 programs (`lui-canvas
  frame --dump-shaders`, `fxc /dumpbin /Lx`): one `precise` HLSL statement per retail instruction with exact literals.
  A zone program whose DXBC checksum differs from the transcribed one is reported, not drawn.
- Evidence: `Tools/verify_ui_shaders.cpp` renders retail bytecode, the transcription under the retail register layout
  and the transcription as the engine compiles a UI material on D3D11 WARP into an R32G32B32A32 target: all three
  shaders are bit-identical to retail (262144 components x 7 game times each); a one-ulp literal change is detected.
- Binding (LuiSpecialBinding, R_SetPassShaderStableArguments): constants at their cb2 byte location (gameTime = code
  constant 0x19 from the command stream's SetCustomConstant on the main view: {sin, cos, frac, t} of lastRealTime;
  GlobePos = the material constant (0.2, 0)); texture t<i> with the sampler s<j> of its argument; sampler state per
  R_HW_ForceSamplerState at r_texFilterQuality's registered default 1 (0x14 = ANISOTROPIC x2, wrap). Blend: SRCALPHA/
  INVSRCALPHA = Translucent, ONE/ONE = Additive, ONE/INVSRCALPHA = AlphaComposite, disabled = Opaque.
- Vertex colour: the GfxColor bytes straight (the sw4_2d vertex shaders pass TEXCOORD0 = colour, TEXCOORD1 = uv through).
- Live: ui_smoke's scrolling smoke is visible over the bottom of the menu. The three holotable draws come first in
  the retail command order and lui_bkg / menu_mp_soldiers are drawn over them, so they do not show on the MP main menu.
- Open: images are uploaded mip 0 only (retail samples the IPAK mip chain; minified tiles alias); r_texFilterQuality
  is the registered default, not the archived user value.
- Live: the MP main menu (lui_bkg, menu_mp_soldiers, title, labels) renders and keyboard focus moves. Temporary, reported:
  InitWithoutClose fallback while lua_close traps (FILE*:__gc 00960650); standalone dvar double for unregistered dvars.
- Headless: `T6ContentTests lui-canvas stencil|keys|frame <install> [--dump-shaders <dir>]`.
- sw4_2d_tick_mark_gauge (2026-10-02, lane G4): `hud_horizontal_compass_minimap` / `hud_pitch_meter` (ps ea6e8722, 8 instructions) and `hud_horizontal_compass_white` (ps d6dbe6b9, 10) sample the compass strip at u * scriptVector0.x + scriptVector0.y (the compass layout sets y from the view yaw, 009853d0) and fade the alpha towards the strip's ends; found with `lui-canvas find-ps <install> <dir> tick mp_raid`, verified bit-identical (262144 components x 7 values) on WARP, a one-ulp literal change is detected.

## UI3D windows and the popup blur (2026-09-26)
- Retail (CoD.Menu large popups: CHANGE MAP, SETUP BOTS, ...): a root with a blur (RootUserData +0x9c / +0xa0) walks
  inside UI3D window 0 (LUI_Render 0054bf10), so everything behind the popup (the lobby) renders into `$ui3d`; the popup
  element pops the window stack and draws on the frame. LUI_RenderBlur (00969870) sets scriptVector0 = (f, 0.5),
  R_UI3D_SetBlurRadius(f * 2.99) and draws the `ui_blur` material (sw4_2d_ui_mp_blur: $ui3d through ui3dUVSetup0, a
  Radius/Hardness vignette, opaque) over the root. The frame is cleared black first (SCR_DrawScreenField 007ee5d0; the
  port used to leave the Ferrite clear colour, the blue seen behind the map selection).
- Front end (Lui/LuiUi3d.cs): g_ui3dStatus / g_ui3d_windows, R_UI3D_OnetimeInit 00738630 (display size, ping-pong) and
  R_UI3D_SetupTextureWindow 00738ba0 (window 0 = the whole target) at the frontend-assets load (00649fe2), the window
  counters of R_GetCommandBuffer (gRenderCmdDrawsSomething 01064be0), SCR_DrawScreenField's reset (00738710) and
  R_UI3D_SetupBackendData 007388d0, R_UI3D_Shutdown 007386b0 at Com_UnloadFrontEnd.
- Back end (Ferrite/LuiCanvasRenderSink.cs + .Ui3d.cs): the sink records the frame's commands and executes them in
  RB_CallExecuteRenderCommands order: RB_UI3D_RenderToTexture 00739140 (each valid window's commands into `$ui3d`,
  cleared to transparent, scissored to the window; radius < 2.5 fades the blend alpha; feedbackreplace into
  `$post_effect_src` (quarter size), RB_GaussianFilter 007715b0 with its chain 00770ec0 / 1D filter 00770b90 / taps
  00770920 (filter_symmetric_N), feedbackblend back), then the main view with ui3dUVSetup0..5 (00738e20) and
  codeImages[0x21] = `$ui3d`. Render targets are Ferrite canvas render targets (SDK: `TextureLibrary.CreateRenderTarget`,
  `Canvas.PushRenderTarget`); one stencil per colour target.
- Special shaders added (all verified bit-identical on WARP with the extended `Tools/verify_ui_shaders.cpp`, which now
  reflects the retail pixel shader's input signature and can run the retail vertex program): sw4_2d_ui_mp_blur,
  sw4_2d_tile (menu_mp_cac_backing, the popup dots: scriptVector0/1), texturedsimple (feedbackreplace), trivial
  (feedbackblend), filtersymmetric 1..8 with their vertex shaders as UI-material Customized UVs (uv +/- filterTap).
  Bindings now cover every retail constant buffer, per-object arguments and code samplers (8 feedbackSampler 0xe2,
  0x21 ui3dSampler 0x72, RB_InitBackendGlobalStructs 00749ec0); scriptVector0/1 = code constants 0xa9/0xaa.
- Loud traps (unreached by the UI3D blur): RB_GenerateGaussianFilter2D (resampling / closing 2D pass), the in-place
  single-pass R_Resolve. Open: expf is the double exponential rounded to float (__libm_sse2_expf ulp agreement open);
  a sub-texel UV change below the sampler's precision is not observable by the WARP comparison.
- Headless: `T6ContentTests lui-canvas lobby <install> +set developer 1` (lobby -> SETUP GAME -> CHANGE MAP, checks
  the UI3D passes, ui_blur, the tile and no "not drawn" report); `lui-canvas dump-materials <install> <dir> <names>`.

## Loading screen and level hand-off (2026-09-26)
- Live: `FerriteLauncher ... +map mp_raid` boots the MP front end, the engine travel reaches the client as the retail
  console's `map mp_raid`, and the retail LUI loading screen (ui_mp/t6/hud/loading.lua: loadscreen_mp_raid, RAID /
  HOLLYWOOD HILLS, U.S.A. / TEAM DEATHMATCH, the did-you-know tip, the progress bar on DB_GetLoadedFraction) draws
  while the engine loads the level on its loading thread; the world's arrival is CL_FirstSnapshot ("first_snapshot":
  HUD_FirstSnapshot removes the loading screen) and gameplay gets the input the LUI does not take. Headless:
  `T6ContentTests lui-canvas loading <install> [--map M] [--command C]`.
- Transcribed from t6mp (LuiCod/LuiCodHost.MapLoad.cs, LuiCodCmd.Server.cs, UiLists.cs): the server command path of
  00909e90 commands (SV_WaitServer 005159c0, Cmd_ExecuteServerString 006d7600 over sv_cmd_args, the client's
  Cmd_AddServerCommand list), SV_Map_f 00891d30 (FS_GetMapBaseName, the zone probe 0065af10, Live_GetMapIndex /
  mapRichPresenceInfo, Content_DoWeHaveContentPack for the base pack), SV_SpawnServer 004a13e0's client statements
  (CL_Map_SetupLoadScreen 00638700, UI_SetLoadingScreenMaterial 004c50e0, CL_MapLoading_SetupDevmap 0059c0b0 with
  LiveStorage_WaitOnStats 005916e0 and 0062b2d0, 00601cd0, CL_AllocatePerLocalClientMemory 00651a50 ->
  Com_UnloadFrontEnd 0066cfd0, CL_InitLoad 004dbd00 / UI_SetMap 0069fc20, CL_MapLoading 0046fdd0, CL_ShutdownAll
  006830f0 / CL_ShutdownUI 0052ba50 / Key_ClearStates 004584b0, CL_StartHunkUsers 004316a0 / CL_InitUI 005e05e0,
  Com_LoadLevelFastFiles 005b4790 as the host's travel), SCR_DrawScreenField 007ee870 / CL_CGameRendering 007ee410's
  LUI, UI_DrawConnectScreen 006dc610 (ls_* dvars, UI_ReplaceConversionInts 005df300), CL_FirstSnapshot 00503ad0, the
  UI lists of UI_InitOnceForAllClients (UI_LoadMaps 006a1e10, the gametype lists 00450900 / 008b2a30 with Com_Parse
  006797a0; UI_GetMapDisplayNameCaps 007043e0, UI_GetMapLocationName 00519020, UI_GetGameTypeDisplayNameCaps
  00678cb0), Com_InitParse 00582650 at WinMain, CL_Init's UI flag 2 (005b44b2). Engine bindings:
  IsSignedInToDemonware 0097bf50, SessionModeIsMode 00971370, GameModeIsMode 00971430, SetForceMouseRootFull
  0097d720, BlockGameFromKeyEvent 00971f30, IsSplitscreen 0097dc10; UIExpressions IsDemoPlaying 008b5e90,
  SplitscreenNum 008b4960; the ui_keyboard_cancel command 00603000; the voice meter (setupVoiceMeter 005002b0, its
  render 0098c980).
- Seams (the Ferrite engine's): the game server, the loopback connection and its connection states between
  CA_CHALLENGING and CA_ACTIVE, the cgame (its memory: only cgsArray's zeroed scene viewport is modelled), the
  renderer and sound. DB_GetLoadedFraction is the engine's travel progress (CoreUObjectDelegates.LoadMapProgress),
  the first snapshot its PostLoadMapWithWorld. The engine's world capture defers (answers Deferred, the engine's
  loading thread asks again with every lock released: a provider call never waits for the main thread) until the
  client's hand-over at Com_LoadLevelFastFiles, then loads only the level zones (XAssetDatabase.LoadLevelFastFiles)
  while the LUI keeps reading the database: the registry is guarded by db_hashCritSect with retail's
  databaseCompletedEvent2 wait in DB_FindXAssetHeader, the zone memory's segment table is copy-on-write, the image
  source's pack table has its own lock.
- Offline map start: retail's offline paths are the SYSTEM LINK / LOCAL lobbies; see "Party and system-link
  lobby" below (ported). The console `map` / `devmap` without a lobby still works: CL_MapLoading_SetupDevmap waits
  waitOnStatsTimeout (15 s) for the Demonware stats as retail does, then hosts the offline lobby
  (CL_Live_StartPartyHost 0066caf0), sleeps it (Party_Sleep 00477b10) and deletes its session, as retail does.
- Open: the ls_* dvars' t6mp
  registration is CEG-encrypted (the PDB build's registrations are used); the content-pack registry for DLC maps
  (Content_DoWeHaveContentPack traps for packs other than 2; IT6SteamUser.IsDlcInstalled answers no DLC without
  Steam, so the DLC maps are skipped before it); a failed engine load retires the client
  (retail returns to the front end with an error popup); the per-local-client allocation's early-out is modelled on
  the flags only.


## Party and system-link lobby (2026-09-26)

- Route (retail, PC): SYSTEM LINK is shown only with `developer > 0` (mainmenu.lua main/3: `Dvar.developer:get() > 0`
  and not a beta build). t6mp has no user route to `developer`: WinMain reads only nosnd / shield /
  FriendXuidToJoinOnBoot from lpCmdLine and Com_Init passes "" (no Com_StartupVariable). NOT RETAIL:
  LuiCodHost.StartupCommandLine applies `+set name value` lines (the dedicated compile's Com_StartupVariable); the
  Ferrite client passes its process command line (`FerriteLauncher ... +set developer 1`).
- NOT RETAIL, port decision (2026-10-02, user request): SYSTEM LINK is ALWAYS offered in the Ferrite client.
  `LuiCodHost.SystemLinkAlways` (set by T6Client; headless hosts and the front-end goldens keep the retail false) runs
  `set developer 1` at the end of Com_Init, before the startup variables, so `+set developer 0` on the launcher command
  line restores the retail menu for one run, and deleting the one `host_.SystemLinkAlways = true;` line in
  Ferrite/T6Client.cs restores it for good. The retail mainmenu.lua check itself is untouched (the script still reads
  `Dvar.developer:get() > 0`). Side effects: in the port `developer` is read only by the LUI scripts' `Dvar.developer`
  (no C# engine reader, no Com_DPrintf, the GSC VM's developer flag is not tied to the dvar), so any other LUI script
  branch on developer > 0 is also taken; none other was observed on the main menu / system-link lobby route.
- SYSTEM LINK -> CREATE GAME (OpenSystemLinkLobby) -> PrivateLocalGameLobby -> SETUP GAME -> CHANGE MAP -> STANDARD ->
  RAID -> START MATCH: countdown (party_gameStartTimerLengthPrivate 5 s) -> PartyHost_StartMatch 006981c0 -> the sv map
  preload 007f4e50 (the engine's level travel) -> Party_RunFrame's `map mp_raid 1 0` once the load completes ->
  SV_SpawnServer(preloaded). Verified headless (`T6ContentTests lui-cod <install> --lobby`) and live (the launcher with
  SendInput key presses: lobby, map list, countdown, loading screen, mp_raid in game).
- Ported (Party.*.cs, LuiCodFunctions.Lobby.cs, LuiCodUiExpr.Lobby.cs / ToUpper.cs, LuiCodElementVoip.cs): the party
  state at its retail addresses (g_lobbyData / g_partyData, the sessions, TaskManager2, the prober, the user-data cache,
  the voice peer table), PartyHost_StartParty / StartPartyComplete, Com_Frame's task pump and CL_RunOncePerClientFrame's
  Live user pump / Live_Frame / prober frame / Party_RunFrame / the host frame (UpdateLocalClient, TimeoutMembers,
  EnterStartReadyState, AutoStart / PreMatch / StartMatch, the sound events), Session_DeleteSession with the
  deferred-delete slots, the lobby's Engine bindings / UIExpressions / system updates.
- Seams (generic, local-only defaults): IDwNetLayer (Demonware net: LAN starts at once, no common address, keys
  register / unregister), IT6SteamUser (no Steam user, no DLC installed), LuiCodEngine.CgClientInfo (the host's cgame
  client info; none = infoValid 0).
- Open: the lobby member list shows the team header but no player row (not yet investigated; without a Steam user
  the local member's xuid is 0); the
  public online / Demonware arms (matchmaking, the prober's search / join states, host migration, the stats buffer,
  league play, map votes after a match) are loud traps; UI_SetActiveMenu's lobby cases (2, 3, 0x14 ...) are traps;
  CL_TranslateSpecialStateButton is ported (see "In-game HUD").


## In-game HUD (2026-09-26)

- The cgame model (LuiCod/LuiCodCgame.cs): the cg_t / cgs_t / playerState_s / clientInfo_t / objective_t /
  matchScoreBoardData fields the HUD bindings read, with their t6mp offsets. CL_AllocatePerLocalClientMemory allocates
  cgArray / cgsArray with the scene viewport; every in-game client frame (CL_CGameRendering's position) the host's
  snapshot source (ILuiCodCgameSource) writes its snapshot and the scene viewport; a new serverTime is a snapshot
  transition (snap / nextSnap), which runs the LUI HUD hook 00580110 (the first snapshot: the force refresh 006ac580;
  later ones: the change publications). CL_FirstSnapshot also runs the game timer publication 00408ca0.
- Ported (t6mp addresses in each banner): setupGameTimer 005e6cc0 / 0098e610, setupHorizontalCompass 0063c650 /
  009853d0 (AngleNormalize360 0062c920); the HUD publications 006ac580, 00983a90, 0069d580 / 00984370 / 00983400 /
  009830d0 / 00983680 (weapon index 0 early-outs), 00983880, 00983910 (BG_GetWeaponTableItemIndex of the default
  weapon "none"), 00983b60, 00983bc0, 00983d20, 0069b790, 00982e90, 00983300, 00408ca0, the snapshot hook 00580110
  with 009844f0, 00983e90, 00983ff0, 00984080, 00984210, 00984260, 009842c0, 00982e00; Engine.ForceHUDRefresh
  00972f90, IsDemoShoutcaster 00977220, IsShoutcaster 009771d0 (0065cd80, Demo_IsShoutcastMode 005184a0),
  GetTeamID 00976c30, GetClientNum 00976d40, GetPredictedClientNum 00976cd0, InKillcam 00977170, GetRoundsPlayed
  00977540, GetScoreBoardColumnName 00980f30 (0061b650), GetTeamPositions 0097a5d0, GetMatchScoreboardClientCount
  0097a970 (0069e630), GetActiveLocalClientsCount 009789a0, GetFactionForClient 00980380 (00497e20),
  IsSpectatingActiveClient 009774f0, GetLeagueTeamIDForClient 00980400, the objective bindings
  (LuiCodFunctions.Objectives.cs) and the IsPlayer* tests; UIExpression IsVisibilityBitSet 008bab60;
  CL_TranslateSpecialStateButton 0043ef00 (the old trap named the server's address 004d4e50).
- The host's game (Ferrite/GameStateCgameSource.cs) is read only through the SDK's generic game framework state
  (Engine.GameState / GetPlayerState: AGameState / APlayerState, docs/csharp_scripting.md "GameState and
  PlayerState"): the snapshot exists once the session's GameState has begun play; serverTime = its world time;
  the local player is PlayerArray[0]; one valid clientinfo per PlayerState (its name); the gametype's "hud_visible"
  client UI flag (clientinfo +0x65c bit 0, raised by the MP scripts at spawn) is PlayerState.HasPawn; the scene
  viewport is the whole display. CL_FirstSnapshot waits for the host's first snapshot (the client stays CA_PRIMED
  after the world load until the session's GameState has begun play).
- Also ported (fork agents, same rules): the compass (Lui/LuiElementCompass.cs: setupCompassUnderlay 0050b220 /
  0087fd30, setupCompassItems 004c5ae0 / 0087ff80, setupCompassOverlay 004108e0 / 00880170, Compass_Map 00878ff0,
  the player arrow 0087e090, the gated item passes), CG_ParseMinimap 004959f0 (no CS_MINIMAP: the default material),
  the visibility bits 006ad2f0 with their change events 006f0260 (LuiCod/LuiCodVisibilityBits.cs, run from
  CG_DrawActiveFrame's position), the scene filters 0097d980 / 0097da50 / 0097dad0 (state kept, not applied by the
  Ferrite renderer: reported), setupIngameTalkers 00466de0 / 00985e80 / 0062a4d0 / 004c9870, setupGameMessages
  0048fc50 / 008804c0 (empty windows: the host sends no obituaries), the cgame HUD dvars 005b95a0 (CG_Init).
- Live (2026-09-26): menu -> SYSTEM LINK -> CREATE GAME -> SETUP GAME -> CHANGE MAP -> STANDARD -> RAID -> START MATCH
  -> loading screen -> mp_raid with the HUD: the minimap (default material, no CS_MINIMAP) with the player arrow, the
  team score panel (0 / 0, faction icon), the weapon panel (SEMI-AUTO). The horizontal compass tick gauge
  (sw4_2d_tick_mark_gauge, hud_horizontal_compass_minimap / _white, hud_pitch_meter) draws as a special 2D shader (see
  "Special 2D shaders": two zone programs, ea6e8722 and d6dbe6b9, bit-identical on WARP).
- Gaps (reported once when a binding reads them; they keep the zeroed value a t6 server that never set them gives):
  cgs.gameEndTime (the game timer shows "" as with no time limit), team / clan tag, team scores and rounds
  (matchState, matchScoreBoardData), weapons and ammo (weapon index 0: the ammo counter / weapon name stay hidden),
  momentum, the view angles and origin (the horizontal compass / minimap), objectives, the client entities' flag
  bits, killcam. sharedUiInfo.visibilityBits: their per-frame computation (006ad2f0) is not transcribed (all 0).
  Not modelled, loud traps when reached: a nonzero weapon (bg_weaponVariantDefs), FFA client scores, configstrings
  (objective names), the scoreboard's client records, the spectator menu switch.
- G4 client data path (2026-10-02, Docs/T6HudPort.md "C1"): the cgame now has the real receiving side for cgs.gameEndTime (CS 0xc), team scores (the snapshot's MatchState and the 'i' command), clientinfo team / name / clan tag (the snapshot's clientState), ps.objective, ps.hud, CS_MINIMAP and the setclient* / luinotifyevent / openmenu commands (`LuiCodCgameHudState`, an `ILuiCodCgameSource` the server transport feeds). The Ferrite generic source (`GameStateCgameSource`) still has no such data, so the gaps above remain for it until the transport replaces it; with the receiver as the source those fields are no longer unsourced.
- Steam user (the lobby member row): retail PC never runs without Steam (LiveSteam_Init 005cd100: SteamAPI_Init
  failure -> WIN_NO_STEAM message box and Sys_Quit 006f0c80), so the local member's xuid is the Steam ID and the
  gamertag the persona name. Transcribed (LuiCod/LiveSteam.cs): the local sign-in's identity statements (00924610:
  xuid = 0044a8f0 when 00447c30, else the Live_Init base 0304f5f0 << controller; gamertag = I_strncpyz(0x10) of
  004fea00's name; player_name), 004fea00 (SteamFriends persona -> 02f62578 (0x80) -> the printable-text filter
  006e2f20 with the escape skipper 00553ed0 -> the UTF-8-aware strncpyz 009202a0; without SteamFriends "%llx" of the
  Steam ID). NOT RETAIL: the Steam client is the engine's generic online identity (Ferrite SDK
  `OnlineServices.Identity`, docs/csharp_scripting.md "Online identity"; Ferrite/T6PlatformSteamUser.cs): the
  Steam ID is the platform id's 8 bytes, "logged on" is SignInState.SignedIn, the persona the user's display name. The
  engine's local default (the OS user with a local profile) is Steam's offline mode: the row shows the OS user name,
  and LoggedOn stays false (no Demonware paths). Headless LuiCodHost runs without a client keep NoSteamUser (xuid 0,
  gamertag "0", reported). Open: no DLC entitlement interface (IsDlcInstalled answers none).
- SYSTEM LINK (evidence): mainmenu.lua main/3 instructions 684..709 add it on PC only when `Dvar.developer:get() > 0`
  and not Engine.IsBetaBuild(); `developer` is int 0 [0, 2] flags 0 and t6mp has no command-line route to it, so a
  normal retail PC launch does not show it. The headless hosts match retail; the Ferrite client deliberately does not
  (NOT RETAIL: always shown, see "Party and system-link lobby").
- In-game key bindings (2026-10-02): CL_KeyEvent's binding dispatch runs CL_ExecBinding (LuiCod/LuiCodHost.Kbuttons.cs,
  server 004cd2c0, with its in-game gate: clientUIActives flags bit 5 and a cgame next snapshot). Ported: the lean pair
  (+leanleft / +leanright, default_mp_controls.cfg `bind q "+leanleft"` / `bind e "+leanright"`: IN_KeyDown / IN_KeyUp on
  kbuttons 0x1a / 0x1b, CL_LeanCount_Increment) and CL_CmdButtons' lean bits (0x2000000 / 0x1000000), which the game's
  usercmd builder reads through `T6ContentPlugin.ClientCmdButtons()`. Every other bound command still goes to the
  host's ExecBinding hook (reported once, not run); move / look / jump / stance / sprint come from the project's input
  mapping (Content/Input/IMC_Character) instead of the retail bindings.
