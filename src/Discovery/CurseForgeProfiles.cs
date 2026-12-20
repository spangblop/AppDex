using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;

namespace GameShelf
{
    internal static class CurseForgeProfiles
    {
        [DataContract]
        private sealed class Metadata
        {
            [DataMember(Name = "name")] public string Name { get; set; }
            [DataMember(Name = "gameVersion")] public string Version { get; set; }
            [DataMember(Name = "profileImagePath")] public string Icon { get; set; }
            [DataMember(Name = "installedModpack")] public ModpackInfo Modpack { get; set; }
            [DataMember(Name = "guid")] public string InstanceId { get; set; }
            [DataMember(Name = "gameTypeID")] public int GameId { get; set; }
            [DataMember(Name = "isValid")] public bool? Valid { get; set; }
        }

        [DataContract]
        private sealed class ModpackInfo
        {
            [DataMember(Name = "thumbnailUrl")] public string ThumbnailUrl { get; set; }
        }

        internal static bool IsCoverUrl(string value) =>
            Uri.TryCreate(value, UriKind.Absolute, out Uri uri) && uri.Scheme == Uri.UriSchemeHttps &&
            (uri.Host.Equals("media.forgecdn.net", StringComparison.OrdinalIgnoreCase) ||
             uri.Host.Equals("mediafilez.forgecdn.net", StringComparison.OrdinalIgnoreCase));

        private static string CoverArtwork(Metadata metadata) =>
            File.Exists(metadata?.Icon) ? metadata.Icon :
            IsCoverUrl(metadata?.Modpack?.ThumbnailUrl) ? metadata.Modpack.ThumbnailUrl : null;

        internal static string InstanceArtwork(LaunchProfile profile)
        {
            string current = profile?.ModpackArtworkPath;
            if (profile?.CurseForgeProfileDirectory == null || File.Exists(current) || IsCoverUrl(current)) return current;
            try { return CoverArtwork(ReadMetadata(profile.CurseForgeProfileDirectory)); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is SerializationException) { return null; }
        }

        internal static string DefaultFolder => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "curseforge", "minecraft");

        internal static MinecraftModProfile[] Scan(string customFolder)
        {
            var roots = new[] { customFolder, DefaultFolder,
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Curse", "Minecraft") }
                .Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase);
            var profiles = new List<MinecraftModProfile>();
            var shortcuts = new Lazy<List<string[]>>(DesktopShortcuts);
            string providerLauncher = ModrinthProfiles.RegisteredLauncher("curseforge");
            foreach (string root in roots)
            {
                string instances = Path.Combine(root, "Instances");
                if (!Directory.Exists(instances)) continue;
                foreach (string directory in Directory.GetDirectories(instances))
                {
                    try
                    {
                        Metadata info = ReadMetadata(directory);
                        if (info == null) continue;
                        string name = string.IsNullOrWhiteSpace(info.Name) ? Path.GetFileName(directory) : info.Name;
                        string install = Path.Combine(root, "Install");
                        string direct = providerLauncher == null ? null : DirectLaunchUri(info);
                        string vanilla = Path.Combine(install, "minecraft.exe");
                        profiles.Add(new MinecraftModProfile { Provider = "CurseForge", Name = name,
                            Version = info.Version, Directory = directory, Launcher = File.Exists(vanilla) ? vanilla : providerLauncher,
                            Java = FindJava(install, info.Version), DirectUri = direct, Shortcut = FindShortcut(directory, name, shortcuts.Value),
                            Icon = CoverArtwork(info),
                            ModCount = ModrinthProfiles.CountMods(directory), Installed = info.Valid != false });
                    }
                    catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is SerializationException) { }
                }
            }
            return profiles.GroupBy(profile => profile.Directory, StringComparer.OrdinalIgnoreCase).Select(group => group.First())
                .OrderBy(profile => profile.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        }

        private static Metadata ReadMetadata(string directory)
        {
            string file = Path.Combine(directory, "minecraftinstance.json");
            if (!File.Exists(file) || new FileInfo(file).Length > 32 * 1024 * 1024) return null;
            using (var input = File.OpenRead(file))
                return (Metadata)new DataContractJsonSerializer(typeof(Metadata),
                    new DataContractJsonSerializerSettings { MaxItemsInObjectGraph = 1000000 }).ReadObject(input);
        }

        private static string DirectLaunchUri(Metadata metadata)
        {
            // This is the launch-game link created by CurseForge's own desktop shortcut feature.
            if (metadata?.Valid == false || metadata?.GameId != 432 || !Guid.TryParse(metadata.InstanceId, out Guid id)) return null;
            return "curseforge://launch-game?instanceId=" + id.ToString("D") + "&gameId=432";
        }

        private static string FindJava(string install, string version)
        {
            int major = ModrinthProfiles.JavaMajor(version);
            string path = Path.Combine(install, "java", "Jre_" + major, "bin", "javaw.exe");
            return File.Exists(path) ? path : null;
        }

        private static List<string[]> DesktopShortcuts()
        {
            var shortcuts = new List<string[]>();
            foreach (var desktop in new[] {
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory) }.Distinct())
            {
                if (!Directory.Exists(desktop)) continue;
                try { shortcuts.Add(Directory.GetFiles(desktop).Where(IsShortcut).ToArray()); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return shortcuts;
        }

        private static string FindShortcut(string directory, string name, List<string[]> shortcuts = null)
        {
            var names = new[] { ThunderstoreProfiles.NameKey(name), ThunderstoreProfiles.NameKey(Path.GetFileName(directory)) };
            foreach (var files in shortcuts ?? DesktopShortcuts())
            {
                var matches = files.Where(file =>
                {
                    string key = ThunderstoreProfiles.NameKey(Path.GetFileNameWithoutExtension(file));
                    return names.Any(value => value.Length > 0 && (key == value ||
                        key == "CURSEFORGE" + value || key == value + "CURSEFORGE")) && IsProviderShortcut(file);
                }).Take(2).ToArray();
                if (matches.Length == 1) return matches[0];
            }
            return null;
        }

        internal static bool IsShortcut(string file) => File.Exists(file) &&
            (Path.GetExtension(file).Equals(".lnk", StringComparison.OrdinalIgnoreCase) ||
            Path.GetExtension(file).Equals(".url", StringComparison.OrdinalIgnoreCase));

        internal static bool IsProviderShortcut(string file)
        {
            if (!IsShortcut(file)) return false;
            try
            {
                if (Path.GetExtension(file).Equals(".url", StringComparison.OrdinalIgnoreCase))
                {
                    if (new FileInfo(file).Length > 65536) return false;
                    string url = File.ReadLines(file).FirstOrDefault(line => line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase));
                    return url != null && IsProviderTarget(url.Substring(4), "");
                }
                object shell = null, shortcut = null;
                try
                {
                    shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                    shortcut = shell.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { file });
                    string target = shortcut.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, shortcut, null) as string;
                    string args = shortcut.GetType().InvokeMember("Arguments", BindingFlags.GetProperty, null, shortcut, null) as string;
                    return IsProviderTarget(target, args);
                }
                finally
                {
                    if (shortcut != null && Marshal.IsComObject(shortcut)) Marshal.ReleaseComObject(shortcut);
                    if (shell != null && Marshal.IsComObject(shell)) Marshal.ReleaseComObject(shell);
                }
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is COMException || error is TargetInvocationException || error is ArgumentException) { return false; }
        }

        private static bool IsProviderTarget(string target, string args)
        {
            if (string.IsNullOrWhiteSpace(target)) return false;
            if (target.StartsWith("curseforge://", StringComparison.OrdinalIgnoreCase)) return true;
            string name = Path.GetFileName(target);
            if (name.Equals("CurseForge.exe", StringComparison.OrdinalIgnoreCase)) return true;
            return (name.Equals("OverwolfLauncher.exe", StringComparison.OrdinalIgnoreCase) || target.StartsWith("overwolf://", StringComparison.OrdinalIgnoreCase)) &&
                (target + " " + args).IndexOf("cchhcaiapeikjbdbpfplgmpobbcdkdaphclbmkbj", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        internal static ProcessStartInfo StartInfo(LaunchProfile profile)
        {
            if (!Directory.Exists(profile.CurseForgeProfileDirectory))
                throw new ModdedSetupException("This CurseForge modpack folder is missing. Rescan your library and add the modpack again.");
            string shortcut = IsShortcut(profile.CurseForgeShortcut) ? profile.CurseForgeShortcut :
                FindShortcut(profile.CurseForgeProfileDirectory, profile.Name);
            if (shortcut != null)
                return new ProcessStartInfo(shortcut) { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Minimized };
            string direct = TryDirectLaunch(profile.CurseForgeProfileDirectory);
            if (direct != null)
                return new ProcessStartInfo(direct) { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Minimized };
            throw new ModdedSetupException("Install or update CurseForge, enable Use CurseForge launcher in Minecraft settings and sign in. Rescan the modpack if needed.");
        }

        private delegate bool WindowVisitor(IntPtr window, IntPtr state);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(WindowVisitor visitor, IntPtr state);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr window);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr window);

        [DllImport("user32.dll")]
        private static extern bool ShowWindowAsync(IntPtr window, int command);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr window, StringBuilder title, int capacity);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out int processId);

        // Overwolf hosts several top-level windows. Its MainWindowHandle often points to another app.
        private static DateTime? ManagerWindowStart(bool includeHidden = false, bool minimize = false)
        {
            DateTime? start = null;
            var title = new StringBuilder(128);
            EnumWindows((window, state) =>
            {
                if ((!includeHidden && !IsWindowVisible(window)) || GetWindowText(window, title, title.Capacity) == 0 ||
                    GetWindowThreadProcessId(window, out int pid) == 0) return true;
                string nameOfWindow = title.ToString();
                bool dashboard = minimize && nameOfWindow.Equals("Game Dashboard", StringComparison.OrdinalIgnoreCase);
                if (!nameOfWindow.StartsWith("CurseForge", StringComparison.OrdinalIgnoreCase) && !dashboard) return true;
                try
                {
                    using (var process = Process.GetProcessById(pid))
                    {
                        string name = process.ProcessName;
                        if (!name.Equals("CurseForge", StringComparison.OrdinalIgnoreCase) &&
                            !name.Equals("OverwolfBrowser", StringComparison.OrdinalIgnoreCase) &&
                            !name.Equals("Overwolf", StringComparison.OrdinalIgnoreCase)) return true;
                        start = process.StartTime.ToUniversalTime();
                        if (!minimize) return false;
                        if (IsWindowVisible(window) && !IsIconic(window)) ShowWindowAsync(window, 6);
                        return true;
                    }
                }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
                return true;
            }, IntPtr.Zero);
            return start;
        }

        internal static void MinimizeAfterLaunch(CancellationToken cancellation, Func<bool> isOpening = null)
        {
            System.Threading.Tasks.Task.Run(async () =>
            {
                var watch = Stopwatch.StartNew();
                TimeSpan lastOpening = TimeSpan.Zero;
                // The dashboard can appear well after the deep link, while Java is loading.
                while (!cancellation.IsCancellationRequested && watch.Elapsed < TimeSpan.FromMinutes(5))
                {
                    if (isOpening?.Invoke() == true) lastOpening = watch.Elapsed;
                    if (watch.Elapsed - lastOpening >= TimeSpan.FromSeconds(8)) break;
                    ManagerWindowStart(minimize: true);
                    await System.Threading.Tasks.Task.Delay(150).ConfigureAwait(false);
                }
            });
        }

        // Overwolf can receive a profile link before its mods agent has loaded the installed library.
        // Start the manager first, then dispatch the profile link exactly once.
        internal static void PrepareLauncher(string launcher, CancellationToken cancellation, Action<LaunchStage> report)
        {
            cancellation.ThrowIfCancellationRequested();
            if (launcher == null || !File.Exists(launcher)) return;
            bool overwolf = launcher.IndexOf("Overwolf", StringComparison.OrdinalIgnoreCase) >= 0;
            string logDirectory = overwolf ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Overwolf", "Log", "Apps", "CurseForge") : null;
            string agentDirectory = overwolf ? Path.Combine(logDirectory, "CurseClient") :
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CurseForge", "agent", "logs", "CurseClient");
            string log = overwolf ? Path.Combine(logDirectory, "background.html.log") : null;
            DateTime? visibleStart = ManagerWindowStart();
            DateTime? managerStart = visibleStart ?? ManagerWindowStart(includeHidden: true);
            DateTime started = managerStart ?? DateTime.UtcNow;
            if (managerStart.HasValue && LauncherAlreadyReady(log, agentDirectory, started)) return;
            if (!visibleStart.HasValue)
            {
                cancellation.ThrowIfCancellationRequested();
                report?.Invoke(LaunchStage.StartingLauncher);
                // The Overwolf package executable is a launcher wrapper. Use its registered
                // app-launch argument so this first step actually starts CurseForge by itself.
                string arguments = overwolf ? "-launchapp cchhcaiapeikjbdbpfplgmpobbcdkdaphclbmkbj" : "";
                using (Process.Start(new ProcessStartInfo(launcher, arguments) { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Minimized })) { }
                MinimizeAfterLaunch(cancellation);
            }
            report?.Invoke(LaunchStage.WaitingForLauncher);
            var wait = Stopwatch.StartNew();
            // The timeout is only an error boundary. It never grants permission to launch.
            while (wait.Elapsed < TimeSpan.FromMinutes(4))
            {
                cancellation.ThrowIfCancellationRequested();
                ManagerWindowStart(minimize: true);
                if (LauncherAlreadyReady(log, agentDirectory, started)) return;
                if (cancellation.WaitHandle.WaitOne(500)) cancellation.ThrowIfCancellationRequested();
            }
            throw new ModdedSetupException("AppDex couldn't confirm that CurseForge finished initializing its modpack library. Open My Modpacks and try again.");
        }

        internal static bool LauncherAlreadyReady(string file, string agentDirectory, DateTime started)
        {
            bool? connected = FrontendReady(file, started);
            if (connected.HasValue) return connected.Value;
            // The agent also logs when the frontend actually requests the Minecraft library.
            // This supports standalone CurseForge and sessions whose frontend log has rotated.
            return AgentLibraryRequested(agentDirectory, started);
        }

        private static bool? FrontendReady(string file, DateTime started)
        {
            if (file == null) return null;
            try
            {
                // Read the current log first. An explicit failure or a subsequent startup
                // must override a successful initialization in an older rotated file.
                var archived = Directory.EnumerateFiles(Path.GetDirectoryName(file), "background.html.*.log")
                    .Select(path => new FileInfo(path))
                    .Where(info => info.LastWriteTimeUtc >= started)
                    .OrderByDescending(info => info.LastWriteTimeUtc)
                    .Select(info => info.FullName);
                foreach (string path in new[] { file }.Concat(archived))
                {
                    if (!File.Exists(path) || File.GetLastWriteTimeUtc(path) < started) continue;
                    bool? state = null;
                    using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var reader = new StreamReader(input, Encoding.UTF8))
                    {
                        string line;
                        while ((line = reader.ReadLine()) != null)
                        {
                            bool ready = line.Contains("Mods agent was initialized successfully");
                            bool reset = line.Contains("Failed to connect to mods agent") ||
                                line.Contains("[BackgroundController] App version:");
                            if ((!ready && !reset) || line.Length < 23 ||
                                !DateTime.TryParseExact(line.Substring(0, 23), "yyyy-MM-dd HH:mm:ss,fff",
                                    CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal | DateTimeStyles.AdjustToUniversal,
                                    out DateTime observed) || observed < started.AddSeconds(-1)) continue;
                            state = ready && !reset;
                        }
                    }
                    if (state.HasValue) return state;
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            return null;
        }

        private static bool AgentLibraryRequested(string directory, DateTime started)
        {
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory)) return false;
            try
            {
                // Each agent session writes a timestamped JSON log. Use the newest session,
                // so a request made by an earlier agent cannot authorize a new launch.
                var log = Directory.EnumerateFiles(directory, "*.json")
                    .Select(path => new FileInfo(path))
                    .OrderByDescending(info => info.Name, StringComparer.Ordinal)
                    .FirstOrDefault();
                if (log == null || log.LastWriteTimeUtc < started) return false;
                using (var input = new FileStream(log.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(input, Encoding.UTF8))
                {
                    DateTime observed = DateTime.MinValue;
                    string line;
                    bool requested = false;
                    while ((line = reader.ReadLine()) != null)
                    {
                        string text = line.TrimStart();
                        if (text.StartsWith("\"timestamp\"", StringComparison.Ordinal))
                        {
                            int first = text.IndexOf('"', text.IndexOf(':') + 1);
                            int last = first < 0 ? -1 : text.IndexOf('"', first + 1);
                            observed = DateTime.MinValue;
                            if (last > first)
                                DateTime.TryParse(text.Substring(first + 1, last - first - 1),
                                    CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out observed);
                        }
                        else if (text.StartsWith("\"message\"", StringComparison.Ordinal) && observed >= started.AddSeconds(-1))
                        {
                            if (text.Contains("Initializing Curse Mods Agent")) requested = false;
                            else if (text.Contains("\"Getting modpacks for game 432\"")) requested = true;
                        }
                    }
                    return requested;
                }
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        internal static string TryDirectLaunch(string directory)
        {
            try
            {
                return ModrinthProfiles.RegisteredLauncher("curseforge") == null ? null : DirectLaunchUri(ReadMetadata(directory));
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is SerializationException) { return null; }
        }
    }
}
