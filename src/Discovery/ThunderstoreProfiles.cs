using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using Microsoft.Win32;

namespace GameShelf
{
    internal sealed class ThunderstoreSetupRequiredException : ModdedSetupException
    {
        internal ThunderstoreSetupRequiredException() :
            base("Start this profile in Thunderstore once to prepare its mod loader, then try again.") { }
    }

    internal sealed class ThunderstoreProfile
    {
        internal string Name;
        internal string Directory;
        internal bool Supported;
        internal int? ModCount;
    }

    internal sealed class ThunderstoreGame
    {
        internal string Key;
        internal string Name;
        internal SteamTitle Steam;
        internal ImportCandidate Epic;
        internal string Executable;
        internal ThunderstoreProfile[] Profiles;
    }

    internal static class ThunderstoreProfiles
    {
        internal static string DefaultDirectory => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Thunderstore Mod Manager", "DataFolder");

        internal static string NameKey(string name) => new string((name ?? "").Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();

        internal static ThunderstoreGame[] ScanAutomatic(string preferred, IEnumerable<SteamTitle> installed, IEnumerable<ImportCandidate> epic)
        {
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var roots = new[] { preferred, DefaultDirectory,
                Path.Combine(local, "Thunderstore Mod Manager", "DataFolder"),
                Path.Combine(roaming, "r2modmanPlus-local"), Path.Combine(local, "r2modmanPlus-local") }
                .Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase);
            return ScanRoots(roots, installed, epic).GroupBy(game => NameKey(game.Key))
                .Select(group =>
                {
                    var game = group.First();
                    game.Profiles = group.SelectMany(item => item.Profiles)
                        .GroupBy(profile => profile.Directory, StringComparer.OrdinalIgnoreCase).Select(items => items.First())
                        .OrderBy(profile => profile.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
                    return game;
                }).OrderBy(game => game.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        }

        internal static ThunderstoreGame[] Scan(string root, IEnumerable<SteamTitle> installed, IEnumerable<ImportCandidate> epic)
            => ScanRoots(new[] { root }, installed, epic).OrderBy(game => game.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();

        private static IEnumerable<ThunderstoreGame> ScanRoots(IEnumerable<string> roots, IEnumerable<SteamTitle> installed, IEnumerable<ImportCandidate> epic)
        {
            var steam = installed.ToArray();
            // Build only the indexes that are actually needed, and share them across the discovered roots.
            ILookup<string, SteamTitle> byName = null, byExecutable = null;
            ILookup<string, ImportCandidate> byEpicName = null;
            foreach (var root in roots)
            foreach (var folder in Directories(root))
            {
                string key = Path.GetFileName(folder);
                var profiles = Directories(Path.Combine(folder, "profiles"))
                    .Where(path => File.Exists(Path.Combine(path, "mods.yml")) ||
                        Directory.Exists(Path.Combine(path, "BepInEx")))
                    .Select(path => new ThunderstoreProfile { Directory = path, Name = Path.GetFileName(path),
                        Supported = SupportsProfile(path), ModCount = CountMods(path) })
                    .OrderBy(profile => profile.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
                if (profiles.Length == 0) continue;
                string normalized = NameKey(key);
                if (byName == null) byName = steam.SelectMany(title =>
                    new[] { NameKey(title.Name), NameKey(Path.GetFileName(title.Directory)) }.Distinct(),
                    (title, name) => (title, name)).ToLookup(pair => pair.name, pair => pair.title);
                var matches = byName[normalized].ToArray();
                if (matches.Length == 0)
                {
                    if (byExecutable == null) byExecutable = steam.SelectMany(title => ExecutableNames(title.Directory),
                        (title, name) => (title, name)).ToLookup(pair => pair.name, pair => pair.title);
                    matches = byExecutable[normalized].ToArray();
                }
                if (matches.Length == 0)
                {
                    var ids = profiles.Select(profile => ProfileSteamId(profile.Directory)).Where(id => id != 0).Distinct().ToArray();
                    if (ids.Length == 1) matches = steam.Where(title => title.AppId == ids[0]).ToArray();
                }
                var titleMatch = matches.Length == 1 ? matches[0] : null;
                ImportCandidate epicMatch = null;
                if (titleMatch == null)
                {
                    if (byEpicName == null) byEpicName = epic.SelectMany(app =>
                        new[] { NameKey(app.Name), NameKey(Path.GetFileNameWithoutExtension(app.Executable)) }.Distinct(),
                        (app, name) => (app, name)).ToLookup(pair => pair.name, pair => pair.app);
                    var epicMatches = byEpicName[normalized];
                    if (epicMatches.Count() == 1) epicMatch = epicMatches.First();
                }
                string executable = FindExecutable(titleMatch?.Directory, key, titleMatch?.Name) ?? epicMatch?.Executable;
                if (executable == null && titleMatch == null && epicMatch == null)
                    executable = FindRegisteredExecutable(key);
                yield return new ThunderstoreGame { Key = key, Name = titleMatch?.Name ?? epicMatch?.Name ?? key, Steam = titleMatch,
                    Epic = epicMatch, Executable = executable,
                    Profiles = profiles };
            }
        }

        private static int? CountMods(string directory)
        {
            string file = Path.Combine(directory, "mods.yml");
            try
            {
                if (!File.Exists(file) || new FileInfo(file).Length > 8 * 1024 * 1024) return null;
                int count = 0;
                foreach (string line in File.ReadLines(file))
                    if (line.StartsWith("- ", StringComparison.Ordinal)) count++;
                return count;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        private static uint ProfileSteamId(string directory)
        {
            string file = Path.Combine(directory, "steam_appid.txt");
            try
            {
                if (File.Exists(file) && new FileInfo(file).Length < 64 &&
                    uint.TryParse(File.ReadAllText(file).Trim(), out uint id)) return id;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return 0;
        }

        private static IEnumerable<string> ExecutableNames(string directory)
        {
            if (!Directory.Exists(directory)) return Array.Empty<string>();
            try { return Directory.GetFiles(directory, "*.exe").Select(file => NameKey(Path.GetFileNameWithoutExtension(file))).Distinct(); }
            catch (IOException) { return Array.Empty<string>(); }
            catch (UnauthorizedAccessException) { return Array.Empty<string>(); }
        }

        private static string FindRegisteredExecutable(string key)
        {
            string normalized = NameKey(key);
            var executables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
            foreach (var view in Environment.Is64BitOperatingSystem ? new[] { RegistryView.Registry32, RegistryView.Registry64 } :
                new[] { RegistryView.Registry32 })
            {
                try
                {
                    using (var registry = RegistryKey.OpenBaseKey(hive, view))
                    using (var uninstall = registry.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"))
                    {
                        if (uninstall == null) continue;
                        foreach (string name in uninstall.GetSubKeyNames())
                        using (var app = uninstall.OpenSubKey(name))
                        {
                            string title = app?.GetValue("DisplayName") as string;
                            string path = Environment.ExpandEnvironmentVariables((app?.GetValue("InstallLocation") as string ?? "").Trim().Trim('"'));
                            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path)) continue;
                            if (NameKey(title) != normalized && NameKey(Path.GetFileName(path.TrimEnd('\\'))) != normalized) continue;
                            var executable = FindExecutable(path, key, title);
                            if (executable != null) executables.Add(executable);
                        }
                    }
                }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException ||
                    error is SecurityException || error is ArgumentException) { }
            }
            return executables.Count == 1 ? executables.First() : null;
        }

        private static string[] Directories(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return Array.Empty<string>();
            try { return Directory.GetDirectories(path); }
            catch (IOException) { return Array.Empty<string>(); }
            catch (UnauthorizedAccessException) { return Array.Empty<string>(); }
        }

        internal static string FindExecutable(string folder, string key, string title)
        {
            if (!Directory.Exists(folder)) return null;
            try
            {
                var executables = Directory.GetFiles(folder, "*.exe");
                string gameKey = NameKey(key), titleKey = NameKey(title);
                var exact = executables.Where(path =>
                {
                    string name = NameKey(Path.GetFileNameWithoutExtension(path));
                    return name == gameKey || name == titleKey;
                }).ToArray();
                if (exact.Length == 1) return exact[0];
                var unity = executables.Where(path => Directory.Exists(Path.Combine(folder,
                    Path.GetFileNameWithoutExtension(path) + "_Data"))).ToArray();
                return unity.Length == 1 ? unity[0] : null;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        private static string Preloader(string directory) => Path.Combine(directory, "BepInEx", "core", "BepInEx.Preloader.dll");

        private static bool SupportsProfile(string directory) =>
            File.Exists(Preloader(directory)) && LoaderVersion(directory) != 0;

        private static int LoaderVersion(string directory)
        {
            string config = Path.Combine(directory, "doorstop_config.ini");
            try
            {
                if (!File.Exists(config) || new FileInfo(config).Length > 65536) return 0;
                foreach (string line in File.ReadLines(config))
                {
                    int equals = line.IndexOf('=');
                    if (equals < 0) continue;
                    string key = line.Substring(0, equals).Trim();
                    if (key.Equals("target_assembly", StringComparison.OrdinalIgnoreCase)) return 4;
                    if (key.Equals("targetAssembly", StringComparison.OrdinalIgnoreCase)) return 3;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return 0;
        }

        internal static int GameLoaderVersion(string executable)
        {
            if (!File.Exists(executable)) return 0;
            string folder = Path.GetDirectoryName(executable);
            return File.Exists(Path.Combine(folder, "winhttp.dll")) ? LoaderVersion(folder) : 0;
        }

        internal static bool ReadyForLoader(string profileDirectory, int version) =>
            version != 0 && !string.IsNullOrWhiteSpace(profileDirectory) && File.Exists(Preloader(profileDirectory)) &&
            LoaderVersion(profileDirectory) == version;

        internal static bool Ready(string profileDirectory, string executable) =>
            ReadyForLoader(profileDirectory, GameLoaderVersion(executable));

        internal static LaunchProfile CreateInstance(ThunderstoreProfile profile, string executable)
        {
            if (!File.Exists(executable)) throw new FileNotFoundException("The game executable could not be found.", executable);
            if (!SupportsProfile(profile.Directory)) throw new InvalidOperationException("This profile has no supported BepInEx installation.");
            string parameter = LoaderVersion(profile.Directory) == 4 ?
                "--doorstop-enabled true --doorstop-target-assembly" : "--doorstop-enable true --doorstop-target";
            // Use the manager's documented external-launch settings with its existing, local profile.
            // The manager remains responsible for preparing the game's installed mod loader.
            return new LaunchProfile { Name = profile.Name.Equals("Default", StringComparison.OrdinalIgnoreCase) ? "Default (Thunderstore)" : profile.Name,
                Executable = executable, ThunderstoreProfileDirectory = profile.Directory, ModProvider = "Thunderstore",
                Arguments = parameter + " \"" + Preloader(profile.Directory) + "\"" };
        }

        internal static void VerifyLaunch(LaunchProfile profile)
        {
            if (!Ready(profile.ThunderstoreProfileDirectory, profile.Executable))
                throw new ThunderstoreSetupRequiredException();
        }
    }
}
