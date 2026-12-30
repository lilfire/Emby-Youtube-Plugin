using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;

namespace Emby.YouTubePlugin
{
    internal sealed class PersonalYouTubeBootstrap
    {
        private readonly IUserManager _userManager;
        private readonly IHttpServer _httpServer;
        private readonly IAuthorizationContext _authorization;
        private readonly IHttpResultFactory _personalResults;
        private readonly MediaBrowser.Controller.Security.IAuthenticationRepository _authentications;

        internal PersonalYouTubeBootstrap(IUserManager userManager, IHttpServer httpServer,
            IAuthorizationContext authorization, IHttpResultFactory personalResults,
            MediaBrowser.Controller.Security.IAuthenticationRepository authentications)
        {
            _userManager = userManager;
            _httpServer = httpServer;
            _authorization = authorization;
            _personalResults = personalResults;
            _authentications = authentications;
        }

        internal PersonalYouTubeJobs? Start(ILibraryManager? library)
        {
            if (library == null) return null;
            var creationGuard = PersonalYouTubeNativeCreationHook.Install(library);
            YouTubeChannel.LogPublic(creationGuard.Installed
                ? "[YT] Verified personal native creation guard installed."
                : "[YT] Personal native creation unavailable: " + creationGuard.Error);
            if (Plugin.DataPath == null) return null;
            var personalDirectory = Path.Combine(Plugin.DataPath, "youtube-personal");
            PersonalYouTubeDispatchGuard.Install(_httpServer, personalDirectory);
            var historyReady = false;
            try
            {
                PersonalYouTubeRecoveryHistory.Attach(personalDirectory);
                historyReady = true;
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or System.Security.Cryptography.CryptographicException)
            {
                YouTubeChannel.LogPublic("[YT] Personal recovery history unavailable. Private access is blocked.");
            }
            if (creationGuard.Installed)
                PersonalYouTubeNativeCreationHook.TrackMembers(library, personalDirectory);
            // Install list filtering before the reference gate can report
            // readiness to clients reconnecting during server startup.
            var listGate = PersonalYouTubeItemListGate.Install(_httpServer, library, _authorization,
                personalDirectory, _personalResults, _authentications);
            YouTubeChannel.LogPublic(listGate.Installed
                ? "[YT] Audited personal item-list gate installed."
                : "[YT] Personal item-list gate unavailable: " + listGate.Error);
            var serviceGate = PersonalYouTubeServiceReferenceGate.Install(_httpServer, library, _authorization,
                personalDirectory, _personalResults);
            YouTubeChannel.LogPublic(serviceGate.Installed
                ? "[YT] Audited personal item service gate installed."
                : "[YT] Personal item service gate unavailable: " + serviceGate.Error);
            var dispatchReady = PersonalYouTubeDispatchGuard.CompleteInstallation();
            if (!dispatchReady) YouTubeChannel.LogPublic("[YT] Personal dispatcher unavailable. Check server build and conflicting plugins.");
            if (dispatchReady && historyReady && Plugin.Instance?.Options.PersonalYouTubeAlphaEnabled == true
                && creationGuard.Installed && serviceGate.Installed && listGate.Installed)
            {
                try { return PersonalYouTubeJobRuntime.Start(personalDirectory, library, Plugin.Instance.Options, _userManager); }
                catch (Exception) { YouTubeChannel.LogPublic("[YT] Personal job recovery failed. Inspect alpha status."); }
            }

            // Old publications still need account cleanup when the catalog is disabled.
            if (!historyReady) return null;
            try { return PersonalYouTubeJobRuntime.StartCleanup(personalDirectory, library, _userManager); }
            catch (Exception)
            {
                YouTubeChannel.LogPublic("[YT] Personal account cleanup unavailable.");
                return null;
            }
        }
    }
}
