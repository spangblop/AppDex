namespace GameShelf
{
    internal enum WhatsNewFeature { ModdedInstances, MassEdit }

    internal static class WhatsNew
    {
        internal const string Version = "1.2.0";
        internal const string Title = "New in " + Version;
        internal static bool IsAvailable => !AppBuild.IsPreview && AppBuild.VersionNumber == Version;

        // Keep the same card layout for future releases, with a cropped screenshot and a short title for each feature.
        internal static readonly (WhatsNewFeature Feature, string Preview, string Heading)[] Features = {
            (WhatsNewFeature.ModdedInstances, "Modded-instances.png", "Import modded instances"),
            (WhatsNewFeature.MassEdit, "Mass-edit.png", "Bulk remove")
        };

        internal static bool ShouldShow(LibraryPreferences preferences) =>
            IsAvailable && preferences.LastSeenWhatsNewVersion != Version;
    }
}
