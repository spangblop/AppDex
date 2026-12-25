namespace GameShelf
{
    internal enum WhatsNewFeature { ShortcutDrop, EpicSync }

    internal static class WhatsNew
    {
        internal const string Version = "1.2.7";
        internal const string Title = "New in " + Version;
        internal static bool IsAvailable => !AppBuild.IsPreview && AppBuild.VersionNumber == Version;

        // Keep the same card layout for future releases, with a cropped screenshot and a short title for each feature.
        internal static readonly (WhatsNewFeature Feature, string Preview, string Heading, string Description)[] Features = {
            (WhatsNewFeature.ShortcutDrop, null, "Drag and drop shortcuts",
                "Drag desktop shortcuts, games and websites into the window to add them to your library."),
            (WhatsNewFeature.EpicSync, null, "Epic Games sync fixed",
                "The new Epic Games Launcher is supported. Turn sync off and back on to restore previously removed games.")
        };

        internal static bool ShouldShow(LibraryPreferences preferences) =>
            IsAvailable && preferences.LastSeenWhatsNewVersion != Version;
    }
}
