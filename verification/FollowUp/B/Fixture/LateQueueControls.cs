using System.Reflection;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;

namespace FollowUpBFixture;

[Route("/FollowUpB/LateQueue", "POST")]
[Authenticated(Roles = "Admin")]
public sealed class LateQueueRequest : IReturn<object>
{
    public string Action { get; set; } = "";
    public string Stamp { get; set; } = "";
    public long ItemId { get; set; }
    public long PrivateId { get; set; }
}
public sealed partial class FixtureService
{
    private static readonly object QueueProbeLock = new();
    private static readonly ManualResetEventSlim QueueProbeRelease = new(true);
    private static bool QueueProbeInstalled, QueueProbePaused;
    private static string QueueProbeStamp = "";
    private static object? QueueProbeRecorder;
    private static Task? QueueProbeSubmission;
    private static long QueueProbeItem, QueueProbePrivate;
    private static string QueueProbeOriginalPath = "";

    private static void PauseQueuedDelivery(object __1)
    {
        lock (QueueProbeLock)
        {
            if (QueueProbeRelease.IsSet || Get(__1, "Title") as string != "B_Queued_" + QueueProbeStamp) return;
            QueueProbePaused = true;
        }
        try
        {
            if (!QueueProbeRelease.Wait(TimeSpan.FromSeconds(20))) throw new TimeoutException("Queued delivery probe timed out.");
        }
        finally { lock (QueueProbeLock) QueueProbePaused = false; }
    }
    public object Post(LateQueueRequest request)
    {
        if (!Guid.TryParse(request.Stamp, out _)) throw new ArgumentException("Fixture stamp required.");
        lock (QueueProbeLock)
        {
            if (request.Action == "Arm")
            {
                if (!QueueProbeRelease.IsSet) throw new InvalidOperationException("Queue probe already armed.");
                var item = _library.GetItemById(request.ItemId);
                var target = _library.GetItemById(request.PrivateId);
                var media = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(_paths.ProgramDataPath)!, "media", "native-client")) + Path.DirectorySeparatorChar;
                var proof = Call(Create(Production("PersonalYouTubeSourceAttestations"), Personal), "Find", request.PrivateId);
                if (item is not Video || target is not Video || proof == null || !File.Exists(item.Path)
                    || !Path.GetFullPath(item.Path).StartsWith(media, StringComparison.OrdinalIgnoreCase)
                    || !Path.GetFileName(item.Path).StartsWith("PrivateNativeVideo_", StringComparison.Ordinal)
                    || Get(proof, "Path") as string != target.Path) throw new ArgumentException("Owned public fixture and attested private target required.");
                if (!QueueProbeInstalled)
                {
                    var harmonyAssembly = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "0Harmony");
                    var harmonyType = harmonyAssembly.GetType("HarmonyLib.Harmony", true)!;
                    var patch = Activator.CreateInstance(harmonyAssembly.GetType("HarmonyLib.HarmonyMethod", true)!,
                        typeof(FixtureService).GetMethod(nameof(PauseQueuedDelivery), Any)!)!;
                    var native = Production("PersonalYouTubeGlobalOutputGate").GetMethod("DeliverNotification", Any)!;
                    harmonyType.GetMethods().Single(m => m.Name == "Patch" && m.GetParameters().Length == 5)
                        .Invoke(Activator.CreateInstance(harmonyType, "followup-b.queue-pause"), new object?[] { native, patch, null, null, null });
                    QueueProbeInstalled = true;
                }
                QueueProbeStamp = request.Stamp; QueueProbeItem = item.InternalId; QueueProbePrivate = target.InternalId;
                QueueProbeOriginalPath = item.Path; QueueProbePaused = false; QueueProbeRecorder = null; QueueProbeSubmission = null;
                QueueProbeRelease.Reset();
            }
            else if (request.Stamp != QueueProbeStamp) throw new ArgumentException("Unknown queue probe.");
            else if (request.Action == "Enqueue")
            {
                if (QueueProbeSubmission != null) throw new InvalidOperationException("Queue probe already submitted.");
                var managerType = Native("Emby.Notifications.NotificationManager"); var manager = ResolveNative(managerType);
                var notificationType = Native("Emby.Notifications.NotificationInfo"); var notification = Activator.CreateInstance(notificationType)!;
                foreach (var pair in new Dictionary<string, object> { ["Id"] = request.Stamp, ["FriendlyName"] = "B queued control", ["Enabled"] = true,
                    ["EventIds"] = new[] { "b.isolated.control" }, ["UserIds"] = Array.Empty<string>(), ["DeviceIds"] = Array.Empty<string>(), ["LibraryIds"] = Array.Empty<string>() })
                    notificationType.GetProperty(pair.Key)!.SetValue(notification, pair.Value);
                var notifications = Array.CreateInstance(notificationType, 1); notifications.SetValue(notification, 0);
                var rawType = Native("Emby.Notifications.NotificationRequest"); var raw = Activator.CreateInstance(rawType)!;
                rawType.GetProperty("Title")!.SetValue(raw, "B_Queued_" + request.Stamp);
                rawType.GetProperty("Item")!.SetValue(raw, _library.GetItemById(QueueProbeItem));
                rawType.GetProperty("EventId")!.SetValue(raw, "b.isolated.control");
                QueueProbeRecorder = typeof(DispatchProxy).GetMethods().Single(m => m.Name == "Create" && m.IsGenericMethodDefinition)
                    .MakeGenericMethod(Native("Emby.Notifications.INotifier"), typeof(NotificationRecorder)).Invoke(null, null)!;
                var recorder = QueueProbeRecorder;
                QueueProbeSubmission = Task.Run(() => managerType.GetMethods(Any).Single(m => m.Name == "SendNotification" && m.GetParameters().Length == 4)
                    .Invoke(manager, new object[] { recorder, notifications, raw, false }));
            }
            else if (request.Action == "Repoint")
            {
                if (!QueueProbePaused) throw new InvalidOperationException("Actual native delivery must be paused first.");
                var item = _library.GetItemById(QueueProbeItem);
                if (item.Path != QueueProbeOriginalPath) throw new InvalidOperationException("Source already changed.");
                item.Path = _library.GetItemById(QueueProbePrivate).Path;
                _library.UpdateItem(item, item.GetParent(), ItemUpdateType.MetadataEdit, null);
            }
            else if (request.Action == "Release") QueueProbeRelease.Set();
            else if (request.Action != "State") throw new ArgumentException("Unknown queue action.");
            return new { Paused = QueueProbePaused, Released = QueueProbeRelease.IsSet,
                Deliveries = (QueueProbeRecorder as NotificationRecorder)?.Titles.Count ?? 0,
                SubmissionFailed = QueueProbeSubmission?.IsFaulted == true,
                SourceRepointed = _library.GetItemById(QueueProbeItem)?.Path != QueueProbeOriginalPath };
        }
    }
}
