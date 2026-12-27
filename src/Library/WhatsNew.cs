namespace GameShelf
{
    internal enum WhatsNewFeature { ShortcutDrop, QuickLaunch, Artwork, Library, Backups }

    internal static class WhatsNew
    {
        internal const string Version = "1.3.0";
        internal const string Title = "New in " + Version;
        internal static bool IsAvailable => !AppBuild.IsPreview && AppBuild.VersionNumber == Version;

        // Keep the same card layout for future releases, with a cropped screenshot and a short title for each feature.
        internal static readonly (WhatsNewFeature Feature, string Preview, string Heading, string Description)[] Features = {
            (WhatsNewFeature.ShortcutDrop, null, "Improved shortcut importing",
                "Drag shortcuts into the window, including apps with launch arguments and working directories."),
            (WhatsNewFeature.QuickLaunch, null, "Customize Quick Launch",
                "Choose your own keyboard shortcut, and filter the list to pinned or recently played games."),
            (WhatsNewFeature.Artwork, null, "Customize artwork",
                "Search for Steam cover artwork and personalize your library background, layout and animation."),
            (WhatsNewFeature.Library, null, "A more flexible library",
                "Find missing games, undo accidental removals, and customize how many apps appear per page."),
            (WhatsNewFeature.Backups, null, "Automatic backups",
                "Daily backups protect your library, artwork, playtime and settings. Restore them from Backup and restore.")
        };

        internal static bool ShouldShow(LibraryPreferences preferences) =>
            IsAvailable && preferences.LastSeenWhatsNewVersion != Version;
    }
}
