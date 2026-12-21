using System;
using System.IO;

namespace GameShelf
{
    internal static class AppBuild
    {
#if APPDEX_PREVIEW
        internal const string Name = "AppDex Preview";
#else
        internal const string Name = "AppDex";
#endif

#if APPDEX_MANUAL_DOWNLOAD
        internal const string UpdateVariantSuffix = "-fukudefender";
#else
        internal const string UpdateVariantSuffix = "";
#endif

        internal const string VersionNumber = "1.2.5";
        internal const string VersionLabel = VersionNumber + UpdateVariantSuffix;

        internal static bool IsPreview => Name == "AppDex Preview";

        internal static string DataDirectory => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Name);
    }
}
