using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace GameShelf
{
    // Imported Minecraft profiles can share or replace their Java runtimes. A game window
    // in a provider's runtime directory is a stronger signal than a previously saved javaw.exe.
    internal static class MinecraftProcesses
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr window, StringBuilder name, int length);

        internal sealed class Target
        {
            internal string Id;
            internal string[] RuntimeRoots;
            internal (string Name, string Key)[] Profiles;

            internal bool OwnsRuntime(string executable) => RuntimeRoots.Any(root =>
                executable.StartsWith(root, StringComparison.OrdinalIgnoreCase));

            internal string ProfileForTitle(string title)
            {
                var matches = Profiles.Where(profile => title.Contains(profile.Key))
                    .OrderByDescending(profile => profile.Key.Length).ToArray();
                if (matches.Length == 0 || (matches.Length > 1 && matches[0].Key.Length == matches[1].Key.Length)) return null;
                return matches[0].Name;
            }
        }

        internal static Target[] Capture(IEnumerable<Game> games) => games.Where(game => game.HasManagedMinecraftProfiles)
            .Select(game => new Target { Id = game.Id, RuntimeRoots = RuntimeRoots(game).ToArray(),
                Profiles = game.Settings.LaunchProfiles.Where(profile => profile.CurseForgeProfileDirectory != null || profile.ModrinthProfileDirectory != null)
                    .Select(profile => (profile.Name, Key: ThunderstoreProfiles.NameKey(profile.Name)))
                    .Where(profile => profile.Key.Length >= 4 && profile.Key != "DEFAULT").ToArray() }).ToArray();

        private static IEnumerable<string> RuntimeRoots(Game game)
        {
            var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Add(string folder)
            {
                if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathRooted(folder)) return;
                try { roots.Add(Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar); }
                catch (ArgumentException) { }
                catch (NotSupportedException) { }
            }

            string launcherFolder = string.IsNullOrWhiteSpace(game.Settings.Executable) ? null : Path.GetDirectoryName(game.Settings.Executable);
            if (!string.IsNullOrWhiteSpace(launcherFolder) &&
                Path.GetFileName(launcherFolder).Equals("Install", StringComparison.OrdinalIgnoreCase))
                Add(Path.Combine(launcherFolder, "java"));

            foreach (var profile in game.Settings.LaunchProfiles)
            {
                if (!string.IsNullOrWhiteSpace(profile.CurseForgeProfileDirectory))
                {
                    string instances = Path.GetDirectoryName(profile.CurseForgeProfileDirectory);
                    if (!string.IsNullOrWhiteSpace(instances) && Path.GetFileName(instances).Equals("Instances", StringComparison.OrdinalIgnoreCase))
                        Add(Path.Combine(Path.GetDirectoryName(instances), "Install", "java"));
                    Add(Path.Combine(CurseForgeProfiles.DefaultFolder, "Install", "java"));
                }
                if (!string.IsNullOrWhiteSpace(profile.ModrinthProfileDirectory))
                {
                    Add(Path.Combine(ModrinthProfiles.DefaultFolder, "meta", "java_versions"));
                    string profiles = Path.GetDirectoryName(profile.ModrinthProfileDirectory);
                    if (!string.IsNullOrWhiteSpace(profiles) && Path.GetFileName(profiles).Equals("profiles", StringComparison.OrdinalIgnoreCase))
                        Add(Path.Combine(Path.GetDirectoryName(profiles), "meta", "java_versions"));
                }
            }
            return roots;
        }

        internal static RunningGame Match(Process process, string executable, long started, string exactOwner, Target[] targets)
        {
            if (targets == null || targets.Length == 0 || !GameProcesses.IsJavaRuntime(executable)) return null;
            IntPtr window = process.MainWindowHandle;
            string title = window == IntPtr.Zero ? "" : ThunderstoreProfiles.NameKey(process.MainWindowTitle);
            var className = new StringBuilder(128);
            if (window != IntPtr.Zero) GetClassName(window, className, className.Capacity);
            string windowClass = className.ToString();
            bool renderingWindow = windowClass.StartsWith("GLFW", StringComparison.OrdinalIgnoreCase) ||
                windowClass.StartsWith("LWJGL", StringComparison.OrdinalIgnoreCase);
            bool minecraftTitle = title.StartsWith("MINECRAFT", StringComparison.Ordinal) && !title.StartsWith("MINECRAFTLAUNCHER", StringComparison.Ordinal);
            var candidates = targets.Where(target => target.OwnsRuntime(executable) || target.Id == exactOwner ||
                (renderingWindow && (minecraftTitle || target.ProfileForTitle(title) != null))).ToArray();
            if (candidates.Length == 0) return null;
            var named = candidates.Where(target => target.ProfileForTitle(title) != null).ToArray();
            var match = named.Length == 1 ? named[0] : candidates.FirstOrDefault(target => target.Id == exactOwner) ??
                (candidates.Length == 1 ? candidates[0] : null);
            if (match == null) return null;
            string profile = match.ProfileForTitle(title);
            bool hasGameWindow = window != IntPtr.Zero && (renderingWindow || minecraftTitle || profile != null);
            return new RunningGame { ProcessId = process.Id, GameId = match.Id, Instance = process.Id + "/" + started,
                StartedUtcTicks = started, Executable = executable, Profile = profile, HasGameWindow = hasGameWindow };
        }
    }
}
