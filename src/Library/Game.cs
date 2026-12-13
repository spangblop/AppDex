using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace GameShelf
{
    internal sealed class Game : INotifyPropertyChanged
    {
        public string Id { get; private set; }
        public string Name { get { return Settings.Name; } }
        public string Platform { get; private set; }
        public string Target { get { return Settings.WebUrl ?? (Custom ? Settings.Executable : defaultTarget); } }
        public string Source { get { return IsWebsite ? "Web" : SteamId != 0 ? "Steam" : Settings.EpicUri != null ? "Epic Games" : "Windows"; } }
        public bool IsWebsite => Settings.WebUrl != null;
        public string SourceStatus { get { return Launching ? Source + " · Opening" : Playing ? Source + " · Playing" :
            IsInstalled == false ? "Not installed" : Source; } }
        public uint SteamId { get { uint id; return defaultTarget != null && defaultTarget.StartsWith("steam://", StringComparison.Ordinal) &&
            uint.TryParse(defaultTarget.Split('/').Last(), out id) ? id : 0; } }
        public bool Custom { get; private set; }
        public GameSettings Settings { get; private set; }
        public ImageSource DefaultArtwork => defaultArtwork ?? (defaultArtwork = LoadDefaultArtwork());
        public ImageSource Artwork => artwork ?? (preloadArtwork ? null : artwork = loadPicture?.Invoke() ?? DefaultArtwork);
        public ArtworkPlacement? ArtworkPlacement => Settings.ArtworkPlacement;
        internal bool HasArtwork => artwork != null;
        public long Launches { get; private set; }
        public long PlayTicks { get; private set; }
        public bool Playing { get; private set; }
        public bool Launching { get; private set; }
        public string LiveSession { get; private set; }
        public string ActiveInstanceName => Settings.LaunchProfiles.FirstOrDefault(profile => profile.InstanceId == preferredInstanceId)?.Name ??
            (Settings.LaunchProfiles.Any() ? "Vanilla" : null);
        private string preferredInstanceId;
        private string expectedSessionProfile;
        private DateTime expectedProfileUntil;
        internal string RequestedSessionProfile => expectedProfileUntil >= DateTime.UtcNow ? expectedSessionProfile : null;
        public bool? IsInstalled { get; private set; }
        public string Statistics { get; private set; }
        public string PlatformStatus { get; private set; }
        public string AccessibleName { get { return Launching ? "Opening " + Name :
            IsInstalled == false && !Playing ? Name + ", not installed" :
            "Play " + Name + (ActiveInstanceName == null ? "" : " (" + ActiveInstanceName + ")"); } }
        public string EditName { get { return "Edit " + Name; } }
        public event PropertyChangedEventHandler PropertyChanged;
        private readonly string defaultTarget;
        private readonly string aliases;
        private readonly Func<ImageSource> loadDefaultArtwork;
        private Func<ImageSource> loadPicture;
        private ImageSource artwork, defaultArtwork;
        private bool preloadArtwork;
        private int artworkRevision;
        private static readonly Lazy<ImageSource> fallbackArtwork = new Lazy<ImageSource>(() =>
        {
            var image = CustomBackdrop();
            image.Freeze();
            return image;
        });
        private string[] searchWords;

        private Game(string name, string platform, string target, string art, string aliases = "", bool custom = false, Func<ImageSource> steamCover = null)
        {
            Id = art;
            Platform = platform;
            defaultTarget = target;
            Custom = custom;
            this.aliases = custom ? "" : name + " " + aliases;
            Settings = new GameSettings { Id = Id, Name = name, Executable = custom ? target : null, Arguments = "" };
            UpdateSearchWords();
            UpdateStatistics(0, 0, false);
            loadDefaultArtwork = steamCover;
            if (!custom && !art.StartsWith("steam-", StringComparison.Ordinal) && !art.StartsWith("epic-", StringComparison.Ordinal))
                loadDefaultArtwork = () =>
                {
                    var image = new BitmapImage();
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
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

        internal static Game SteamGame(GameSettings settings, string root)
        {
            uint id = settings.SteamAppId;
            return new Game(settings.Name, "STEAM", "steam://rungameid/" + settings.SteamAppId,
                settings.Id, steamCover: () => SteamLibrary.Artwork(root, id));
        }

        private ImageSource LoadDefaultArtwork()
        {
            var picture = loadDefaultArtwork?.Invoke() ?? fallbackArtwork.Value;
            picture.Freeze();
            return picture;
        }

        internal void UseArtworkPreload() => preloadArtwork = true;

        internal async Task LoadArtworkInBackground()
        {
            if (artwork != null) return;
            var picture = loadPicture;
            var fallback = defaultArtwork;
            int revision = artworkRevision;
            var image = await Task.Run(() =>
            {
                try { return picture?.Invoke() ?? fallback ?? LoadDefaultArtwork(); }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException ||
                    error is NotSupportedException || error is FileFormatException)
                {
                    return fallbackArtwork.Value;
                }
            });
            if (revision != artworkRevision) return;
            artwork = image;
            if (picture == null) defaultArtwork = image;
            Changed(nameof(Artwork));
        }

        internal void ReleaseArtwork()
        {
            artworkRevision++;
            artwork = null;
            defaultArtwork = null;
        }

        internal static Game EpicGame(GameSettings settings)
        {
            return new Game(settings.Name, "EPIC GAMES", settings.EpicUri, settings.Id);
        }

        internal static DrawingImage CustomBackdrop()
        {
            var group = new DrawingGroup();
            using (var dc = group.Open())
            {
                dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(56, 89, 78), Color.FromRgb(25, 38, 48), 35),
                    null, new Rect(0, 0, 400, 225));
                var ink = new SolidColorBrush(Color.FromArgb(46, 220, 245, 232));
                dc.DrawRectangle(ink, null, new Rect(161, 42, 34, 34));
                dc.DrawRectangle(ink, null, new Rect(201, 42, 34, 34));
                dc.DrawRectangle(ink, null, new Rect(161, 82, 34, 34));
            }
            return new DrawingImage(group);
        }

        internal void Apply(GameSettings settings, Func<ImageSource> picture)
        {
            Settings = settings;
            UpdateSearchWords();
            loadPicture = picture;
            artworkRevision++;
            artwork = null;
            Changed("Name");
            Changed(nameof(ActiveInstanceName));
            Changed("AccessibleName");
            Changed("EditName");
            Changed("Target");
            Changed("Artwork");
            Changed(nameof(ArtworkPlacement));
        }

        public static Game[] Library()
        {
            return new[] {
                new Game("Apex Legends", "STEAM", "steam://rungameid/1172470", "apex"),
                new Game("Wuthering Waves", "STEAM", "steam://rungameid/3513350", "waves", "WuWa"),
                new Game("Minecraft Bedrock", "WINDOWS", "Microsoft.MinecraftUWP_8wekyb3d8bbwe!Game", "bedrock", "for Windows"),
                new Game("Beat Saber", "STEAM VR", "steam://rungameid/620980", "saber"),
                new Game("Minecraft Preview", "WINDOWS", "Microsoft.MinecraftWindowsBeta_8wekyb3d8bbwe!Game", "preview", "Bedrock beta for Windows")
            };
        }

        public bool Matches(string[] terms)
        {
            return SearchScore(terms) >= 0;
        }

        internal int SearchScore(string[] terms) => GameSearch.Score(terms, searchWords);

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

        internal void SetLaunching(bool launching)
        {
            if (Launching == launching) return;
            Launching = launching;
            Changed("Launching");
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
            bool launchCountChanged = Launches != launches;
            Launches = launches;
            PlayTicks = ticks;
            if (Playing != active)
            {
                Playing = active;
                Changed(nameof(Playing));
                Changed("SourceStatus");
                Changed("AccessibleName");
            }
            if (launchCountChanged) Changed(nameof(Launches));
            string summary = string.Format("{0:N0} {1}  ·  {2}", launches, launches == 1 ? "launch" : "launches", FormatPlaytime(ticks));
            if (Statistics != summary) { Statistics = summary; Changed("Statistics"); }
            string platform = active ? Platform + "  ·  PLAYING" : Platform;
            if (PlatformStatus != platform) { PlatformStatus = platform; Changed("PlatformStatus"); }
        }

        internal void UpdatePlaySession(GameActivity activity)
        {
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
            expectedSessionProfile = profile?.Name ?? "Default";
            expectedProfileUntil = DateTime.UtcNow.AddSeconds(25);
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
                    WorkingDirectory = Path.GetDirectoryName(settings.Executable), UseShellExecute = true };
            if (settings.EpicUri != null)
            {
                if (string.IsNullOrWhiteSpace(settings.Arguments))
                    return new ProcessStartInfo(settings.EpicUri) { UseShellExecute = true };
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
            if (!string.IsNullOrWhiteSpace(profile.Executable))
                return new ProcessStartInfo(profile.Executable, arguments ?? "") {
                    WorkingDirectory = Path.GetDirectoryName(profile.Executable), UseShellExecute = true };
            var settings = game.Settings.Copy();
            settings.Arguments = arguments;
            return StartInfo(game, settings);
        }

        internal static void LaunchUsingProfile(Game game, LaunchProfile profile)
        {
            var info = ProfileStartInfo(game, profile, out string arguments);
            if (info != null)
            {
                StartLaunchTarget(info);
                return;
            }

            // Activate the registered edition by identity so game updates can move its executable.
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
