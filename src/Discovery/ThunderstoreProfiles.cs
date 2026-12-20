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
            var steam = installed.ToArray();
            var epicApps = epic.ToArray();
            var roots = new[] { preferred, DefaultDirectory,
                Path.Combine(local, "Thunderstore Mod Manager", "DataFolder"),
                Path.Combine(roaming, "r2modmanPlus-local"), Path.Combine(local, "r2modmanPlus-local") }
                .Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase);
            return roots.SelectMany(root => Scan(root, steam, epicApps)).GroupBy(game => NameKey(game.Key))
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
        {
            var steam = installed.ToArray();
            var result = new List<ThunderstoreGame>();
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
                var matches = steam.Where(title => NameKey(title.Name) == NameKey(key) ||
                    NameKey(Path.GetFileName(title.Directory)) == NameKey(key)).ToArray();
                if (matches.Length == 0)
                    matches = steam.Where(title => ContainsGameExecutable(title.Directory, key)).ToArray();
                if (matches.Length == 0)
                {
                    var ids = profiles.Select(profile => ProfileSteamId(profile.Directory)).Where(id => id != 0).Distinct().ToArray();
                    if (ids.Length == 1) matches = steam.Where(title => title.AppId == ids[0]).ToArray();
                }
                var titleMatch = matches.Length == 1 ? matches[0] : null;
                var epicMatches = epic.Where(app => NameKey(app.Name) == NameKey(key) ||
                    NameKey(Path.GetFileNameWithoutExtension(app.Executable)) == NameKey(key)).ToArray();
                var epicMatch = titleMatch == null && epicMatches.Length == 1 ? epicMatches[0] : null;
                string executable = FindExecutable(titleMatch?.Directory, key, titleMatch?.Name) ?? epicMatch?.Executable;
                if (executable == null && titleMatch == null && epicMatch == null)
                    executable = FindRegisteredExecutable(key);
                result.Add(new ThunderstoreGame { Key = key, Name = titleMatch?.Name ?? epicMatch?.Name ?? key, Steam = titleMatch,
                    Epic = epicMatch, Executable = executable,
                    Profiles = profiles });
            }
            return result.OrderBy(game => game.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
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

        private static bool ContainsGameExecutable(string directory, string key)
        {
            if (!Directory.Exists(directory)) return false;
            try { return Directory.GetFiles(directory, "*.exe").Any(file => NameKey(Path.GetFileNameWithoutExtension(file)) == NameKey(key)); }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        private static string FindRegisteredExecutable(string key)
        {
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
                            if (NameKey(title) != NameKey(key) && NameKey(Path.GetFileName(path.TrimEnd('\\'))) != NameKey(key)) continue;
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
                var exact = executables.Where(path => NameKey(Path.GetFileNameWithoutExtension(path)) == NameKey(key) ||
                    NameKey(Path.GetFileNameWithoutExtension(path)) == NameKey(title)).ToArray();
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

        internal static bool Ready(string profileDirectory, string executable)
        {
            if (string.IsNullOrWhiteSpace(profileDirectory) || !File.Exists(executable) || !SupportsProfile(profileDirectory))
                return false;
            string folder = Path.GetDirectoryName(executable);
            return File.Exists(Path.Combine(folder, "winhttp.dll")) &&
                LoaderVersion(folder) == LoaderVersion(profileDirectory);
        }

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
