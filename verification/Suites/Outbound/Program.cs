using System.Text.Json;
using System.Text.Json.Nodes;
using Emby.YouTubePlugin;

var rows = new List<object>();
void Check(string label, bool pass) { rows.Add(new { Label = label, Pass = pass }); if (!pass) throw new Exception(label); }
const string mixed = "{\"ItemsAdded\":[\"101\",\"202\",\"303\"],\"ItemsUpdated\":[101,202],\"FixtureControlStamp\":\"control\"}";
var a = PersonalYouTubeOutboundPayload.Filter("LibraryChanged", mixed, id => id == "202");
var b = PersonalYouTubeOutboundPayload.Filter("LibraryChanged", mixed, id => id == "101");
Check("mixed library recipient A preserves own and public", !a.Drop && a.Changed && a.Json.Contains("101") && a.Json.Contains("303") && !a.Json.Contains("202"));
Check("mixed library recipient B independently preserves own and public", !b.Drop && b.Changed && b.Json.Contains("202") && !b.Json.Contains("101"));
Check("input shared payload unchanged", mixed.Contains("101") && mixed.Contains("202"));
var empty = PersonalYouTubeOutboundPayload.Filter("LibraryChanged", "{\"ItemsAdded\":[\"202\"],\"FixtureControlStamp\":\"secret-activity\"}", id => id == "202");
Check("private-only event drops activity stamp", empty.Drop);
var sessions = "[{\"Id\":\"session-own\",\"NowPlayingItem\":{\"Id\":\"101\"},\"PlayState\":{\"PositionTicks\":7}},{\"Id\":\"session-other\",\"NowPlayingItem\":{\"Id\":\"202\"},\"PlayState\":{\"PositionTicks\":88},\"TranscodingInfo\":{\"secret\":true}},{\"Id\":\"session-public\",\"NowPlayingItem\":{\"Id\":\"303\"}}]";
var filtered = PersonalYouTubeOutboundPayload.Filter("Sessions", sessions, id => id == "202");
Check("whole inaccessible session removed", !filtered.Drop && JsonNode.Parse(filtered.Json)!.AsArray().Count == 2 && !filtered.Json.Contains("session-other") && !filtered.Json.Contains("PositionTicks\":88") && !filtered.Json.Contains("TranscodingInfo"));
var queue = PersonalYouTubeOutboundPayload.Filter("Sessions", "[{\"Id\":\"queue-session\",\"NowPlayingQueue\":[{\"Id\":\"303\"},{\"Id\":\"202\"}],\"LastActivityDate\":\"secret\"}]", id => id == "202");
Check("private queued item suppresses session activity", queue.Json == "[]");
const string studioSession = "[{\"NowPlayingItem\":{\"Id\":\"303\",\"Studios\":[{\"Id\":202,\"Name\":\"hidden\"}]},\"PlayState\":{\"IsPaused\":false}}]";
var redacted = PersonalYouTubeOutboundPayload.Filter("Sessions", studioSession, id => id == "202");
Check("restricted studio does not hide public playback", redacted.Changed && !redacted.Drop &&
    redacted.Json == "[{\"NowPlayingItem\":{\"Id\":\"303\"},\"PlayState\":{\"IsPaused\":false}}]");
Check("allowed studio remains available", PersonalYouTubeOutboundPayload.Filter("Sessions", studioSession, _ => false).Json == studioSession);
Check("restricted item remains hidden with studio", PersonalYouTubeOutboundPayload.Filter("Sessions", studioSession, _ => true).Json == "[]");
Check("restricted queue remains hidden with studio", PersonalYouTubeOutboundPayload.Filter("Sessions",
    studioSession.Replace("\"PlayState\"", "\"NowPlayingQueue\":[{\"Id\":\"404\"}],\"PlayState\""), id => id != "303").Json == "[]");
var collision = PersonalYouTubeOutboundPayload.Filter("Sessions", "[{\"Id\":\"202\",\"NowPlayingItem\":{\"Id\":\"303\"}}]", id => id == "202");
Check("session identity cannot collide with a private item number", !collision.Drop && !collision.Changed);
var dto = PersonalYouTubeOutboundPayload.Filter("Items", "{\"Items\":[{\"Id\":101},{\"Id\":202}],\"TotalRecordCount\":2}", id => id == "202");
Check("filtered list count follows retained items", JsonNode.Parse(dto.Json)!["TotalRecordCount"]!.GetValue<int>() == 1);
foreach (var key in new[] { "ServerId", "UserId", "SessionId", "DeviceId", "LiveStreamId", "JobId", "JobItemId" })
{
    var value = "{\"" + key + "\":\"202\",\"ItemId\":\"101\"}";
    var result = PersonalYouTubeOutboundPayload.Filter("Control", value, id => id == "202");
    Check(key + " independent identity does not collide with item", !result.Drop && !result.Changed);
}
var current = true;
Check("owner initially permitted", !PersonalYouTubeOutboundPayload.Filter("Play", "{\"ItemIds\":[\"101\"]}", _ => !current).Drop);
current = false;
var retired = PersonalYouTubeOutboundPayload.Filter("Play", "{\"ItemId\":\"101\"}", _ => !current);
Check("fresh callback denies retired source", retired.Drop);
Check("private-only Play array drops the entire command", PersonalYouTubeOutboundPayload.Filter("Play", "{\"ItemIds\":[202],\"StartPositionTicks\":55}", id => id == "202").Drop);
Check("mixed Play array is rejected atomically", PersonalYouTubeOutboundPayload.Filter("Play", "{\"ItemIds\":[101,202,303]}", id => id == "202").Drop);
Check("nested inaccessible GeneralCommand is rejected atomically", PersonalYouTubeOutboundPayload.Filter("GeneralCommand", "{\"Name\":\"DisplayContent\",\"Arguments\":{\"ItemId\":\"202\"}}", id => id == "202").Drop);
Check("public control arrays remain unchanged", PersonalYouTubeOutboundPayload.Filter("Play", "{\"ItemIds\":[101,303]}", id => id == "202") is { Drop: false, Changed: false });
Check("malformed payload fails closed", PersonalYouTubeOutboundPayload.Filter("LibraryChanged", "{", _ => false).Drop);
if (args.Length > 0) File.WriteAllText(args[0], JsonSerializer.Serialize(new { Passed = rows.Count, Rows = rows }, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"Passed {rows.Count} outbound payload controls.");
