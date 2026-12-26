using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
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

            internal bool OwnsRuntime(string executable)
            {
                foreach (string root in RuntimeRoots)
                    if (executable.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return true;
                return false;
            }

            internal string ProfileForTitle(string title)
            {
                string name = null;
                int longest = 0;
                foreach (var profile in Profiles)
                {
                    if (profile.Key.Length < longest || !title.Contains(profile.Key)) continue;
                    name = profile.Key.Length == longest ? null : profile.Name;
                    longest = profile.Key.Length;
                }
                return name;
            }
        }

        // The catalog replaces settings on edit. Never retain a removed game or cache live process data.
        private static readonly ConditionalWeakTable<GameSettings, Target> targetsBySettings =
            new ConditionalWeakTable<GameSettings, Target>();

        internal static Target[] Capture(IEnumerable<Game> games)
        {
            List<Target> captured = null;
            foreach (var game in games)
            {
                if (!game.HasManagedMinecraftProfiles) continue;
                if (captured == null) captured = new List<Target>();
                captured.Add(targetsBySettings.GetValue(game.Settings, CreateTarget));
            }
            return captured?.ToArray() ?? Array.Empty<Target>();
        }

        private static Target CreateTarget(GameSettings settings) => new Target {
            Id = settings.Id, RuntimeRoots = RuntimeRoots(settings).ToArray(),
            Profiles = settings.LaunchProfiles.Where(profile => profile.CurseForgeProfileDirectory != null || profile.ModrinthProfileDirectory != null)
                .Select(profile => (profile.Name, Key: ThunderstoreProfiles.NameKey(profile.Name)))
                .Where(profile => profile.Key.Length >= 4 && profile.Key != "DEFAULT").ToArray()
        };

        private static IEnumerable<string> RuntimeRoots(GameSettings settings)
        {
            var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Add(string folder)
            {
                if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathRooted(folder)) return;
                try { roots.Add(Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar); }
                catch (ArgumentException) { }
                catch (NotSupportedException) { }
            }

            string launcherFolder = string.IsNullOrWhiteSpace(settings.Executable) ? null : Path.GetDirectoryName(settings.Executable);
            if (!string.IsNullOrWhiteSpace(launcherFolder) &&
                Path.GetFileName(launcherFolder).Equals("Install", StringComparison.OrdinalIgnoreCase))
                Add(Path.Combine(launcherFolder, "java"));

            foreach (var profile in settings.LaunchProfiles)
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
            Target candidate = null, named = null, owner = null;
            int candidates = 0, namedCount = 0;
            foreach (var target in targets)
            {
                bool hasProfile = title.Length > 0 && target.ProfileForTitle(title) != null;
                if (!target.OwnsRuntime(executable) && target.Id != exactOwner && !(renderingWindow && (minecraftTitle || hasProfile))) continue;
                candidate = target;
                candidates++;
                if (hasProfile) { named = target; namedCount++; }
                if (target.Id == exactOwner) owner = target;
            }
            var match = namedCount == 1 ? named : owner ?? (candidates == 1 ? candidate : null);
            if (match == null) return null;
            string profile = match.ProfileForTitle(title);
            bool hasGameWindow = window != IntPtr.Zero && (renderingWindow || minecraftTitle || profile != null);
            return new RunningGame { ProcessId = process.Id, GameId = match.Id, Instance = process.Id + "/" + started,
                StartedUtcTicks = started, Executable = executable, Profile = profile, HasGameWindow = hasGameWindow };
        }
    }
}
