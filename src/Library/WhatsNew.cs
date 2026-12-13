namespace GameShelf
{
    internal enum WhatsNewFeature { TilePreview, WindowScaling, Artwork, LaunchDetection, Pins, LibraryHealth }

    internal static class WhatsNew
    {
        internal const string Version = "1.1.0";
        internal const string Title = "New in " + Version;
        internal static bool IsAvailable => !AppBuild.IsPreview && AppBuild.VersionNumber == Version;

        // Keep the same card layout for future releases, with a cropped screenshot and a short title for each feature.
        internal static readonly (WhatsNewFeature Feature, string Preview, string Heading)[] Features = {
            (WhatsNewFeature.TilePreview, "Tile-preview.png", "Editable tile preview"),
            (WhatsNewFeature.WindowScaling, "Window-scaling.png", "Window scaling"),
            (WhatsNewFeature.Artwork, "Artwork-position.png", "Per-game artwork positioning"),
            (WhatsNewFeature.LaunchDetection, "Launch-detection.png", "Better launch detection"),
            (WhatsNewFeature.Pins, "Pinned-sidebar.png", "Collapsible pins"),
            (WhatsNewFeature.LibraryHealth, "Library-health.png", "Library health check")
        };

        internal static bool ShouldShow(LibraryPreferences preferences) =>
            IsAvailable && preferences.LastSeenWhatsNewVersion != Version;
    }
}
