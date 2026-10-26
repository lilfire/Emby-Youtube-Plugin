using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Querying;

namespace Emby.YouTubePlugin;

internal static partial class PersonalYouTubeEventGate
{
    // Replace calls from nongeneric native producers to their generic async
    // helpers. Patching a generic helper's metadata does not establish that
    // the runtime's shared/R2R instantiation will execute that detour.
    private static MethodInfo? ForwardBridge(MethodInfo method)
    {
        if (!method.IsGenericMethod || method.ContainsGenericParameters || method.GetGenericArguments().Length != 1) return null;
        var argument = method.GetGenericArguments()[0];
        var parameters = method.GetParameters().Select(p => p.ParameterType).ToArray();
        var contract = (method.DeclaringType?.FullName, method.Name) switch {
            ("Emby.LiveTV.RecordingNotifier", "SendMessage") when method.ReturnType == typeof(void)
                && parameters.SequenceEqual(new[] { typeof(string), argument })
                => (nameof(ForwardRecording), "D08A4FCBA4DE0E94F33A73CE45409CD852683C2E0DDD0CFCB57A265CA3DC8900", "D51B596CBD8A71A55F084A4FEA92BE11298B9ABE6DD488CBF1141FB30D84226E"),
            ("Emby.Server.Implementations.EntryPoints.ServerEventNotifier", "SendMessageToAdminSessions") when method.ReturnType == typeof(void)
                && parameters.SequenceEqual(new[] { typeof(string), argument })
                => (nameof(ForwardAdmin), "703B5B5CAB967922B8F4FBCF7835101A0580D092D6D84DE2413A15D8C17E6B25", "8BACBD80FA7EC21AEC63D5305E15FBA9B7EC6A4F230D3DD73879139242BAA8A8"),
            ("Emby.Server.Implementations.EntryPoints.ServerEventNotifier", "SendMessageToUserSession") when method.ReturnType == typeof(void)
                && parameters.SequenceEqual(new[] { typeof(User), typeof(string), argument })
                => (nameof(ForwardUser), "FF25B8327ADE005FA62F754F4671FCCD04EDDE0B4CB4C3216D21025D89670843", "0B1FAC518EC45D91967A75DAEFFDD1DE18CEA927485EB323BB8FADCCD9618040"),
            ("Emby.Server.Implementations.Session.PartyEventNotifier", "Notify") when method.ReturnType == typeof(Task)
                && parameters.SequenceEqual(new[] { typeof(List<SessionInfo>), typeof(string), argument })
                => (nameof(ForwardParty), "590488CBA374B35335E3EC7F3C89340FEB02E7A00797B6E867CABA29DE6EE2E9", "ABA5A1A735CBDBF0F0FEE2B5028691F9B3578D4551C77A530657CC250FB39BB4"),
            _ => (null, "", "")
        };
        if (contract.Item1 == null) return null;
        var definition = method.GetGenericMethodDefinition();
        var state = definition.GetCustomAttribute<AsyncStateMachineAttribute>()?.StateMachineType.GetMethod("MoveNext", All);
        string Hash(MethodInfo target) => Convert.ToHexString(SHA256.HashData(target.GetMethodBody()!.GetILAsByteArray()!));
        if (state == null || Hash(definition) != contract.Item2 || !PersonalYouTubeNativeContractHash.Matches(Hash(state), contract.Item3))
            throw new InvalidOperationException("Unsupported native message forwarder.");
        return typeof(PersonalYouTubeEventGate).GetMethod(contract.Item1, All)!.MakeGenericMethod(argument);
    }
    private static void ForwardFailed(Exception error)
    {
        Volatile.Write(ref _lastFailure, "Forwarder:" + error.GetBaseException().GetType().Name);
        Interlocked.Increment(ref _dropped);
    }
    private static async void ForwardRecording<T>(object notifier, string name, T data)
    {
        Interlocked.Increment(ref _forwarded);
        try {
            var users = _users!.GetUserIdList(new UserQuery { EnableLiveTvAccess = true }, CancellationToken.None);
            await SendUserSessions(_sessions!, users, name, data, CancellationToken.None).ConfigureAwait(false);
        } catch (Exception error) { ForwardFailed(error); }
    }
    private static async void ForwardAdmin<T>(object notifier, string name, T data)
    {
        Interlocked.Increment(ref _forwarded);
        try { await SendAdminSessions(_sessions!, name, data, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception error) { ForwardFailed(error); }
    }
    private static async void ForwardUser<T>(object notifier, User user, string name, T data)
    {
        Interlocked.Increment(ref _forwarded);
        try { await SendUserSessions(_sessions!, new[] { user.InternalId }, name, data, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception error) { ForwardFailed(error); }
    }
    private static async Task ForwardParty<T>(object notifier, List<SessionInfo> sessions, string name, T data)
    {
        Interlocked.Increment(ref _forwarded);
        try { await Task.WhenAll(sessions.Select(session => Deliver(_sessions!, session, true, name, data, CancellationToken.None))).ConfigureAwait(false); }
        catch (Exception error) { ForwardFailed(error); }
    }
}
