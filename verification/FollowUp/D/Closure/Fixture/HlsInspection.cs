using System.Collections;
using System.Text.RegularExpressions;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;

namespace FollowUpBFixture;

[Route("/FollowUpD/HlsInspection","GET")]
[Authenticated(Roles = "Admin")]
public sealed class DHlsInspection : IReturn<object> { }

public sealed partial class FixtureService
{
    // Observe owned native HLS callbacks without reporting session IDs, paths
    // or credentials. This fixture neither starts nor changes any conversion.
    public object Get(DHlsInspection request)
    {
        static IEnumerable<object> Values(object source) =>
            ((IEnumerable)source).Cast<object>().Select(x => Get(x,"Value")!);
        static object? Field(object item,string name) => item.GetType().GetField(name,Any)?.GetValue(item);
        static string Name(string? path)
        {
            var name = Path.GetFileName(path) ?? "";
            return Regex.IsMatch(name,@"\Aoutput[_a-zA-Z0-9.]{1,48}\z") ? name : "Other";
        }
        var leases = Production("PersonalYouTubeLiveGate").GetField("Leases",Any)!.GetValue(null)!;
        var observations = new List<object>();
        foreach (var lease in Values(leases))
        foreach (var conversion in Values(Field(lease,"Conversions")!))
        {
            var job = Field(conversion,"NativeJob");
            var directory = Field(conversion,"Directory") as string;
            if (job == null || directory == null || !Directory.Exists(directory)
                || Field(conversion,"Path") as string != Path.Combine(directory,"output.m3u8")) continue;
            var rows = job.GetType().GetMethod("GetCompletedSegments",Any)!.Invoke(job,null)!;
            observations.Add(new {
                Files = Directory.GetFiles(directory).Select(Name).ToArray(),
                Segments = Values(rows).Select(row => new { Type = Convert.ToInt32(Get(row,"SegmentType")),
                    File = Name(Get(row,"Filename") as string), Index = Get(row,"Index") }).ToArray(),
                Exited = Get(job,"HasExited"), Running = Get(Get(job,"EncodingRunner"),"IsRunning"),
                ExitCode = Get(Get(job,"EncodingRunner"),"LastExitCode"),
                Ready = Field(conversion,"Ready")
            });
        }
        return new { Observations = observations };
    }
}
