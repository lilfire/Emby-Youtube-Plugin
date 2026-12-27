using System.Reflection;

// Test only, loaded through DOTNET_STARTUP_HOOKS into the isolated server. It
// sends the production catalog client's requests to a synthetic local Google.
// The plugin file, its worker and the computer's own settings are unchanged.
internal class StartupHook
{
    public static void Initialize() => AppDomain.CurrentDomain.AssemblyLoad += (_, loaded) =>
    {
        if(loaded.LoadedAssembly.GetName().Name != "Emby.YouTubePlugin") return;
        var client = loaded.LoadedAssembly.GetType("Emby.YouTubePlugin.PersonalYouTubeCatalog", true)!
            .GetField("Client", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        typeof(HttpMessageInvoker).GetField("_handler", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(client, new Redirect());
    };
    private sealed class Redirect : HttpClientHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if(request.RequestUri!.Host != "www.googleapis.com") throw new HttpRequestException("Unexpected catalog host.");
            request.RequestUri = new Uri("http://127.0.0.1:18199" + request.RequestUri.PathAndQuery);
            return base.SendAsync(request, token);
        }
    }
}
