using System.Reflection;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;

namespace FollowUpBFixture;

[Route("/FollowUpD/DerivedProgress", "GET,POST")]
[Authenticated(Roles = "Admin")]
public sealed class DDerivedProgressRequest : IReturn<object> { public long ItemId { get; set; } }
public sealed partial class FixtureService
{
    public object Get(DDerivedProgressRequest request) => DDerivedProgress.Snapshot();
    public object Post(DDerivedProgressRequest request)
    {
        var proof = Call(Create(Production("PersonalYouTubeSourceAttestations"), Personal), "Find", request.ItemId);
        var owner = proof == null ? null : _users.GetUserById((Guid)Get(proof, "Owner")!);
        if (owner?.Name != "native-privacy-fixture-a" || owner.Policy.IsAdministrator) throw new ArgumentException("Attested synthetic A required.");
        DDerivedProgress.Install(Production("PersonalYouTubeLiveGate"), request.ItemId);
        return DDerivedProgress.Snapshot();
    }
}
// Observe the existing, non-inlined authority check. No timing or IO adapter.
internal static class DDerivedProgress
{
    private const BindingFlags Any=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Instance;
    private sealed record Seen(WeakReference<object> Reader,string Trace,long Binding,long Lease,string Output,string Mode);
    private static readonly object Gate=new();
    private static readonly List<Seen> Readers=new();
    private static readonly List<object> Failures=new();
    private static bool Installed;
    private static long Source;
    private static object? Field(object value,string name)=>value.GetType().GetField(name,Any)!.GetValue(value);
    private static object Property(object value,string name)=>value.GetType().GetProperty(name,Any)!.GetValue(value)!;
    internal static void Install(Type live,long source)
    {
        lock(Gate)
        {
            if(Installed) throw new InvalidOperationException("One observed source per fixture.");
            Source=source;
            var assembly=AppDomain.CurrentDomain.GetAssemblies().Single(a=>a.GetName().Name=="0Harmony");
            var harmony=assembly.GetType("HarmonyLib.Harmony",true)!; var method=assembly.GetType("HarmonyLib.HarmonyMethod",true)!;
            var instance=Activator.CreateInstance(harmony,"followup-d.derived-reader-observer")!;
            harmony.GetMethods().Single(m=>m.Name=="Patch"&&m.GetParameters().Length==5).Invoke(instance,new object?[]{
                live.GetNestedType("LiveReader",Any)!.GetMethod("Check",Any),Activator.CreateInstance(method,typeof(DDerivedProgress).GetMethod(nameof(BeforeCheck),Any)!),null,null,
                Activator.CreateInstance(method,typeof(DDerivedProgress).GetMethod(nameof(CheckFailed),Any)!)});
            Installed=true;
        }
    }
    private static Exception? CheckFailed(object __instance,Exception? __exception)
    {
        if(__exception==null) return null;
        try
        {
            var frame=Field(__instance,"_frame")!; var converted=Field(frame,"Converted"); var lease=Field(frame,"Lease")!;
            bool Invoke(object value,string name,params object[] args)=>(bool)value.GetType().GetMethod(name,Any)!.Invoke(value,args)!;
            var live=frame.GetType().DeclaringType!;
            var barrier=live.Assembly.GetType("Emby.YouTubePlugin.PersonalYouTubeNativeSourceBarrier",true)!.GetMethod("Snapshot",Any)!.Invoke(null,null)!;
            var directory=live.GetField("_directory",Any)!.GetValue(null)!;
            var credential=Field(frame,"Credential")!;
            var authority=live.Assembly.GetType("Emby.YouTubePlugin.PersonalYouTubeSourceAuthorityStamp",true)!.GetMethod("Read",Any)!
                .Invoke(null,new object?[]{directory,Field(credential,"UserId")});
            lock(Gate) Failures.Add(new {Position=Field(__instance,"_position"),Mode=Field(frame,"Mode"),
                RequestCancelled=((IRequest)Field(frame,"Request")!).CancellationToken.IsCancellationRequested,
                FrameAllowed=Invoke(frame,"Allowed"),CredentialCurrent=Invoke(Field(frame,"Credential")!,"Current"),
                LeaseClosed=Field(lease,"Closed"),LeaseCurrent=Invoke(lease,"Current",true,false),
                ConversionReady=converted==null?null:Field(converted,"Ready"),
                ConversionCurrent=converted!=null&&Invoke(converted,"Current",true),
                ConversionCancelled=converted!=null&&((CancellationTokenSource)Field(converted,"Cancellation")!).IsCancellationRequested,
                OutputEpoch=Field(frame,"OutputEpoch"),CurrentEpoch=Property(barrier,"Version"),
                AuthorityMatches=Equals(Field(frame,"OutputAuthority"),authority)});
        } catch(Exception error) { lock(Gate) Failures.Add(new {DiagnosticError=error.GetType().Name}); }
        return __exception;
    }
    private static void BeforeCheck(object __instance)
    {
        lock(Gate)
        {
            if(Readers.Any(row=>row.Reader.TryGetTarget(out var reader)&&ReferenceEquals(reader,__instance))) return;
            var frame=Field(__instance,"_frame")!;
            if((long)Field(frame,"ItemId")! != Source) return;
            var request=(IRequest)Field(frame,"Request")!; var trace=request.Headers["X-D-Transfer-Trace"]??"";
            if(!Guid.TryParse(trace,out _)) return;
            var lease=Field(frame,"Lease")!; var converted=Field(frame,"Converted");
            var owner=converted??lease;
            var identity=Field(owner,"Identity")!;
            var path=(string?)Field(frame,"NativeOutput")??(converted==null?"":(string)Field(converted,"Path")!);
            Readers.Add(new(new WeakReference<object>(__instance),trace,(long)Property(identity,"JobItemId"),
                (long)Property(Field(lease,"Identity")!,"JobItemId"),path,(string)Field(frame,"Mode")!));
        }
    }
    internal static object Snapshot()
    {
        lock(Gate) return new {Installed,SourceId=Source,Failures=Failures.ToArray(),Readers=Readers.Select(row=>{
            var alive=row.Reader.TryGetTarget(out var reader);
            return new {row.Trace,BindingId=row.Binding,LeaseId=row.Lease,row.Mode,Output=row.Output,
                Position=alive?(long?)Field(reader!,"_position"):null,Length=alive?(long?)Field(reader!,"_length"):null};
        }).ToArray()};
    }
}
