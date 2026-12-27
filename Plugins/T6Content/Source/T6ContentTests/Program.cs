using Ferrite.Managed;
using T6.Content;
using System.Reflection;
using System.Security.Cryptography;

// T6ContentTests: command-line verification of the T6Content plugin against a retail install.
//   zones <dir|file.ff>                 full retail asset walk of every zone, each on its own (ZoneCommand)
//   database <install> [map ...]        the retail XAsset database: resident zones, levels, references (DatabaseCommand)
//   world <install> [map ...]           world extraction report over the database (WorldCommand)
//   models <install> [map] [--name x]  XModels as skeletal models checked against the retail data (ModelCommand)
//   anim-script <install> [map]       mp/playeranim.script parsed structurally + weapon slot / anim driver port (AnimScriptCommand)
//   images <install> [map ...]          material/image decode report over the database (ImageCommand)
//   provider <install> [map]            IFerriteGamePluginV1 contract checks (ProviderCommand)
//   determinism <install> [map]         two provider instances produce byte-identical records and digests (DeterminismCommand)
//   texture-formats <install> [map ...] authored storage of every level image: TJ01 format coverage (TextureFormatCommand)
//   direct-textures <install> [map ...] the direct texture writer reproduces every authored subresource (DirectTextureCommand)
//   direct-meshes <install> [map]       the direct skeletal mesh writer says what the KJ01 document says (DirectMeshCommand)
//   visibility-export                   scene-render export on a synthetic fixture: DPVS visibility mapping, LOD distances, SJ01 v4 / WJ01 v10 (VisibilityExportChecks)
//   material-extractor                  v1 colour-image rule on synthetic texture tables (T6MaterialExtractorTests)
//   material-census <install> <map> [--mode=zombies --inspection] [--group=<g>] [--expect-model[-nospec|-detail|-scroll]=<m>] [--expect-routed=<model|model-nospec|model-detail|model-scroll>:<n>]  MJ01 v1 / v2 routes of every material (T6MaterialExtractorTests)
//   binary-static-meshes <install> [map ...] the binary SJ01 container says what the SJ01 document says (BinaryMeshCommand)
//   direct-animations <install> [map]   the direct animation set writer says what the AJ01 document says (DirectAnimationCommand)
//   deferral <install> [map]            captures off the main thread defer instead of waiting for it (DeferralCommand)
//   ui-assets <install> [--level <map>] front-end zones and the T6.Content.Ui asset APIs (UiAssetsCommand)
//   hks layout|heap-stress              HavokScript VM foundation checks (HksCommand)
//   hks-vm write|ops|corpus ...         HavokScript interpreter (execute<0>) against the reference VM (HksVmCommand)
//   hks-gc trace [--dump <dir>]         HavokScript garbage collector scenario + determinism (HksGcCommand)
//   hkscore hash|table|undump <install> HavokScript core data structures: string hash, tables, chunk loader (HksCoreCommand)
//   hksapi core|load <install>          HavokScript call machinery, C API, metamethods, loader (HksApiCommand)
//   lui-core <install> [--log]          LUI core: LUI_Init, require "LUI.LUI", elements / tree / globals from Lua (LuiCoreCommand)
//   world-sun <install> <map> [--mode=zombies --inspection] [--group=<g>]  GfxWorldSun, exposure volumes, fog volume 0 (WorldSunCommand)
//   gsc <install> [map]                 GSC objects, the builtin tables, the resolver's builtin arm, the TDM closure (GscCommand)
//   gsc-vars [--oracle [python]]      GSC variables / arrays / entities / operators against the t6mp oracle (GscVarsCommand)
//   gsc-strings                         GSC memory tree / script strings / scr_const against the t6mp oracle (GscStringsCommand)
//   gsc-builtins <install>              GSC common builtins (lane E) against t6mp's own handlers (GscBuiltinsCommand)
//   online-seam                         IT6Online conformance on the in-process fake hub: sessions, search filters, members, events, party datagram echo with identity, kick, loss, invites (OnlineSeamCommand; needs no install)
//   online-sessions                     O3 retail sessions on the engine sessions over the fake hub: bucket, privacy fold, attributes, diff updates, a party found by a second user, privacy changes, Party / Match membership on sleep / awake, presence join info (OnlineSessionsCommand; needs no install)
//   party-protocol                      O4 retail party packets over the fake hub: join (joinParty / partyaccept / memberJoin / pseg / psack), multi-segment state, heartbeats, time-out, kick, end party, leader left, forged xuid, refusals (netcode, playlist, full, banned, nothosting, merging), 10% loss (PartyProtocolCommand; needs no install)
//   party-private                       O5 private party over the fake hub, one process: friends lists (joinable / busy / title), invite -> accept -> engine session join -> party join, ignored invite to the current session, leave, friend join, refused join (netcode text, engine session left, own party restarted), keep-together and party-awake messages, platform join request (PartyPrivateCommand; needs no install)
//   retail-search                       retail public-match search, pure half (T6RetailWire gate): the 00850ae0 query and its engine keys, the QoS payload parser, the retail attribute names, the gate-off Ferrite query (RetailSearchCommand; needs no install)
//   matchmaking                         O6 public matchmaking over the fake hub: three users (A hosts after a miss, B finds A on the widened pass and joins, C searches another playlist and hosts), the distance passes and their rate limit, a full lobby is not joined, the lobby autostart condition, the merge rule, the ProbeSorter / AddHost / QoS flag rules, a refused host is blacklisted, a zombies search (MatchmakingCommand; needs no install)
//   playlists [<gameRoot>]              playlist file reader (Playlist_ParsePlaylists port) + selection over main/playlists_{mp,zm}.info: golden parse, seeded weights, rules, malformed inputs, hashes (PlaylistsCommand; needs no install)
//   playlist-ui                         the playlist front end logic (PlaylistUi.cs) over an inline authored file: listing + DLC hiding, lock reasons (rank, prestige, party size), GetPlaylistID fallback, SetPlaylistID rules effects, lobby flags, vote winner (PlaylistUiCommand; needs no install)
//   challenge-paths                     the install-free parts of the challenge stat paths: CL_GetChallengeStatNameByName over a synthetic hash-name table and the current-tier walk over synthetic rows (ChallengePathsCommand; needs no install)
return args.Length == 0 ? Usage() : args[0] switch
{
    "selected-project" => SelectedProjectCommand.Run(),
    "source-read" => SourceReadCommand.Run(),
    "source-publication" => SourcePublicationCommand.Run(args[1..]),
    "skeletal-topology" => ProviderCommand.RunSkeletalTopologyShapes(),
    "retained-source" => RetainedSourceCommand.Run(args[1..]),
    "determinism" => DeterminismCommand.Run(args[1..]),
    "texture-formats" => TextureFormatCommand.Run(args[1..]),
    "direct-textures" => DirectTextureCommand.Run(args[1..]),
    "direct-meshes" => DirectMeshCommand.Run(args[1..]),
    "binary-static-meshes" => BinaryMeshCommand.Run(args[1..]),
    "direct-animations" => DirectAnimationCommand.Run(args[1..]),
    "zones" => ZoneCommand.Run(args[1..]),
    "database" => DatabaseCommand.Run(args[1..]),
    "gump-slots" => GumpSlotsCommand.Run(args[1..]),
    "dpvs-static" => DpvsStaticCommand.Run(args[1..]),
    "dpvs-camera" => DpvsCameraCommand.Run(args[1..]),
    "dpvs-portal" => DpvsPortalCommand.Run(args[1..]),
    "dynent-retirement" => DynEntRetirementCommand.Run(args[1..]),
    "sky" => SkyCommand.Run(args[1..]),
    "world-sun" => WorldSunCommand.Run(args[1..]),
    "material-shaders" => MaterialShaderCommand.Run(args[1..]),
    "world-techniques" => MaterialShaderCommand.RunWorldTechniques(args[1..]),
    "ads-material-evidence" => AdsMaterialEvidenceCommand.Run(args[1..]),
    "tile-blend" => TileBlendCommand.Run(args[1..]),
    "vertex-colors" => VertexColorCommand.Run(args[1..]),
    "world" => WorldCommand.Run(args[1..]),
    "world-lights" => ProviderCommand.RunWorldLights(args[1..]),
    "models" => ModelCommand.Run(args[1..]),
    "section-visibility" => SkeletalSectionVisibilityCommand.Run(args[1..]),
    "anim-script" => AnimScriptCommand.Run(args[1..]),
    "walkability" => WalkabilityCommand.Run(),
    "visibility-export" => VisibilityExportChecks.Run(),
    "material-extractor" => T6MaterialExtractorTests.Run(),
    "material-census" => T6MaterialExtractorTests.RunCensus(args[1..]),
    "dlc-detection" => DlcDetectionCommand.Run(),
    "product-chooser" => ProductChooserCommand.Run(),
    "playlists" => PlaylistsCommand.Run(args[1..]),
    "playlist-ui" => PlaylistUiCommand.Run(),
    "challenge-paths" => ChallengePathsCommand.Run(),
    "cac-checks" => CacChecks.Run(),
    "images" => ImageCommand.Run(args[1..]),
    "provider" => ProviderCommand.Run(args[1..]),
    "deferral" => DeferralCommand.Run(args[1..]),
    "ui-assets" => UiAssetsCommand.Run(args[1..]),
    "hks" => HksCommand.Run(args[1..]),
    "hks-vm" => HksVmCommand.Run(args[1..]),
    "hks-gc" => HksGcCommand.Run(args[1..]),
    "hkscore" => HksCoreCommand.Run(args[1..]),
    "hksapi" => HksApiCommand.Run(args[1..]),
    "hkslib" => HksLibCommand.Run(args[1..]),
    "lui-core" => LuiCoreCommand.Run(args[1..]),
    "lui-bindings" => LuiBindingsCommand.Run(args[1..]),
    "lui-render" => LuiRenderCommand.Run(args[1..]),
    "lui-cod" => LuiCodCommand.Run(args[1..]),
    "lui-canvas" => LuiCanvasCommand.Run(args[1..]),
    "hud-client" => HudClientCommand.Run(args[1..]),
    "session-exit" => SessionExitCommand.Run(args[1..]),
    "zombie-shaders" => ZombieShaderCommand.Run(args[1..]),
    "mode-controller" => ModeControllerCommand.Run(args[1..]),
    "mode-frontend" => ModeFrontendCommand.Run(args[1..]),
    "dlc-menu" => DlcMenuCommand.Run(args[1..]),
    "zm-lobby" => ZmLobbyCommand.Run(args[1..]),
    "mode-owner-fences" => ModeOwnerFencesCommand.Run(),
    "mode-preflight" => ModePreflightCommand.Run(args[1..]),
    "hud-draw" => HudDrawCommand.Run(args[1..]),
    "unlockables" => UnlockablesCommand.Run(args[1..]),
    "gsc" => GscCommand.Run(args[1..]),
    "gsc-asset" => GscAssetCommand.Run(args[1..]),
    "gsc-strings" => GscStringsCommand.Run(args[1..]),
    "gsc-builtins" => GscBuiltinsCommand.Run(args[1..]),
    "gsc-vars" => GscVarsCommand.Run(args[1..]),
    "gsc-vm" => GscVmCommand.Run(args[1..]),
    "gsc-link" => GscLinkCommand.Run(args[1..]),
    "online-seam" => OnlineSeamCommand.Run(),
    "online-sessions" => OnlineSessionsCommand.Run(),
    "party-protocol" => PartyProtocolCommand.Run(),
    "party-private" => PartyPrivateCommand.Run(),
    "matchmaking" => MatchmakingCommand.Run(),
    "retail-search" => RetailSearchCommand.Run(),
    "rich-presence" => RichPresenceCommand.Run(),
    _ => Usage(),
};

static int Usage()
{
    Console.Error.WriteLine("usage: T6ContentTests zones|database|world|images|provider|hks ...");
    return 2;
}

internal static class TestInstall
{
    /// <summary>The install's zone language, as the plugin reads it (localization_mp.txt).</summary>
    public static string Language(string install) =>
        T6.Content.T6ContentPlugin.LocalizationLanguage(install, out _) ?? "english";
}

internal static class SelectedProjectCommand
{
    public static int Run()
    {
        string root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "T6-selected-project", Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(root);
        int checks = 0;
        void Check(bool value, string name) { ++checks; if (!value) throw new InvalidDataException(name); }
        try
        {
            string gameplay = Path.Combine(root, "Gameplay.femproj");
            string inspection = Path.Combine(root, "Inspection.femproj");
            File.WriteAllText(gameplay, "invalid disk content: the host snapshot is authoritative");
            File.WriteAllText(inspection, "{}");
            var selection = new GamePluginProjectSelection(gameplay, root, "", "T6.Game.T6ClientGameInstance");
            var context = new GamePluginContext([new(Path.Combine(root, "main"), "GAME", "", 1, 0)], 1, 0)
                { SelectedProject = selection };
            Check(T6ContentPlugin.FrontEndOptOut(context, false) is not null, "gameplay defers until the client owner registers");
            Check(T6ContentPlugin.FrontEndOptOut(context, true) is null, "selected gameplay admits with two sibling descriptors");
            File.Delete(inspection);
            Check(T6ContentPlugin.FrontEndOptOut(context, true) is null, "sibling count does not change admission");
            var jsonOptions = new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase };
            string json = System.Text.Json.JsonSerializer.Serialize(context, jsonOptions);
            var restored = System.Text.Json.JsonSerializer.Deserialize<GamePluginContext>(json, jsonOptions)!;
            Check(restored.SelectedProject == selection && T6ContentPlugin.FrontEndOptOut(restored, true) is null,
                "native startup JSON spelling transports selected identity and policy");
            Check(T6ContentPlugin.FrontEndOptOut(context with { SelectedProject = selection with { DefaultMap = "mp_raid" } }, true) is not null,
                "authored DefaultMap remains provider-only");
            Check(T6ContentPlugin.FrontEndOptOut(context with { SelectedProject = selection with {
                DescriptorPath = inspection, GameInstanceClass = "T6.Game.T6MapInspectionGameInstance" } }, false) is not null,
                "inspection owner never starts the gameplay frontend");
            Check(T6ContentPlugin.FrontEndOptOut(context with { SelectedProject = null }, true) is not null,
                "missing selection does not guess from siblings");
            Check(T6ContentPlugin.FrontEndOptOut(context with { SelectedProject = selection with { DescriptorPath = "Gameplay.femproj" } }, true) is not null,
                "relative unauthenticated descriptor is rejected");
            Check(T6ContentPlugin.FrontEndOptOut(context with { SelectedProject = selection with { ProjectRoot = Path.Combine(root, "other") } }, true) is not null,
                "descriptor and selected project root must match");
            Check(T6ContentPlugin.FrontEndOptOut(context with { SelectedProject = selection with { GameInstanceClass = "" } }, false) is null,
                "legacy selected frontend policy without GameInstance remains supported");
            Console.WriteLine($"selected project frontend: {checks} checks passed");
            return 0;
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}

// Direct actual-retail generated publication controls. Registry/native teardown
// is independently exercised by the explicitly enabled actual launcher probe.
internal static class SourcePublicationCommand
{
    public static int Run(string[] args)
    {
        if (args.Length is < 1 or > 2)
        { Console.Error.WriteLine("usage: T6ContentTests source-publication <retail-install> [mp_raid]"); return 2; }
        var provider=new T6ContentPlugin();
        string? saved=Environment.GetEnvironmentVariable(T6ContentPlugin.GameDirectoryVariable);
        var resolutionField=typeof(T6ContentPlugin).GetField("resolvedProduct_",BindingFlags.NonPublic|BindingFlags.Static)
            ?? throw new InvalidOperationException("genuine resolved-publication field missing");
        int checks=0;
        void Check(bool condition,string name) { if(!condition)throw new InvalidDataException(name);++checks; }
        var limits=new ExternalContentLimits(512UL<<20,512UL<<20,512UL<<20,512UL<<20,512UL<<20,1,16384);
        var context=new GamePluginContext([new(Path.GetFullPath(args[0]),"GAME","",1,0)],1,0);
        string map=args.Length==2 ? args[1] : "mp_raid";
        ExternalContentRequest Query(string identity,uint fourCC,uint subtype,uint domain=T6ContentPlugin.DomainContent) =>
            new(identity,fourCC == T6ContentPlugin.FourCC.WNP1 ? "WNP1" :
                fourCC == T6ContentPlugin.FourCC.MDL0 ? "MDL0" :
                fourCC == T6ContentPlugin.FourCC.MAT0 ? "MAT0" :
                fourCC == T6ContentPlugin.FourCC.TEX0 ? "TEX0" : "",
                "GAME",domain,0,0,T6ContentPlugin.AssetIdentity(identity),fourCC,subtype);
        ExternalContentCaptureResult LoadWorld() {
            var world=provider.Capture(Query(map,T6ContentPlugin.FourCC.WNP1,0,T6ContentPlugin.DomainWorldCandidate),ExternalContentCaptureKind.World,limits);
            Check(world.Result.Status==T6ContentPlugin.StatusProduced && world.Records.Count==1,"actual retail Raid world publication");
            Check(world.Records[0].SourcePublicationGeneration==0,"world must not acquire fabricated asset publication authority");
            return world;
        }
        try {
            Environment.SetEnvironmentVariable(T6ContentPlugin.GameDirectoryVariable,null);
            provider.Start(context);LoadWorld();
            var held=new List<(byte[] Bytes,byte[] Hash)>();
            ExternalContentRequest? selectedMaterial=null;
            foreach(var family in new[] {(T6ContentPlugin.FourCC.MDL0,T6ContentPlugin.SubtypeModel),
                (T6ContentPlugin.FourCC.MAT0,T6ContentPlugin.SubtypeMaterial),
                (T6ContentPlugin.FourCC.TEX0,T6ContentPlugin.SubtypeTexture2D)}) {
                bool published=false;
                foreach(var candidate in provider.Enumerate(Query("",family.Item1,family.Item2)).Take(64)) {
                    // Use the actual provider's emitted identity/AssetId, not a native mount ID.
                    var request=new ExternalContentRequest(candidate.Identity,candidate.Representation,candidate.PathId,
                        T6ContentPlugin.DomainContent,0,0,candidate.AssetId,candidate.RepresentationFourCC,candidate.RepresentationSubtype);
                    var resolved=provider.Resolve(request);
                    if(resolved.Status!=T6ContentPlugin.StatusPresent || resolved.ProductDigest is null)continue;
                    var capture=provider.Capture(request,ExternalContentCaptureKind.Content,limits);
                    if(capture.Result.Status==T6ContentPlugin.StatusNotFound)continue;
                    Check(capture.Result.Status==T6ContentPlugin.StatusProduced && capture.Records.Count==1,$"actual generated product {request.Identity}: status {capture.Result.Status}, {provider.LastFailure}");
                    var record=capture.Records[0];
                    Check(resolved.SourcePublicationGeneration!=0 && record.SourcePublicationGeneration==resolved.SourcePublicationGeneration,"exact real owner generation");
                    Check(record.SourcePublicationDigest==resolved.ProductDigest,"exact resolved/generated input digest");
                    Check(record.Payload.Length!=0,"original generated neutral payload");
                    held.Add((record.Payload,SHA256.HashData(record.Payload)));
                    Check(provider.Resolve(request with { PathId="__wrong_path_id__" }).Status==T6ContentPlugin.StatusNotFound,"wrong path-id refusal");
                    Check(provider.Resolve(request with { Identity="__missing_t6_publication__" }).Status==T6ContentPlugin.StatusNotFound,"wrong source key refusal");
                    if(family.Item1==T6ContentPlugin.FourCC.MAT0)selectedMaterial=request;
                    Console.WriteLine($"T6SourcePublicationV1 product PASS key={request.Identity} fourCC={family.Item1} generation={record.SourcePublicationGeneration}");
                    published=true;break;
                }
                Check(published,$"retail Raid provides a real digest-bearing product family {family.Item1}");
            }
            Check(selectedMaterial is not null,"selected real material");
            var selected=selectedMaterial!;
            var original=provider.Resolve(selected);
            object genuine=resolutionField.GetValue(null) ?? throw new InvalidDataException("actual Resolve did not retain publication");
            // Fault only a test-owned clone of the real expected resolution; no
            // corrupted receipt or invented source authority can enter production.
            object corrupt=typeof(object).GetMethod("MemberwiseClone",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(genuine,null)!;
            var digest=original.ProductDigest!.Value;
            corrupt.GetType().GetProperty("Digest")!.SetValue(corrupt,new ExternalContentDigest(digest.Low^1UL,digest.High));
            resolutionField.SetValue(null,corrupt);
            var digestRefused=provider.Capture(selected,ExternalContentCaptureKind.Content,limits);
            Check(digestRefused.Result.Status==T6ContentPlugin.StatusDeferred && digestRefused.Records.Count==0,"production digest mismatch refuses publication");
            provider.Resolve(selected);genuine=resolutionField.GetValue(null)!;
            provider.Stop();provider.Start(context);LoadWorld();
            // Replay the GENUINE old Resolve after a real owner generation restart.
            // Equal source bytes must not make that old generation current.
            resolutionField.SetValue(null,genuine);
            var stale=provider.Capture(selected,ExternalContentCaptureKind.Content,limits);
            Check(stale.Result.Status==T6ContentPlugin.StatusDeferred && stale.Records.Count==0,"genuine old-generation Resolve replay refused");
            var fresh=provider.Resolve(selected);
            Check(fresh.SourcePublicationGeneration!=original.SourcePublicationGeneration,"actual provider generation advanced");
            var replacement=provider.Capture(selected,ExternalContentCaptureKind.Content,limits);
            Check(replacement.Result.Status==T6ContentPlugin.StatusProduced && replacement.Records[0].SourcePublicationGeneration==fresh.SourcePublicationGeneration,"fresh actual generation publishes after stale refusal");
            provider.Stop();
            foreach(var item in held)Check(SHA256.HashData(item.Bytes).SequenceEqual(item.Hash),"original generated owner survives actual Stop/Start/Stop");
            Console.WriteLine($"T6SourcePublicationV1 PASS checks={checks} map={map} generation_negative=1 digest_negative=1 key_negative=1 input_survival=1 full_closure=0");
            return 0;
        }catch(Exception error){Console.Error.WriteLine($"T6SourcePublicationV1 FAIL {error}");return 1;}
        finally {resolutionField.SetValue(null,null);provider.Stop();Environment.SetEnvironmentVariable(T6ContentPlugin.GameDirectoryVariable,saved);}
    }
}
