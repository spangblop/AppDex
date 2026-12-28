namespace GameShelf
{
    internal enum WhatsNewFeature { Backups, ShortcutDrop, Artwork }

    internal static class WhatsNew
    {
        internal const string Version = "1.3.0";
        internal const string Title = "New in " + Version;
        internal static bool IsAvailable => !AppBuild.IsPreview && AppBuild.VersionNumber == Version;

        // Keep the same card layout for future releases, with a cropped screenshot and a short title for each feature.
        internal static readonly (WhatsNewFeature Feature, string Preview, string Heading, string Description, string ActionLabel)[] Features = {
            (WhatsNewFeature.Backups, "1.3.0-backups.png", "Automatic backups",
                "Your library, playtime and settings are backed up every day.", "Open backup settings"),
            (WhatsNewFeature.ShortcutDrop, "1.3.0-shortcuts.png", "Improved shortcuts",
                "Drag desktop shortcuts into the window to add apps. More shortcuts now work automatically.", "Try in the library"),
            (WhatsNewFeature.Artwork, "1.3.0-background.png", "Custom background artwork",
                "Choose your own background images for apps and customize how they appear behind the library.", "Customize background")
        };

        internal static bool ShouldShow(LibraryPreferences preferences) =>
            IsAvailable && preferences.LastSeenWhatsNewVersion != Version;
    }
}
