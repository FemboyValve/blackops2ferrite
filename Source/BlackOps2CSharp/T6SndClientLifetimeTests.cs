using System.Reflection;
using T6.Content;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("authored-sound-client-lifetime")]
    static void CheckSourceSoundClientLifetime(T6HudRig rig)
    {
        CheckProviderBeforeClientRegistration(rig);
        rig.Check(!T6ClientGameInstance.SourceNoSound("ferrite play game",false,false),
            "ordinary source client startup admits sound policy");
        rig.Check(T6ClientGameInstance.SourceNoSound("ferrite --NoSnD",false,false) &&
            T6ClientGameInstance.SourceNoSound("ferrite",true,false) &&
            T6ClientGameInstance.SourceNoSound("ferrite",false,true),
            "source no-sound follows command-line substring, remote-session and connect-path predicates");
        foreach(var (dedicated,noSound) in new[]{(0,true),(1,false)})
        using(var disabled=new XAssetDatabase(Path.GetTempPath(),"english"))
        using(var owner=new T6SndClientLifetime(disabled,dedicated,noSound))
        {
            rig.Check(owner.Session==null&&disabled.ClientAssetRetirementFence==null&&!owner.DeviceInitialized,
                "source no-sound does not claim command history or manufacture device initialization");
            disabled.Memory.Map(0x1000,0x1000,"disabled registration asset storage");
            for(int restart=0;restart<2000;++restart)
            {
                disabled.ClientAssetLoaded(XAssetType.Sound,0x1000);
                disabled.ClientAssetLoaded(XAssetType.SoundPatch,0x1100);
                disabled.ClientAssetLoaded(XAssetType.SndDriverGlobals,0x1200);
                disabled.ClientAssetRemoving(XAssetType.Sound,0x1000,1);
            }
            rig.Check(!disabled.ClientSoundAssetRegistrationEnabled&&disabled.ClientAssetReceipts.Count==0&&
                disabled.ClientAssetRetainedBytes==0&&disabled.Memory.MappedBytes==0x1000,
                "source no-sound repeated asset transitions retain DB storage without capturing registration history");
            bool consumerRejected=false,policyRejected=false,enabledOwnerRejected=false;
            try{disabled.ClaimClientAssetConsumer();}catch(InvalidOperationException){consumerRejected=true;}
            try{disabled.ConfigureClientSoundAssetRegistration(true);}catch(InvalidOperationException){policyRejected=true;}
            try{T6SndDatabaseSession.Acquire(disabled,0,false);}catch(InvalidOperationException){enabledOwnerRejected=true;}
            rig.Check(consumerRejected&&policyRejected&&enabledOwnerRejected&&disabled.ClientAssetRetirementFence==null,
                "disabled database lifetime cannot acquire a fabricated sound consumer or change registration policy");
            rig.Check(!disabled.SwapClientAssetHeaders(XAssetType.SoundPatch,0x1100,0x1200)&&
                !disabled.CopyClientAssetHeader(XAssetType.SoundPatch,0x1100,0x1200,1),
                "disabled sound registration leaves header mutation to the ordinary database loader");
            disabled.Dispose();
            rig.Check(disabled.ClientAssetReceipts.Count==0&&disabled.ClientAssetRetainedBytes==0&&disabled.Memory.MappedBytes==0,
                "disabled sound database shutdown releases assets without inventing sound registration history");
        }
        for(int attempt=0;attempt<16;++attempt)
        {
            using var competing=new XAssetDatabase(Path.GetTempPath(),"english");
            using var admission=new Barrier(3);
            Task<(bool Accepted,bool Enabled)> Acquire(bool noSound)=>Task.Run(()=>
            {
                admission.SignalAndWait();
                try{return(true,T6SndDatabaseSession.Acquire(competing,0,noSound)!=null);}
                catch(InvalidOperationException){return(false,false);}
            });
            var enabled=Acquire(false);var disabled=Acquire(true);
            admission.SignalAndWait();Task.WaitAll(enabled,disabled);
            var winner=enabled.Result.Accepted?enabled.Result:disabled.Result;
            rig.Check(enabled.Result.Accepted!=disabled.Result.Accepted&&
                competing.ClientSoundAssetRegistrationEnabled==winner.Enabled&&
                (competing.ClientAssetRetirementFence!=null)==winner.Enabled,
                "concurrent conflicting sound admissions establish exactly one immutable database policy and owner");
        }
        using var database=new XAssetDatabase(Path.GetTempPath(),"english");
        database.Memory.Map(0x1000,0x1000,"source startup lifetime fixture");
        var plugin=new T6ContentPlugin();
        T6SndClientLifetime? lifetime=null;
        using var registration=T6ContentPlugin.RegisterClientAssetOwner(db=>
            lifetime=new T6SndClientLifetime(db,0,false),providerFrontEnd:true);
        rig.Check(T6ContentPlugin.HasClientAssetFrontEndRegistration,
            "live game-owned registration explicitly admits provider front end");
        bool duplicate=false;
        try{T6ContentPlugin.RegisterClientAssetOwner(_=>throw new Exception(),false);}
        catch(InvalidOperationException){duplicate=true;}
        rig.Check(duplicate,"a second game generation cannot replace the active client asset factory");
        var attach=typeof(T6ContentPlugin).GetMethod("AttachClientAssetOwner",BindingFlags.Instance|BindingFlags.NonPublic)!;
        var dispose=typeof(T6ContentPlugin).GetMethod("DisposeClientDatabase",BindingFlags.Instance|BindingFlags.NonPublic)!;
        attach.Invoke(plugin,[database]);
        var session=lifetime!.Session!;
        rig.Check(database.ClientAssetRetirementFence!=null&&
            ReferenceEquals(session,T6SndDatabaseSession.Acquire(database,0,false)),
            "pre-zone attachment establishes exactly one acknowledged session and pre-unmap fence");
        lifetime.Pump(0);
        rig.Check(!lifetime.DeviceInitialized&&lifetime.OutputAdmission.StartsWith("Uninitialized",StringComparison.Ordinal),
            "empty-bank readiness never substitutes for actual SD_Init admission");
        session.BeforeAssetRetirement=_=>false;
        bool pending=false;
        try{dispose.Invoke(plugin,[database]);}
        catch(TargetInvocationException error)when(error.InnerException is InvalidOperationException){pending=true;}
        rig.Check(pending&&database.Memory.MappedBytes==0x1000&&ReferenceEquals(lifetime.Session,session),
            "rejected playback retirement retains database bytes and matching owner for retry");
        rig.Check(!session.Pump(),"stopped producer does not fabricate source bank readiness");
        session.BeforeAssetRetirement=_=>true;
        dispose.Invoke(plugin,[database]);
        rig.Check(database.Memory.MappedBytes==0&&lifetime.Session==null,
            "admitted shutdown clears source memory and releases the client lifetime after the actual database");
        lifetime.Stop();lifetime.Dispose();
        registration.Dispose();
        rig.Check(!T6ContentPlugin.HasClientAssetFrontEndRegistration,
            "registration shutdown prevents successor database acquisition without removing retained fences");
    }

    static void CheckProviderBeforeClientRegistration(T6HudRig rig)
    {
        var current = typeof(T6ContentPlugin).GetField("current_", BindingFlags.Static | BindingFlags.NonPublic)!;
        var contextField = typeof(T6ContentPlugin).GetField("frontEndStartContext_", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var previous = current.GetValue(null);
        var provider = new T6ContentPlugin();
        var context = new Ferrite.Managed.GamePluginContext([], 1, 0);
        try
        {
            // Exercise the actual provider-first ordering without an installed
            // client/viewport. Missing-install admission remains fail-closed.
            provider.Start(context);
            rig.Check(ReferenceEquals(contextField.GetValue(provider), context) &&
                provider.FrontEndDiagnostic == "no install is mounted",
                "provider startup retains its actual context before client registration");
            using (var registration = T6ContentPlugin.RegisterClientAssetOwner(
                _ => throw new InvalidOperationException("No database may load without an install."), true))
            {
                rig.Check(T6ContentPlugin.HasClientAssetFrontEndRegistration &&
                    provider.FrontEndDiagnostic == "no install is mounted",
                    "late client registration rechecks provider admission without inventing an install or zone owner");
                provider.Stop();
                rig.Check(contextField.GetValue(provider) == null,
                    "provider shutdown retires deferred admission context");
            }
            using var successor = T6ContentPlugin.RegisterClientAssetOwner(
                _ => throw new InvalidOperationException("Stopped provider cannot load zones."), true);
            rig.Check(contextField.GetValue(provider) == null,
                "successor registration cannot revive a stopped provider");
        }
        finally
        {
            provider.Stop();
            current.SetValue(null, previous);
        }
    }
}
