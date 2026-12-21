namespace GameShelf
{
    internal enum WhatsNewFeature { AnonymousFeedback }

    internal static class WhatsNew
    {
        internal const string Version = "1.2.5";
        internal const string Title = "New in " + Version;
        internal static bool IsAvailable => !AppBuild.IsPreview && AppBuild.VersionNumber == Version;

        // Keep the same card layout for future releases, with a cropped screenshot and a short title for each feature.
        internal static readonly (WhatsNewFeature Feature, string Preview, string Heading)[] Features = {
            (WhatsNewFeature.AnonymousFeedback, null, "Feedback / Message me button")
        };

        internal static bool ShouldShow(LibraryPreferences preferences) =>
            IsAvailable && preferences.LastSeenWhatsNewVersion != Version;
    }
}
