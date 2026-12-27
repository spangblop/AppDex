using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace GameShelf
{
    internal enum LaunchStage { CheckingFiles, StartingLauncher, WaitingForLauncher, SendingRequest, WaitingForGame }

    internal sealed class Game : INotifyPropertyChanged
    {
        public string Id { get; private set; }
        public string Name { get { return Settings.Name; } }
        public string Platform { get; private set; }
        public string Target { get { return Settings.WebUrl ?? (Custom ? Settings.Executable : defaultTarget); } }
        public string Source { get { return IsWebsite ? "Web" : SteamId != 0 ? "Steam" : Settings.EpicUri != null ? "Epic Games" : "Windows"; } }
        public bool IsWebsite => Settings.WebUrl != null;
        public string SourceStatus { get { return IsOpening ? (openingProvider ?? Source) + (WaitingForMinecraft ? " · Loading" : " · Opening") : Playing ? Source + " · Playing" :
            IsInstalled == false ? "Not installed" : Source; } }
        public uint SteamId { get; }
        public bool Custom { get; private set; }
        public GameSettings Settings { get; private set; }
        public ImageSource DefaultArtwork => (loadPicture == null ? CachedArtwork : null) ?? LoadDefaultArtwork(760);
        public ImageSource Artwork
        {
            get
            {
                var image = CachedArtwork;
                if (image != null) return image;
                if (RequestArtwork != null)
                {
                    RequestArtwork(this);
                    return null;
                }
                // Standalone panels can also be used without a library window.
                image = loadPicture?.Invoke(1280) ?? DefaultArtwork;
                artwork = new WeakReference<ImageSource>(image);
                return image;
            }
        }
        public ArtworkPlacement? ArtworkPlacement => Settings.ArtworkPlacement;
        internal bool HasArtwork => CachedArtwork != null;
        internal bool NeedsSteamArtwork => SteamId != 0 && Settings.Picture == null && fallbackArtwork.IsValueCreated &&
            ReferenceEquals(CachedArtwork, fallbackArtwork.Value);
        public long Launches { get; private set; }
        public long PlayTicks { get; private set; }
        public string PlaytimeText => FormatPlaytime(PlayTicks);
        public string LastPlayedText { get; private set; } = "—";
        public string LastPlayedTime { get; private set; } = "";
        internal long LastPlayedTicks => lastPlayedTicks;
        public bool Playing { get; private set; }
        public bool Launching { get; private set; }
        private bool managedRuntimeLoading;
        private bool suppressManagedRuntimeLoading;
        private string openingProvider;
        private string openingInstance;
        private LaunchStage? openingStage;
        public bool IsOpening => Launching || managedRuntimeLoading;
        private bool WaitingForMinecraft => managedRuntimeLoading && (!openingStage.HasValue || openingStage == LaunchStage.WaitingForGame);
        public string OpeningStatus
        {
            get
            {
                if (WaitingForMinecraft) return "Loading Minecraft…";
                switch (openingStage)
                {
                    case LaunchStage.CheckingFiles: return "Checking instance…";
                    case LaunchStage.StartingLauncher: return "Starting " + (openingProvider ?? "launcher") + "…";
                    case LaunchStage.WaitingForLauncher: return "Waiting for " + (openingProvider ?? "launcher") + "…";
                    case LaunchStage.SendingRequest: return "Sending launch request…";
                    case LaunchStage.WaitingForGame: return "Waiting for the game…";
                    default: return openingProvider == null ? "Opening…" : "Opening via " + openingProvider + "…";
                }
            }
        }
        public string OpeningDetail
        {
            get
            {
                if (WaitingForMinecraft) return "Minecraft is running. Waiting for its game window to finish loading.";
                switch (openingStage)
                {
                    case LaunchStage.CheckingFiles: return "Finding the selected instance and its launch files.";
                    case LaunchStage.StartingLauncher: return "Opening the mod launcher in the background.";
                    case LaunchStage.WaitingForLauncher: return "Waiting for the launcher to finish loading its modpack library.";
                    case LaunchStage.SendingRequest: return "Handing the selected instance to its launcher.";
                    case LaunchStage.WaitingForGame: return "Launch request sent. Large modpacks may take a few minutes to open.";
                    default: return "Preparing to launch.";
                }
            }
        }
        public string OpeningInstance => openingInstance;
        internal bool HasManagedMinecraftProfiles => Settings.Profiles?.Exists(profile =>
            profile.CurseForgeProfileDirectory != null || profile.ModrinthProfileDirectory != null) == true;
        public string LiveSession { get; private set; }
        internal bool HasVanillaLaunch => !HasManagedMinecraftProfiles ||
            !(ModrinthProfiles.IsLauncherExecutable(Settings.Executable) || string.Equals(Path.GetFileNameWithoutExtension(Settings.Executable), "CurseForge", StringComparison.OrdinalIgnoreCase));
        public string ActiveInstanceName
        {
            get
            {
                var profiles = Settings.Profiles;
                if (profiles == null || profiles.Count == 0) return null;
                if (Playing && currentSessionInstance != null) return currentSessionInstance;
                var preferred = profiles.Find(profile => profile.InstanceId == preferredInstanceId);
                return preferred?.Name ?? (HasVanillaLaunch ? "Vanilla" : profiles[0].Name);
            }
        }
        private string preferredInstanceId;
        private string currentSessionInstance;
        private long lastPlayedTicks;
        private string expectedSessionProfile;
        private DateTime expectedProfileUntil;
        internal string RequestedSessionProfile => expectedProfileUntil >= DateTime.UtcNow ? expectedSessionProfile : null;
        public bool? IsInstalled { get; private set; }
        public string Statistics { get; private set; }
        public string PlatformStatus { get; private set; }
        public string AccessibleName
        {
            get
            {
                if (IsOpening) return "Cancel launch of " + Name;
                if (IsInstalled == false && !Playing) return Name + ", not installed";
                string instance = ActiveInstanceName;
                return "Play " + Name + (instance == null ? "" : " (" + instance + ")");
            }
        }
        public string EditName { get { return "Edit " + Name; } }
        public event PropertyChangedEventHandler PropertyChanged;
        private readonly string defaultTarget;
        private readonly string aliases;
        private readonly Func<int, ImageSource> loadDefaultArtwork;
        private Func<int, ImageSource> loadPicture;
        // Controls own displayed images. Only the window's bounded cache keeps unused covers alive.
        internal Action<Game> RequestArtwork;
        private WeakReference<ImageSource> artwork;
        private ImageSource CachedArtwork => artwork != null && artwork.TryGetTarget(out var image) ? image : null;
        private int artworkBound;
        private int artworkRevision;
        private static readonly Lazy<ImageSource> fallbackArtwork = new Lazy<ImageSource>(() =>
        {
            var image = CustomBackdrop();
            image.Freeze();
            return image;
        });
        private string[] searchWords;

        private Game(string name, string platform, string target, string art, string aliases = "", bool custom = false, Func<int, ImageSource> steamCover = null)
        {
            Id = art;
            Platform = platform;
            defaultTarget = target;
            if (target != null && target.StartsWith("steam://", StringComparison.Ordinal) &&
                uint.TryParse(target.Substring(target.LastIndexOf('/') + 1), out uint steamId))
                SteamId = steamId;
            Custom = custom;
            this.aliases = custom ? "" : name + " " + aliases;
            Settings = new GameSettings { Id = Id, Name = name, Executable = custom ? target : null, Arguments = "" };
            UpdateStatistics(0, 0, false);
            loadDefaultArtwork = steamCover;
            if (steamCover == null && !custom && !art.StartsWith("steam-", StringComparison.Ordinal) && !art.StartsWith("epic-", StringComparison.Ordinal))
                loadDefaultArtwork = bound =>
                {
                    var image = new BitmapImage();
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    if (bound < 760) image.DecodePixelWidth = bound;
                    image.UriSource = new Uri("pack://application:,,,/AppDex;component/Assets/" + art + ".jpg");
                    image.EndInit();
                    return image;
                };
        }

        internal static Game CustomGame(GameSettings settings)
        {
            return new Game(settings.Name, "WINDOWS", settings.Executable, settings.Id, "", true);
        }

        internal static Game WebGame(GameSettings settings)
        {
            return new Game(settings.Name, "WEB", null, settings.Id, custom: true);
        }

        internal static string WebsiteUrl(string value)
        {
            if (!Uri.TryCreate((value ?? "").Trim(), UriKind.Absolute, out Uri uri) ||
                (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) ||
                string.IsNullOrEmpty(uri.Host) || uri.UserInfo.Length != 0)
                throw new ArgumentException("Enter a website URL beginning with https:// or http://.");
            return uri.AbsoluteUri;
        }

        internal static Game SteamGame(GameSettings settings, string root, string artworkCache = null)
        {
            uint id = settings.SteamAppId;
            return new Game(settings.Name, "STEAM", "steam://rungameid/" + settings.SteamAppId,
                settings.Id, steamCover: bound => SteamLibrary.Artwork(root, id, artworkCache, bound));
        }

        private ImageSource LoadDefaultArtwork(int bound)
        {
            var picture = loadDefaultArtwork?.Invoke(bound);
            if (picture == null && SteamId == 0 && !IsWebsite)
            {
                foreach (var profile in Settings.LaunchProfiles)
                {
                    try
                    {
                        var path = CurseForgeProfiles.InstanceArtwork(profile);
                        if (File.Exists(path)) { picture = GameCatalog.ReadSizedPicture(path, bound); break; }
                    }
                    catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is NotSupportedException || error is FormatException || error is ArgumentException) { }
                }
                if (picture == null)
                {
                    var icon = ExecutableArtwork(Settings.Executable);
                    if (icon != null) picture = CustomBackdrop(icon);
                }
            }
            picture = picture ?? fallbackArtwork.Value;
            picture.Freeze();
            return picture;
        }

        private static ImageSource ExecutableArtwork(string path)
        {
            if (!File.Exists(path)) return null;
            try
            {
                using (var icon = System.Drawing.Icon.ExtractAssociatedIcon(path))
                {
                    if (icon == null) return null;
                    var image = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty,
                        BitmapSizeOptions.FromEmptyOptions());
                    image.Freeze();
                    return image;
                }
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is ArgumentException || error is Win32Exception || error is NotSupportedException) { return null; }
        }

        internal void ApplyMissingSteamArtwork(ImageSource image)
        {
            if (image == null || !NeedsSteamArtwork) return;
            artworkRevision++;
            artworkBound = 720;
            artwork = new WeakReference<ImageSource>(image);
            Changed(nameof(Artwork));
        }

        internal bool NeedsArtwork(int bound) => artworkBound < bound || !HasArtwork;

        internal async Task<ImageSource> LoadArtworkInBackground(int bound)
        {
            var picture = loadPicture;
            int revision = artworkRevision;
            var image = await Task.Run(() =>
            {
                try { return picture?.Invoke(bound) ?? LoadDefaultArtwork(bound); }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException ||
                    error is NotSupportedException || error is FormatException || error is ArgumentException)
                {
                    return fallbackArtwork.Value;
                }
            });
            if (revision != artworkRevision) return null;
            artwork = new WeakReference<ImageSource>(image);
            artworkBound = bound;
            Changed(nameof(Artwork));
            return image;
        }

        internal void ReleaseArtwork()
        {
            artworkRevision++;
            artwork = null;
            artworkBound = 0;
        }

        internal static Game EpicGame(GameSettings settings)
        {
            return new Game(settings.Name, "EPIC GAMES", settings.EpicUri, settings.Id);
        }

        internal static DrawingImage CustomBackdrop(ImageSource icon = null)
        {
            var group = new DrawingGroup();
            using (var dc = group.Open())
            {
                dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(56, 89, 78), Color.FromRgb(25, 38, 48), 35),
                    null, new Rect(0, 0, 400, 225));
                if (icon != null) dc.DrawImage(icon, new Rect(164, 38, 72, 72));
                else
                {
                    var ink = new SolidColorBrush(Color.FromArgb(46, 220, 245, 232));
                    dc.DrawRectangle(ink, null, new Rect(161, 42, 34, 34));
                    dc.DrawRectangle(ink, null, new Rect(201, 42, 34, 34));
                    dc.DrawRectangle(ink, null, new Rect(161, 82, 34, 34));
                }
            }
            return new DrawingImage(group);
        }

        internal void Apply(GameSettings settings, Func<int, ImageSource> picture)
        {
            bool searchChanged = Settings.Name != settings.Name || Settings.Aliases != settings.Aliases;
            bool defaultChanged = SteamId == 0 && (Settings.Executable != settings.Executable || Settings.Profiles != settings.Profiles);
            bool pictureChanged = Settings.Picture != settings.Picture || settings.Picture == null && defaultChanged;
            Settings = settings;
            if (searchChanged) searchWords = null;
            loadPicture = picture;
            if (pictureChanged) ReleaseArtwork();
            Changed("Name");
            Changed(nameof(ActiveInstanceName));
            Changed("AccessibleName");
            Changed("EditName");
            Changed("Target");
            if (pictureChanged) Changed("Artwork");
            Changed(nameof(ArtworkPlacement));
        }

        public static Game[] Library(string steamRoot = null, string artworkCache = null)
        {
            Game Steam(string name, string platform, uint id, string key, string aliases = "") =>
                new Game(name, platform, "steam://rungameid/" + id, key, aliases,
                    steamCover: bound => SteamLibrary.Artwork(steamRoot ?? SteamLibrary.Locate(), id, artworkCache, bound));
            return new[] {
                Steam("Apex Legends", "STEAM", 1172470, "apex"),
                Steam("Wuthering Waves", "STEAM", 3513350, "waves", "WuWa"),
                new Game("Minecraft Bedrock", "WINDOWS", "Microsoft.MinecraftUWP_8wekyb3d8bbwe!Game", "bedrock", "for Windows"),
                Steam("Beat Saber", "STEAM VR", 620980, "saber"),
                new Game("Minecraft Preview", "WINDOWS", "Microsoft.MinecraftWindowsBeta_8wekyb3d8bbwe!Game", "preview", "Bedrock beta for Windows")
            };
        }

        public bool Matches(string[] terms)
        {
            return SearchScore(terms) >= 0;
        }

        internal int SearchScore(string[] terms)
        {
            if (terms.Length == 0) return 0;
            if (searchWords == null) UpdateSearchWords();
            return GameSearch.Score(terms, searchWords);
        }

        private void UpdateSearchWords()
        {
            var nameWords = GameSearch.Tokens(Name);
            string initials = string.Concat(nameWords.Select(word => word[0]));
            searchWords = nameWords.Concat(GameSearch.Tokens(Platform + " " + aliases + " " + Settings.Aliases))
                .Concat(nameWords.Length > 1 ? new[] { initials } : Array.Empty<string>()).Distinct().ToArray();
        }

        private void Changed(string property)
        {
            var notify = PropertyChanged;
            if (notify != null) notify(this, new PropertyChangedEventArgs(property));
        }

        internal void SetPreferredInstance(string instanceId)
        {
            if (preferredInstanceId == instanceId) return;
            preferredInstanceId = instanceId;
            Changed(nameof(ActiveInstanceName));
            Changed(nameof(AccessibleName));
        }

        internal void SetLaunching(bool launching, LaunchProfile profile = null)
        {
            if (Launching == launching) return;
            Launching = launching;
            openingProvider = launching ? profile?.ModProvider : null;
            openingInstance = launching ? profile?.Name : null;
            openingStage = launching && profile?.ModProvider != null ? (LaunchStage?)LaunchStage.CheckingFiles : null;
            Changed("Launching");
            NotifyOpeningChanged();
        }

        internal void SetLaunchStage(LaunchStage stage)
        {
            if (!Launching || openingStage == stage) return;
            openingStage = stage;
            NotifyOpeningChanged();
        }

        internal void SetManagedRuntimeLoading(bool loading)
        {
            loading = loading && !suppressManagedRuntimeLoading;
            if (managedRuntimeLoading == loading) return;
            managedRuntimeLoading = loading;
            NotifyOpeningChanged();
        }

        internal void CancelOpening()
        {
            suppressManagedRuntimeLoading = true;
            SetLaunching(false);
            SetManagedRuntimeLoading(false);
            ClearExpectedSession();
        }

        private void NotifyOpeningChanged()
        {
            Changed(nameof(IsOpening));
            Changed(nameof(OpeningStatus));
            Changed(nameof(OpeningInstance));
            Changed(nameof(OpeningDetail));
            Changed("SourceStatus");
            Changed("AccessibleName");
        }

        internal void SetInstallation(bool? installed)
        {
            if (IsInstalled == installed) return;
            IsInstalled = installed;
            Changed("SourceStatus");
            Changed("AccessibleName");
        }

        public void UpdateStatistics(long launches, long ticks, bool active)
        {
            if (active) suppressManagedRuntimeLoading = false;
            bool launchCountChanged = Launches != launches;
            bool updateSummary = Statistics == null || launchCountChanged || (ticks == 0) != (PlayTicks == 0) ||
                ticks / TimeSpan.TicksPerMinute != PlayTicks / TimeSpan.TicksPerMinute;
            Launches = launches;
            PlayTicks = ticks;
            if (!updateSummary && Playing == active) return;
            if (Playing != active)
            {
                Playing = active;
                Changed(nameof(Playing));
                Changed(nameof(ActiveInstanceName));
                Changed("SourceStatus");
                Changed("AccessibleName");
            }
            if (launchCountChanged) Changed(nameof(Launches));
            string summary = string.Format("{0:N0} {1}  ·  {2}", launches, launches == 1 ? "launch" : "launches", FormatPlaytime(ticks));
            if (Statistics != summary) { Statistics = summary; Changed("Statistics"); Changed(nameof(PlaytimeText)); }
            string platform = active ? Platform + "  ·  PLAYING" : Platform;
            if (PlatformStatus != platform) { PlatformStatus = platform; Changed("PlatformStatus"); }
        }

        internal void UpdatePlaySession(GameActivity activity)
        {
            string instance = activity?.Current?.Profile;
            if (instance == "Default") instance = "Vanilla";
            if (currentSessionInstance != instance)
            {
                currentSessionInstance = instance;
                Changed(nameof(ActiveInstanceName));
                Changed(nameof(AccessibleName));
            }
            long lastPlayed = activity?.LastPlayed ?? 0;
            if (lastPlayedTicks != lastPlayed)
            {
                lastPlayedTicks = lastPlayed;
                Changed(nameof(LastPlayedTicks));
                var local = new DateTime(lastPlayed, DateTimeKind.Utc).ToLocalTime();
                string date = lastPlayed > 0 ? local.ToString("MMM d, yyyy") : "—";
                if (LastPlayedText != date) { LastPlayedText = date; Changed(nameof(LastPlayedText)); }
                string time = lastPlayed > 0 ? local.ToString("t") : "";
                if (LastPlayedTime != time) { LastPlayedTime = time; Changed(nameof(LastPlayedTime)); }
            }
            string text = "";
            if (activity?.Current != null)
            {
                var elapsed = TimeSpan.FromTicks(activity.Current.Duration);
                text = "Playing for " + (elapsed.TotalHours >= 1 ? FormatPlaytime(activity.Current.Duration) :
                    elapsed.Minutes + "m " + elapsed.Seconds.ToString("00") + "s");
            }
            if (LiveSession == text) return;
            LiveSession = text;
            Changed(nameof(LiveSession));
        }

        internal void ExpectSession(LaunchProfile profile)
        {
            suppressManagedRuntimeLoading = false;
            expectedSessionProfile = profile?.Name ?? "Default";
            expectedProfileUntil = DateTime.UtcNow.AddSeconds(profile?.CurseForgeProfileDirectory != null || profile?.ModrinthProfileDirectory != null ? 300 : 25);
        }

        internal void ClearExpectedSession() => expectedSessionProfile = null;

        internal static string FormatPlaytime(decimal ticks)
        {
            decimal minutes = decimal.Floor(ticks / TimeSpan.TicksPerMinute);
            return ticks > 0 && minutes == 0 ? "<1m" : string.Format("{0:N0}h {1:00}m", decimal.Floor(minutes / 60), minutes % 60);
        }

        internal static ProcessStartInfo StartInfo(Game game, GameSettings settings)
        {
            if (game.IsWebsite) return new ProcessStartInfo(WebsiteUrl(settings.WebUrl)) { UseShellExecute = true };
            if (game.Custom)
                return new ProcessStartInfo(settings.Executable, settings.Arguments ?? "") {
                    WorkingDirectory = Directory.Exists(settings.WorkingDirectory) ? settings.WorkingDirectory :
                        Path.GetDirectoryName(settings.Executable), UseShellExecute = true };
            if (settings.EpicUri != null)
            {
                if (string.IsNullOrWhiteSpace(settings.Arguments))
                    return new ProcessStartInfo(AppDiscovery.EpicLaunchUri(settings.EpicUri, AppDiscovery.EpicPreviewActive()))
                        { UseShellExecute = true };
                return new ProcessStartInfo(settings.Executable, (settings.EpicArguments + " " + settings.Arguments).Trim())
                    { WorkingDirectory = Path.GetDirectoryName(settings.Executable), UseShellExecute = true };
            }
            if (game.Target.StartsWith("steam://", StringComparison.Ordinal))
            {
                var location = SteamLocation.Read(SteamLocation.PreferencesFile);
                bool selectedClient = !string.IsNullOrWhiteSpace(location.ClientFolder) && File.Exists(Path.Combine(location.ClientFolder, "steam.exe"));
                if (!selectedClient && string.IsNullOrWhiteSpace(settings.Arguments) && HasSteamProtocol())
                    return new ProcessStartInfo(game.Target) { UseShellExecute = true };
                string appId = new Uri(game.Target).Segments.Last();
                string client = location.FindClient();
                if (client == null) throw new FileNotFoundException("Choose your Steam installation under Import library, or install Steam to launch this app.");
                return new ProcessStartInfo(Path.Combine(client, "steam.exe"), "-applaunch " + appId +
                    (string.IsNullOrWhiteSpace(settings.Arguments) ? "" : " " + settings.Arguments))
                    { UseShellExecute = true };
            }
            return null;
        }

        private static bool HasSteamProtocol()
        {
            try
            {
                using (var key = Registry.ClassesRoot.OpenSubKey(@"steam\shell\open\command"))
                    return key != null && !string.IsNullOrWhiteSpace(key.GetValue(null) as string);
            }
            catch (SecurityException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        public static void Launch(Game game) => LaunchUsingProfile(game, null);

        internal static ProcessStartInfo ProfileStartInfo(Game game, LaunchProfile profile, out string arguments)
        {
            if (profile == null)
            {
                arguments = game.Settings.Arguments;
                return StartInfo(game, game.Settings);
            }
            arguments = profile.Arguments;
            if (profile.CurseForgeProfileDirectory != null)
                return CurseForgeProfiles.StartInfo(profile);
            if (profile.ModrinthProfileDirectory != null)
                return ModrinthProfiles.StartInfo(profile);
            if (profile.ThunderstoreProfileDirectory != null)
            {
                ThunderstoreProfiles.VerifyLaunch(profile);
                if (game.SteamId != 0 || game.Settings.EpicUri != null)
                {
                    var steamSettings = game.Settings.Copy();
                    steamSettings.Arguments = arguments;
                    return StartInfo(game, steamSettings);
                }
            }
            if (!string.IsNullOrWhiteSpace(profile.Executable))
                return new ProcessStartInfo(profile.Executable, arguments ?? "") {
                    WorkingDirectory = Path.GetDirectoryName(profile.Executable), UseShellExecute = true };
            var settings = game.Settings.Copy();
            settings.Arguments = arguments;
            return StartInfo(game, settings);
        }

        internal static void LaunchUsingProfile(Game game, LaunchProfile profile, CancellationToken cancellation = default, Action<LaunchStage> report = null)
        {
            cancellation.ThrowIfCancellationRequested();
            report?.Invoke(LaunchStage.CheckingFiles);
            var info = ProfileStartInfo(game, profile, out string arguments);
            if (info != null)
            {
                string launcher = profile?.ModrinthProfileDirectory != null ? info.FileName :
                    profile?.CurseForgeProfileDirectory != null ? ModrinthProfiles.RegisteredLauncher("curseforge") :
                    profile?.ThunderstoreProfileDirectory != null &&
                        string.Equals(Path.GetFileName(info.FileName), "steam.exe", StringComparison.OrdinalIgnoreCase) ? info.FileName : null;
                if (launcher != null) info.WindowStyle = ProcessWindowStyle.Minimized;
                if (profile?.CurseForgeProfileDirectory != null) CurseForgeProfiles.PrepareLauncher(launcher, cancellation, report);
                cancellation.ThrowIfCancellationRequested();
                report?.Invoke(LaunchStage.SendingRequest);
                StartLaunchTarget(info);
                report?.Invoke(LaunchStage.WaitingForGame);
                if (profile?.CurseForgeProfileDirectory != null) CurseForgeProfiles.MinimizeAfterLaunch(cancellation, () => game.IsOpening);
                else if (launcher != null) GameProcesses.MinimizeLauncherOnActivation(launcher);
                return;
            }

            // Activate the registered edition by identity so game updates can move its executable.
            cancellation.ThrowIfCancellationRequested();
            var manager = (IApplicationActivationManager)new ApplicationActivationManager();
            try
            {
                uint processId;
                int result = manager.ActivateApplication(game.Target,
                    string.IsNullOrWhiteSpace(arguments) ? null : arguments, 0, out processId);
                Marshal.ThrowExceptionForHR(result);
            }
            finally
            {
                Marshal.ReleaseComObject(manager);
            }
        }

        private static void StartLaunchTarget(ProcessStartInfo info)
        {
            bool executablePath = info.FileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                Path.IsPathRooted(info.FileName);
            try
            {
                if (executablePath && (File.GetAttributes(info.FileName) & FileAttributes.Directory) != 0)
                    throw new FileNotFoundException("The launch target is a folder.", info.FileName);
                using (Process.Start(info)) { }
            }
            catch (IOException error) when (executablePath && (error is FileNotFoundException || error is DirectoryNotFoundException))
            {
                throw new FileNotFoundException("The launch executable could not be found.", info.FileName, error);
            }
            catch (Win32Exception error) when (executablePath && (error.NativeErrorCode == 2 || error.NativeErrorCode == 3))
            {
                throw new FileNotFoundException("The executable could not be found.", info.FileName, error);
            }
        }

        internal static bool IsMissingLaunchTarget(Exception error)
        {
            if (error is FileNotFoundException || error is DirectoryNotFoundException) return true;
            if (error is Win32Exception native) return native.NativeErrorCode == 2 || native.NativeErrorCode == 3;
            return error is COMException && (error.HResult == unchecked((int)0x80070002) ||
                error.HResult == unchecked((int)0x80070003));
        }

        [ComImport, Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")]
        private class ApplicationActivationManager { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        [Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D")]
        private interface IApplicationActivationManager
        {
            [PreserveSig]
            int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appId,
                [MarshalAs(UnmanagedType.LPWStr)] string arguments, uint options, out uint processId);
        }
    }
}
