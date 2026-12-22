namespace GameShelf
{
    internal enum WhatsNewFeature { SteamPlaytime, UpdateDetection, UpdateNotifications, Credits, StartupFix, SmallerApp }

    internal static class WhatsNew
    {
        internal const string Version = "1.2.6";
        internal const string Title = "New in " + Version;
        internal static bool IsAvailable => !AppBuild.IsPreview && AppBuild.VersionNumber == Version;

        // Keep the same card layout for future releases, with a cropped screenshot and a short title for each feature.
        internal static readonly (WhatsNewFeature Feature, string Preview, string Heading)[] Features = {
            (WhatsNewFeature.SteamPlaytime, null, "Steam playtime syncing"),
#if !APPDEX_MANUAL_DOWNLOAD
            (WhatsNewFeature.UpdateDetection, null, "Better update detection"),
            (WhatsNewFeature.UpdateNotifications, null, "Update notifications"),
#endif
            (WhatsNewFeature.Credits, null, "Credits"),
            (WhatsNewFeature.StartupFix, null, "Fixed startup crash"),
            (WhatsNewFeature.SmallerApp, null, "41% smaller app")
        };

        internal static bool ShouldShow(LibraryPreferences preferences) =>
            IsAvailable && preferences.LastSeenWhatsNewVersion != Version;
    }
}
