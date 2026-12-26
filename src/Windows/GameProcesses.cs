using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace GameShelf
{
    internal static class GameProcesses
    {
        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, int id);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(IntPtr handle, out long created,
            out long exited, out long kernelTime, out long userTime);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(
            IntPtr handle, uint flags, StringBuilder path, ref int size);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int GetPackageFamilyName(
            IntPtr handle, ref uint size, StringBuilder family);
        [DllImport("kernel32.dll")] private static extern bool QueryUnbiasedInterruptTime(out long ticks);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int processId);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr window, int command);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool PostMessage(IntPtr window, uint message, IntPtr first, IntPtr second);

        public static long AwakeTicks()
        {
            long ticks;
            if (!QueryUnbiasedInterruptTime(out ticks)) throw new Win32Exception();
            return ticks;
        }

        internal static string ExecutablePath(int id)
        {
            IntPtr handle = OpenProcess(0x1000, false, id);
            if (handle == IntPtr.Zero) return null;
            try { return ReadPath(handle); }
            finally { CloseHandle(handle); }
        }

        private static string ReadPath(IntPtr handle)
        {
            var buffer = new StringBuilder(1024);
            int length = buffer.Capacity;
            return QueryFullProcessImageName(handle, 0, buffer, ref length) ? buffer.ToString() : null;
        }

        internal static string NormalizeTrackingPath(string value)
        {
            var path = Environment.ExpandEnvironmentVariables((value ?? "").Trim().Trim('"'));
            if (string.IsNullOrWhiteSpace(path)) return null;
            if (!Path.IsPathRooted(path) || !string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Choose a Windows executable (.exe) to track.");
            return Path.GetFullPath(path);
        }

        internal static IEnumerable<string> TrackingPaths(Game game)
        {
            if (game.Settings.TrackingExecutable != null && !IsManagedLauncher(game, game.Settings.TrackingExecutable))
                yield return game.Settings.TrackingExecutable;
            else
            {
                if (!string.IsNullOrWhiteSpace(game.Settings.Executable) && game.HasVanillaLaunch && !IsManagedLauncher(game, game.Settings.Executable))
                    yield return AppDiscovery.EpicTrackingExecutable(game.Settings.EpicUri, game.Settings.Executable);
                foreach (var profile in game.Settings.LaunchProfiles)
                    if (!IsManagedLauncher(game, profile.Executable) && !string.IsNullOrWhiteSpace(profile.Executable)) yield return profile.Executable;
            }
        }

        private static bool IsManagedLauncher(Game game, string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !game.HasManagedMinecraftProfiles) return false;
            string name = Path.GetFileNameWithoutExtension(path);
            return ModrinthProfiles.IsLauncherExecutable(path) ||
                string.Equals(name, "CurseForge", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "MinecraftLauncher", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "minecraft-launcher", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "minecraft", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsJavaRuntime(string path)
        {
            string name = Path.GetFileNameWithoutExtension(path);
            return string.Equals(name, "javaw", StringComparison.OrdinalIgnoreCase) || string.Equals(name, "java", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool MatchesTrackingOverride(Game game, RunningGame process) =>
            game.Settings.TrackingExecutable == null || IsManagedLauncher(game, game.Settings.TrackingExecutable) ||
            string.Equals(game.Settings.TrackingExecutable, process.Executable, StringComparison.OrdinalIgnoreCase);

        internal static bool IsRunning(string executable, int session)
        {
            const string trackingProbe = "tracking-probe";
            var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { executable, trackingProbe } };
            return Read(session, paths).Any(process => process.GameId == trackingProbe);
        }

        internal static string Identify(string name, string family, string path)
        {
            switch (name.ToLowerInvariant())
            {
                case "r5apex": case "r5apex_dx12": return "apex";
                case "beat saber": return "saber";
                case "client-win64-shipping":
                    return path.EndsWith(@"\Wuthering Waves Game\Client\Binaries\Win64\Client-Win64-Shipping.exe",
                        StringComparison.OrdinalIgnoreCase) ? "waves" : null;
                case "minecraft.windows":
                    if (family.Equals("Microsoft.MinecraftWindowsBeta_8wekyb3d8bbwe", StringComparison.OrdinalIgnoreCase)) return "preview";
                    if (family.Equals("Microsoft.MinecraftUWP_8wekyb3d8bbwe", StringComparison.OrdinalIgnoreCase)) return "bedrock";
                    if (family.Length != 0) return null;
                    if (path.EndsWith(@"\Minecraft Preview for Windows\Content\Minecraft.Windows.exe", StringComparison.OrdinalIgnoreCase) ||
                        path.IndexOf(@"\WindowsApps\Microsoft.MinecraftWindowsBeta_", StringComparison.OrdinalIgnoreCase) >= 0) return "preview";
                    if (path.EndsWith(@"\Minecraft for Windows\Content\Minecraft.Windows.exe", StringComparison.OrdinalIgnoreCase) ||
                        path.IndexOf(@"\WindowsApps\Microsoft.MinecraftUWP_", StringComparison.OrdinalIgnoreCase) >= 0) return "bedrock";
                    return null;
                default: return null;
            }
        }

        public static RunningGame[] Read(int session, IDictionary<string, string> custom = null, MinecraftProcesses.Target[] minecraft = null) =>
            Read(session, custom, minecraft, false, out _);

        internal static Dictionary<string, bool> ProcessNames(IDictionary<string, string> custom, bool trackJava,
            bool trackSteam, Dictionary<string, Game> library = null)
        {
            // Filter the process list by name before accessing session, path or window information.
            // A custom binding always needs a full path, even if its name matches a built-in game.
            var needsPathByName = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            if (library == null || library.ContainsKey("apex")) needsPathByName["r5apex"] = needsPathByName["r5apex_dx12"] = false;
            if (library == null || library.ContainsKey("saber")) needsPathByName["beat saber"] = false;
            if (library == null || library.ContainsKey("waves")) needsPathByName["client-win64-shipping"] = true;
            if (library == null || library.ContainsKey("bedrock") || library.ContainsKey("preview")) needsPathByName["minecraft.windows"] = true;
            if (trackJava) needsPathByName["java"] = needsPathByName["javaw"] = true;
            if (trackSteam) needsPathByName["steam"] = false;
            if (custom != null)
                foreach (string path in custom.Keys) needsPathByName[Path.GetFileNameWithoutExtension(path)] = true;
            return needsPathByName;
        }

        internal static RunningGame[] Read(int session, IDictionary<string, string> custom, MinecraftProcesses.Target[] minecraft,
            bool trackSteam, out string steamClient, Dictionary<string, bool> needsPathByName = null)
        {
            steamClient = null;
            bool trackJava = minecraft != null && minecraft.Length > 0;
            if (needsPathByName == null) needsPathByName = ProcessNames(custom, trackJava, trackSteam);
            if (needsPathByName.Count == 0) return Array.Empty<RunningGame>();
            var result = new List<RunningGame>();
            foreach (var process in Process.GetProcesses())
            using (process)
            {
                try
                {
                    string name = process.ProcessName;
                    if (!needsPathByName.TryGetValue(name, out bool needsPath) || process.SessionId != session) continue;
                    if (trackSteam && name.Equals("steam", StringComparison.OrdinalIgnoreCase))
                    {
                        try { steamClient = "steam/" + process.Id + "/" + process.StartTime.ToUniversalTime().Ticks; }
                        catch (InvalidOperationException) { }
                        catch (Win32Exception) { }
                        if (!needsPath) continue;
                    }
                    bool managedJava = trackJava && (name.Equals("java", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("javaw", StringComparison.OrdinalIgnoreCase));
                    bool minecraftWindows = name.Equals("minecraft.windows", StringComparison.OrdinalIgnoreCase);
                    IntPtr handle = OpenProcess(0x1000, false, process.Id); // PROCESS_QUERY_LIMITED_INFORMATION
                    long started = 0;
                    string path = "", family = "";
                    if (handle != IntPtr.Zero)
                    {
                        try
                        {
                            long created, exited, kernel, user;
                            if (GetProcessTimes(handle, out created, out exited, out kernel, out user))
                                started = DateTime.FromFileTimeUtc(created).Ticks;
                            if (needsPath)
                            {
                                path = ReadPath(handle) ?? "";
                                if (minecraftWindows)
                                {
                                    var buffer = new StringBuilder(1024);
                                    uint length = (uint)buffer.Capacity;
                                    if (GetPackageFamilyName(handle, ref length, buffer) == 0) family = buffer.ToString();
                                }
                            }
                        }
                        finally { CloseHandle(handle); }
                    }
                    string id = Identify(name, family, path);
                    if (id != null) result.Add(new RunningGame {
                        ProcessId = process.Id, GameId = id, Instance = process.Id + "/" + started, StartedUtcTicks = started, Executable = path });
                    string customId = null;
                    if (custom != null) custom.TryGetValue(path, out customId);
                    var modded = managedJava ? MinecraftProcesses.Match(process, path, started, customId, minecraft) : null;
                    if (modded != null) result.Add(modded);
                    if (customId != null && modded?.GameId != customId) result.Add(new RunningGame {
                        ProcessId = process.Id, GameId = customId, Instance = process.Id + "/" + started, StartedUtcTicks = started, Executable = path,
                        HasGameWindow = IsJavaRuntime(path) ? (bool?)(process.MainWindowHandle != IntPtr.Zero) : null });
                }
                catch (InvalidOperationException) { /* The process ended during the snapshot. */ }
                catch (Win32Exception) { /* The process is no longer accessible. */ }
            }
            return result.ToArray();
        }

        internal static IntPtr FindRunningWindow(Game game, int session)
        {
            var paths = TrackingPaths(game).Distinct(StringComparer.OrdinalIgnoreCase)
                .ToDictionary(path => path, path => game.Id, StringComparer.OrdinalIgnoreCase);
            var known = Read(session, paths, MinecraftProcesses.Capture(new[] { game })).Where(item => item.GameId == game.Id &&
                item.HasGameWindow != false && MatchesTrackingOverride(game, item))
                .ToLookup(item => item.ProcessId, item => item.StartedUtcTicks);
            string directory = game.Settings.TrackingExecutable != null || game.SteamId == 0 ? null :
                SteamLibrary.FindInstalled(game.SteamId)?.Directory;
            return FindMatchingWindow(session, known, directory);
        }

        private static IntPtr FindMatchingWindow(int session, ILookup<int, long> known, string directory)
        {
            if (known.Count == 0 && directory == null) return IntPtr.Zero;
            if (directory != null)
                directory = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    + Path.DirectorySeparatorChar;

            IntPtr steamWindow = IntPtr.Zero;
            var processes = Process.GetProcesses();
            try
            {
                foreach (var process in processes)
                {
                    try
                    {
                        bool candidate = known.Contains(process.Id);
                        if (!candidate && (directory == null || steamWindow != IntPtr.Zero)) continue;
                        if (process.SessionId != session || process.MainWindowHandle == IntPtr.Zero) continue;
                        if (candidate &&
                            known[process.Id].Contains(process.StartTime.ToUniversalTime().Ticks))
                            return process.MainWindowHandle;
                        if (directory != null && steamWindow == IntPtr.Zero &&
                            ExecutablePath(process.Id)?.StartsWith(directory, StringComparison.OrdinalIgnoreCase) == true)
                            steamWindow = process.MainWindowHandle;
                    }
                    catch (InvalidOperationException) { }
                    catch (Win32Exception) { }
                }
            }
            finally { foreach (var process in processes) process.Dispose(); }
            return steamWindow;
        }

        internal static bool BringForward(IntPtr window)
        {
            if (window == IntPtr.Zero) return false;
            if (IsIconic(window)) ShowWindowAsync(window, 9);
            return SetForegroundWindow(window);
        }

        internal static void MinimizeLauncherOnActivation(string executable)
        {
            // A running single-instance manager can activate its existing window even when started minimized.
            // Only react briefly to that manager's foreground activation, and never touch the game window.
            if (!File.Exists(executable)) return;
            Task.Run(async () =>
            {
                var timer = Stopwatch.StartNew();
                while (timer.ElapsedMilliseconds < 8000)
                {
                    IntPtr foreground = GetForegroundWindow();
                    if (foreground != IntPtr.Zero && GetWindowThreadProcessId(foreground, out int pid) != 0 &&
                        string.Equals(ExecutablePath(pid), executable, StringComparison.OrdinalIgnoreCase))
                    {
                        if (!IsIconic(foreground)) ShowWindowAsync(foreground, 6); // SW_MINIMIZE
                        return;
                    }
                    await Task.Delay(200).ConfigureAwait(false);
                }
            });
        }

        internal static bool RequestClose(Game game, int session)
        {
            IntPtr target = FindRunningWindow(game, session);
            if (target == IntPtr.Zero) return false;
            if (!PostMessage(target, 0x0010, IntPtr.Zero, IntPtr.Zero)) // WM_CLOSE
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return true;
        }
    }
}
