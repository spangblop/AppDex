using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GameShelf
{
    [DataContract]
    internal sealed class LaunchProfile
    {
        [DataMember] public string Name { get; set; }
        [DataMember(EmitDefaultValue = false)] public string InstanceId = Guid.NewGuid().ToString("N");
        [DataMember(EmitDefaultValue = false)] public string Executable;
        [DataMember(EmitDefaultValue = false)] public string Arguments;
        [DataMember(EmitDefaultValue = false)] public string ThunderstoreProfileDirectory;
        [DataMember(EmitDefaultValue = false)] public string ModProvider;
        [DataMember(EmitDefaultValue = false)] public string CurseForgeProfileDirectory;
        [DataMember(EmitDefaultValue = false)] public string CurseForgeShortcut;
        [DataMember(EmitDefaultValue = false)] public string ModrinthProfileDirectory;
        [DataMember(EmitDefaultValue = false)] public string ModrinthInstanceId;
        [DataMember(EmitDefaultValue = false)] public string ModpackArtworkPath;
        [DataMember(EmitDefaultValue = false)] public int ShortcutModifiers;
        [DataMember(EmitDefaultValue = false)] public int ShortcutKey;
        internal LaunchProfile Copy() => (LaunchProfile)MemberwiseClone();
    }

    [DataContract]
    internal sealed class GameSettings
    {
        [DataMember] public string Id;
        [DataMember] public string Name;
        [DataMember(EmitDefaultValue = false)] public string Executable;
        [DataMember(EmitDefaultValue = false)] public string Arguments;
        [DataMember(EmitDefaultValue = false)] public string WorkingDirectory;
        [DataMember(EmitDefaultValue = false)] public string Picture;
        [DataMember(EmitDefaultValue = false)] public string TrackingExecutable;
        [DataMember(EmitDefaultValue = false)] public ArtworkPlacement? ArtworkPlacement;
        [DataMember(EmitDefaultValue = false)] public uint SteamAppId;
        [DataMember(EmitDefaultValue = false)] public string SteamInstallDirectory;
        [DataMember(EmitDefaultValue = false)] public bool SteamNameNeedsRefresh;
        [DataMember(EmitDefaultValue = false)] public bool Removed;
        [DataMember(EmitDefaultValue = false)] public bool RestoreOnSync;
        [DataMember(EmitDefaultValue = false)] public string EpicUri;
        [DataMember(EmitDefaultValue = false)] public string EpicArguments;
        [DataMember(EmitDefaultValue = false)] public string WebUrl;
        [DataMember(EmitDefaultValue = false)] public int ShortcutModifiers;
        [DataMember(EmitDefaultValue = false)] public int ShortcutKey;
        [DataMember(EmitDefaultValue = false)] public string Aliases;
        [DataMember(EmitDefaultValue = false)] public List<LaunchProfile> Profiles;
        internal IEnumerable<LaunchProfile> LaunchProfiles => Profiles ?? Enumerable.Empty<LaunchProfile>();

        public GameSettings Copy()
        {
            var copy = (GameSettings)MemberwiseClone();
            copy.Profiles = Profiles?.Select(profile => profile.Copy()).ToList();
            return copy;
        }
    }

    internal sealed class GameCatalog
    {
        private readonly string directory;
        private string FileName { get { return Path.Combine(directory, "library.json"); } }
        private string WebsitesFile { get { return Path.Combine(directory, "websites.json"); } }
        private List<GameSettings> saved = new List<GameSettings>();
        private List<GameSettings> websites = new List<GameSettings>();
        public List<Game> Games { get; private set; }
        public string LoadError { get; private set; }
        internal string PreferencesFile { get { return Path.Combine(directory, "preferences.json"); } }
        internal string ArtworkCacheDirectory => Path.Combine(directory, "ArtworkCache");
        internal const string CornerArtworkFileName = "corner-artwork.png";
        internal string CornerArtworkFile => Path.Combine(directory, CornerArtworkFileName);

        public GameCatalog(string directory) : this(directory, LibraryPreferences.Load(Path.Combine(directory, "preferences.json"))) { }

        internal GameCatalog(string directory, LibraryPreferences preferences)
        {
            this.directory = directory;
            var stock = Game.Library(artworkCache: ArtworkCacheDirectory).ToDictionary(game => game.Id);
            var previous = new HashSet<string>(preferences.Order.Concat(preferences.Pins)
                .Concat(preferences.Groups.Where(group => group?.Apps != null).SelectMany(group => group.Apps)));
            if (!File.Exists(PreferencesFile))
            {
                // Legacy activity is only a hint. A damaged history must not block access to Restore.
                try { previous.UnionWith(ActivityBook.Load(Path.Combine(directory, "activity.json")).Games.Keys); }
                catch (Exception error) when (error is IOException || error is InvalidDataException ||
                    error is SerializationException || error is UnauthorizedAccessException || error is System.Xml.XmlException) { }
            }
            var legacy = stock.Values.Where(game => previous.Contains(game.Id)).ToList();
            try
            {
                List<GameSettings> entries;
                using (var input = File.OpenRead(FileName))
                    entries = (List<GameSettings>)Serializer().ReadObject(input);
                var ids = new HashSet<string>();
                var loaded = new List<Game>(legacy);
                if (entries == null) throw new InvalidDataException("Invalid app library.");
                string steamRoot = entries.Any(s => s != null && s.SteamAppId > 0) ? SteamLibrary.Locate() : null;
                foreach (var entry in entries)
                {
                    if (entry == null || entry.WebUrl != null || string.IsNullOrWhiteSpace(entry.Name) || !ids.Add(entry.Id))
                        throw new InvalidDataException("Invalid app entry.");
                    AssignLegacyInstanceIds(entry);
                    stock.TryGetValue(entry.Id ?? "", out Game game);
                    if (entry.Removed) { if (game != null) loaded.Remove(game); continue; }
                    if (entry.SteamAppId != 0)
                    {
                        if (game != null || entry.Id != "steam-" + entry.SteamAppId)
                            throw new InvalidDataException("Invalid Steam app.");
                        loaded.Add(game = Game.SteamGame(entry, steamRoot, ArtworkCacheDirectory));
                    }
                    else if (entry.EpicUri != null && game == null)
                    {
                        if (entry.Id == null || !entry.Id.StartsWith("epic-", StringComparison.Ordinal) ||
                            !entry.EpicUri.StartsWith("com.epicgames.launcher://apps/", StringComparison.Ordinal) ||
                            string.IsNullOrEmpty(entry.Executable) || !Path.IsPathRooted(entry.Executable))
                            throw new InvalidDataException("Invalid Epic Games entry.");
                        loaded.Add(game = Game.EpicGame(entry));
                    }
                    else if (game == null)
                    {
                        Guid id;
                        if (entry.Id == null || !entry.Id.StartsWith("user-", StringComparison.Ordinal) ||
                            !Guid.TryParseExact(entry.Id.Substring(5), "N", out id) ||
                            string.IsNullOrWhiteSpace(entry.Executable) || !Path.IsPathRooted(entry.Executable) ||
                            !string.Equals(Path.GetExtension(entry.Executable), ".exe", StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("Invalid custom app.");
                        loaded.Add(game = Game.CustomGame(entry));
                    }
                    else if (!loaded.Contains(game)) loaded.Add(game);
                    ValidatePictureName(entry.Picture);
                    game.Apply(entry, PictureLoader(entry.Picture));
                }
                Games = loaded;
                saved = entries;
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            catch (Exception error) { LoadError = "Couldn't load the saved library. " + error.Message; }
            if (Games == null) Games = legacy;
            LoadWebsites();
        }

        // Separate website records keep the executable library readable by older AppDex builds.
        private void LoadWebsites()
        {
            if (!File.Exists(WebsitesFile)) return;
            try
            {
                List<GameSettings> entries;
                using (var input = File.OpenRead(WebsitesFile))
                    entries = (List<GameSettings>)Serializer().ReadObject(input);
                if (entries == null) throw new InvalidDataException("Invalid website library.");
                var ids = new HashSet<string>();
                var loaded = new List<Game>();
                foreach (var entry in entries)
                {
                    if (entry == null || string.IsNullOrWhiteSpace(entry.Name) || entry.Id == null ||
                        !entry.Id.StartsWith("web-", StringComparison.Ordinal) ||
                        !Guid.TryParseExact(entry.Id.Substring(4), "N", out _) || !ids.Add(entry.Id) ||
                        entry.Executable != null || entry.EpicUri != null || entry.SteamAppId != 0 || entry.LaunchProfiles.Any())
                        throw new InvalidDataException("Invalid website entry.");
                    entry.WebUrl = Game.WebsiteUrl(entry.WebUrl);
                    ValidatePictureName(entry.Picture);
                    var game = Game.WebGame(entry);
                    game.Apply(entry, PictureLoader(entry.Picture));
                    loaded.Add(game);
                }
                websites = entries;
                Games.AddRange(loaded);
            }
            catch (Exception error)
            {
                if (LoadError == null) LoadError = "Couldn't load the saved websites. " + error.Message;
            }
        }

        private static void ValidatePictureName(string name)
        {
            if (name != null && (name != Path.GetFileName(name) || Path.GetExtension(name) != ".png" ||
                !Guid.TryParseExact(Path.GetFileNameWithoutExtension(name), "N", out _)))
                throw new InvalidDataException("Invalid app picture.");
        }

        private static DataContractJsonSerializer Serializer()
        {
            return new DataContractJsonSerializer(typeof(List<GameSettings>));
        }

        private string PicturePath(string name) { return Path.Combine(directory, "Pictures", name); }

        // Stable filenames keep the per-game background independent of cover artwork and compatible with existing backups.
        private string BackgroundArtworkPath(string id)
        {
            using (var hash = System.Security.Cryptography.SHA256.Create())
            {
                byte[] bytes = hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes("AppDex background artwork:" + id));
                return PicturePath(BitConverter.ToString(bytes, 0, 16).Replace("-", "").ToLowerInvariant() + ".png");
            }
        }

        internal bool HasBackgroundArtwork(string id) => id != null && File.Exists(BackgroundArtworkPath(id));

        internal ImageSource ReadBackgroundArtwork(string id)
        {
            if (id == null) return null;
            try { return ReadSizedPicture(BackgroundArtworkPath(id), 1920); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException ||
                error is NotSupportedException || error is FileFormatException) { return null; }
        }

        private Func<int, ImageSource> PictureLoader(string name)
        {
            if (name == null) return null;
            string path = PicturePath(name);
            return bound =>
            {
                try { return ReadSizedPicture(path, bound); }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException ||
                    error is NotSupportedException || error is FileFormatException) { return null; }
            };
        }

        public static BitmapSource ReadPicture(string file)
        {
            return ReadSizedPicture(file, 1280);
        }

        internal static BitmapSource ReadSizedPicture(string file, int bound)
        {
            using (var stream = File.OpenRead(file)) return ReadSizedPicture(stream, bound);
        }

        internal BitmapSource SaveCornerArtwork(string source)
        {
            var picture = ReadSizedPicture(source, 1920);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(picture));
            Directory.CreateDirectory(directory);
            string staging = CornerArtworkFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var output = File.Open(staging, FileMode.CreateNew, FileAccess.Write))
                {
                    encoder.Save(output);
                    output.Flush(true);
                }
                if (File.Exists(CornerArtworkFile)) File.Replace(staging, CornerArtworkFile, null);
                else File.Move(staging, CornerArtworkFile);
            }
            finally
            {
                if (File.Exists(staging)) File.Delete(staging);
            }
            return picture;
        }

        internal static BitmapSource ReadSizedPicture(Stream stream, int bound)
        {
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            var frame = decoder.Frames[0];
            int width = frame.PixelWidth, height = frame.PixelHeight;
            stream.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            if (Math.Max(width, height) > bound)
            {
                if (width >= height) image.DecodePixelWidth = bound;
                else image.DecodePixelHeight = bound;
            }
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }

        public Game Save(GameSettings input, BitmapSource newPicture) => SaveWithBackgroundArtwork(input, newPicture, null, false);

        internal Game SaveWithBackgroundArtwork(GameSettings input, BitmapSource newPicture, BitmapSource background, bool changeBackground)
        {
            if (LoadError != null) throw new InvalidOperationException(LoadError);
            var draft = input.Copy();
            draft.Name = (draft.Name ?? "").Trim();
            if (draft.Name.Length == 0) throw new ArgumentException("Enter an app name.");
            var existing = Games.FirstOrDefault(g => g.Id == draft.Id);
            if (existing != null && !string.Equals(draft.Name, existing.Name, StringComparison.Ordinal))
                draft.SteamNameNeedsRefresh = false;
            bool website = existing?.IsWebsite ?? draft.WebUrl != null;
            bool custom = existing == null || existing.Custom;
            draft.ArtworkPlacement = draft.ArtworkPlacement?.Normalize();
            if (draft.ArtworkPlacement?.IsDefault == true) draft.ArtworkPlacement = null;
            if (website)
            {
                draft.WebUrl = Game.WebsiteUrl(draft.WebUrl);
                draft.Executable = draft.Arguments = null;
                draft.Profiles = null;
                draft.EpicUri = draft.EpicArguments = null;
                draft.SteamAppId = 0;
                draft.TrackingExecutable = null;
            }
            else
            {
                draft.WebUrl = null;
                ValidateProfiles(draft, existing);
                draft.TrackingExecutable = GameProcesses.NormalizeTrackingPath(draft.TrackingExecutable);
                if (draft.TrackingExecutable != null)
                {
                    if (!string.Equals(existing?.Settings.TrackingExecutable, draft.TrackingExecutable, StringComparison.OrdinalIgnoreCase) &&
                        !File.Exists(draft.TrackingExecutable))
                        throw new FileNotFoundException("The tracking executable could not be found.", draft.TrackingExecutable);
                    var duplicate = Games.FirstOrDefault(other => other != existing &&
                        GameProcesses.TrackingPaths(other).Contains(draft.TrackingExecutable, StringComparer.OrdinalIgnoreCase));
                    if (duplicate != null) throw new ArgumentException(duplicate.Name + " already tracks that executable.");
                }
            }
            if (custom && !website)
            {
                var path = Environment.ExpandEnvironmentVariables((draft.Executable ?? "").Trim().Trim('"'));
                if (!Path.IsPathRooted(path) || !string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("Choose the app's executable (.exe).");
                draft.Executable = Path.GetFullPath(path);
                bool targetChanged = existing == null || !string.Equals(existing.Target, draft.Executable, StringComparison.OrdinalIgnoreCase);
                if (targetChanged) draft.WorkingDirectory = null;
                if (targetChanged && !File.Exists(draft.Executable)) throw new FileNotFoundException("The selected executable could not be found.");
                if (Games.Any(g => g != existing && (string.Equals(g.Settings.Executable, draft.Executable, StringComparison.OrdinalIgnoreCase) ||
                    g.Settings.LaunchProfiles.Any(profile => string.Equals(profile.Executable, draft.Executable, StringComparison.OrdinalIgnoreCase)))))
                    throw new ArgumentException("This executable is already in your library.");
            }
            else if (draft.EpicUri != null)
            {
                draft.Executable = existing.Settings.Executable;
                draft.EpicArguments = existing.Settings.EpicArguments;
            }
            else draft.Executable = null;
            if (existing == null) draft.Id = (website ? "web-" : "user-") + Guid.NewGuid().ToString("N");
            Game game = existing ?? (website ? Game.WebGame(draft) : Game.CustomGame(draft));
            string oldPicture = game.Settings.Picture;
            // Only saved picture names are retained. Newly chosen files are imported before the catalog is committed.
            draft.Picture = draft.Picture == oldPicture ? oldPicture : null;
            string imported = null;
            string backgroundPath = changeBackground ? BackgroundArtworkPath(draft.Id) : null;
            string backgroundStage = null, previousBackground = null;
            bool backgroundChanged = false;
            Directory.CreateDirectory(directory);
            var source = website ? websites : saved;
            var entries = source.Where(s => s.Id != draft.Id).ToList();
            int previous = source.FindIndex(s => s.Id == draft.Id);
            entries.Insert(previous < 0 ? entries.Count : previous, draft);
            try
            {
                if (newPicture != null)
                {
                    draft.Picture = Guid.NewGuid().ToString("N") + ".png";
                    imported = PicturePath(draft.Picture);
                    Directory.CreateDirectory(Path.GetDirectoryName(imported));
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(newPicture));
                    using (var output = new FileStream(imported, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    { encoder.Save(output); output.Flush(true); }
                }
                if (changeBackground)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(backgroundPath));
                    if (File.Exists(backgroundPath)) previousBackground = backgroundPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    if (background != null)
                    {
                        backgroundStage = backgroundPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                        var encoder = new PngBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(background));
                        using (var output = new FileStream(backgroundStage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        { encoder.Save(output); output.Flush(true); }
                        if (previousBackground != null) File.Replace(backgroundStage, backgroundPath, previousBackground);
                        else File.Move(backgroundStage, backgroundPath);
                        backgroundChanged = true;
                    }
                    else if (previousBackground != null)
                    {
                        File.Move(backgroundPath, previousBackground);
                        backgroundChanged = true;
                    }
                }
                WriteEntries(entries, website);
            }
            catch
            {
                if (imported != null) DiscardFile(imported);
                if (backgroundChanged)
                {
                    if (previousBackground == null) DiscardFile(backgroundPath);
                    else if (File.Exists(backgroundPath)) File.Replace(previousBackground, backgroundPath, null);
                    else File.Move(previousBackground, backgroundPath);
                }
                throw;
            }
            finally { if (backgroundStage != null) DiscardFile(backgroundStage); }
            if (previousBackground != null) DiscardFile(previousBackground);
            game.Apply(draft, PictureLoader(draft.Picture));
            if (existing == null) Games.Add(game);
            DiscardUnusedPicture(oldPicture);
            return game;
        }

        private void ValidateProfiles(GameSettings draft, Game existing)
        {
            AssignLegacyInstanceIds(draft);
            var names = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
            foreach (var profile in draft.LaunchProfiles)
            {
                profile.Name = (profile.Name ?? "").Trim();
                if (profile.Name.Length == 0 || !names.Add(profile.Name) ||
                    profile.Name.Equals("Default", StringComparison.CurrentCultureIgnoreCase))
                    throw new ArgumentException("Give each launch instance a different name.");
                string path = Environment.ExpandEnvironmentVariables((profile.Executable ?? "").Trim().Trim('"'));
                if (path.Length == 0) { profile.Executable = null; continue; }
                if (!Path.IsPathRooted(path) || !string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("Choose an executable (.exe) for " + profile.Name + ".");
                profile.Executable = Path.GetFullPath(path);
                bool alreadySaved = existing?.Settings.LaunchProfiles.Any(savedProfile =>
                    string.Equals(savedProfile.Executable, profile.Executable, StringComparison.OrdinalIgnoreCase)) == true;
                if (!alreadySaved && !File.Exists(profile.Executable))
                    throw new FileNotFoundException("The executable for " + profile.Name + " could not be found.");
                if (Games.Any(game => game != existing && game.Id != draft.Id &&
                    (string.Equals(game.Settings.Executable, profile.Executable, StringComparison.OrdinalIgnoreCase) ||
                    game.Settings.LaunchProfiles.Any(other => string.Equals(other.Executable, profile.Executable, StringComparison.OrdinalIgnoreCase)))))
                    throw new ArgumentException("The executable for " + profile.Name + " belongs to another game.");
            }
            if (draft.Profiles?.Count == 0) draft.Profiles = null;
            draft.Aliases = string.IsNullOrWhiteSpace(draft.Aliases) ? null : draft.Aliases.Trim();
        }

        private static void AssignLegacyInstanceIds(GameSettings settings)
        {
            var ids = new HashSet<string>(settings.LaunchProfiles.Where(item => !string.IsNullOrEmpty(item?.InstanceId))
                .Select(item => item.InstanceId), StringComparer.Ordinal);
            int number = 0;
            // Older records need a key that remains stable until their next edit saves it.
            foreach (var instance in settings.LaunchProfiles.Where(item => item != null && string.IsNullOrEmpty(item.InstanceId)))
            {
                string id;
                do { id = "legacy-" + (number++).ToString(System.Globalization.CultureInfo.InvariantCulture); }
                while (!ids.Add(id));
                instance.InstanceId = id;
            }
        }

        internal SteamTitle[] NewSteamTitles(IEnumerable<SteamTitle> titles)
        {
            var appIds = new HashSet<uint>(Games.Where(g => g.SteamId != 0).Select(g => g.SteamId));
            HashSet<string> executables = null;
            var additions = new List<SteamTitle>();
            foreach (var title in titles)
            {
                if (title.AppId == 0 || appIds.Contains(title.AppId) || string.IsNullOrWhiteSpace(title.Name)) continue;
                if (executables == null) executables = ImportedExecutablePaths(Games.Where(g => g.SteamId == 0));
                if (HasExecutableIn(executables, title.Directory)) continue;
                appIds.Add(title.AppId);
                additions.Add(title);
            }
            return additions.Count == 0 ? Array.Empty<SteamTitle>() :
                additions.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        }

        private static string ImportPath(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            try { return Path.IsPathRooted(value) ? Path.GetFullPath(value).TrimEnd('\\', '/') : null; }
            catch (Exception error) when (error is ArgumentException || error is NotSupportedException || error is IOException) { return null; }
        }

        private static bool HasExecutableIn(HashSet<string> executables, string directory)
        {
            string root = ImportPath(directory);
            if (root == null) return false;
            string prefix = root + "\\";
            foreach (string path in executables)
                if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static HashSet<string> ImportedExecutablePaths(IEnumerable<Game> games)
        {
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var game in games)
            {
                string path = ImportPath(game.Settings.Executable);
                if (path != null) paths.Add(path);
                if (game.Settings.Profiles == null) continue;
                foreach (var profile in game.Settings.Profiles)
                {
                    path = ImportPath(profile.Executable);
                    if (path != null) paths.Add(path);
                }
            }
            return paths;
        }

        internal List<Game> ImportSteam(IEnumerable<SteamTitle> selected, string root)
        {
            return AddSteam(selected, root, automatic: false);
        }

        internal Game ImportSteamWithInstance(SteamTitle title, string root, LaunchProfile instance)
        {
            return AddSteam(new[] { title }, root, automatic: false, instance: instance).Single();
        }

        internal bool SyncSteam(SteamScan scan, string root)
        {
            bool renamed = RepairSteamNames(scan.Titles);
            bool added = AddSteam(scan.Titles, root, automatic: true).Count > 0;
            var installed = new HashSet<uint>(scan.Titles.Select(t => t.AppId));
            foreach (var game in Games.Where(g => g.SteamId != 0))
            {
                if (installed.Contains(game.SteamId)) game.SetInstallation(true);
                else if (scan.Unreadable == 0) game.SetInstallation(false);
            }
            return added || renamed;
        }

        internal bool NeedsSteamNameRepair => Games.Any(game => game.SteamId != 0 &&
            (game.Settings.SteamNameNeedsRefresh || SteamLibrary.IsPlaceholderName(game.Name, game.SteamId)));
        internal bool NeedsSteamInstallDirectoryRepair => Games.Any(game => game.SteamId != 0 && game.Settings.SteamInstallDirectory == null);

        internal bool RepairSteamNames(IEnumerable<SteamTitle> titles)
        {
            if (LoadError != null) return false;
            var names = new Dictionary<uint, SteamTitle>();
            foreach (var title in titles)
                if (!names.ContainsKey(title.AppId)) names.Add(title.AppId, title);
            var updates = new Dictionary<Game, GameSettings>();
            foreach (var game in Games.Where(game => game.SteamId != 0))
            {
                if (!names.TryGetValue(game.SteamId, out SteamTitle title)) continue;
                bool repairName = (game.Settings.SteamNameNeedsRefresh || SteamLibrary.IsPlaceholderName(game.Name, game.SteamId)) &&
                    !SteamLibrary.IsPlaceholderName(title.Name, game.SteamId) &&
                    (game.Name != title.Name || game.Settings.SteamNameNeedsRefresh != title.NameNeedsRefresh);
                string installDirectory = string.Equals(game.Settings.SteamInstallDirectory, title.Directory, StringComparison.OrdinalIgnoreCase)
                    ? null : ImportPath(title.Directory);
                bool repairDirectory = installDirectory != null && !string.Equals(game.Settings.SteamInstallDirectory, installDirectory, StringComparison.OrdinalIgnoreCase);
                if (!repairName && !repairDirectory) continue;
                var settings = game.Settings.Copy();
                if (repairName) { settings.Name = title.Name; settings.SteamNameNeedsRefresh = title.NameNeedsRefresh; }
                if (repairDirectory) settings.SteamInstallDirectory = installDirectory;
                updates.Add(game, settings);
            }
            if (updates.Count == 0) return false;
            var byId = updates.Values.ToDictionary(settings => settings.Id);
            var existingIds = new HashSet<string>(saved.Select(entry => entry.Id));
            WriteEntries(saved.Select(entry => byId.TryGetValue(entry.Id, out GameSettings updated) ? updated : entry)
                .Concat(byId.Values.Where(entry => !existingIds.Contains(entry.Id))).ToList());
            foreach (var update in updates) update.Key.Apply(update.Value, PictureLoader(update.Value.Picture));
            return true;
        }

        private List<Game> AddSteam(IEnumerable<SteamTitle> selected, string root, bool automatic, LaunchProfile instance = null)
        {
            if (LoadError != null) throw new InvalidOperationException(LoadError);
            var additions = new List<Game>();
            if (automatic)
            {
                var ignored = new HashSet<uint>(saved.Where(s => s.Removed && !s.RestoreOnSync && s.SteamAppId != 0).Select(s => s.SteamAppId));
                selected = selected.Where(title => !ignored.Contains(title.AppId));
            }
            var choices = NewSteamTitles(selected);
            if (choices.Length == 0) return additions;
            var stockApps = Game.Library(root, ArtworkCacheDirectory).Where(g => g.SteamId != 0).ToDictionary(g => g.SteamId);
            var removed = new HashSet<string>(saved.Where(s => s.Removed && !s.RestoreOnSync).Select(s => s.Id));
            foreach (var title in choices)
            {
                Game stock;
                stockApps.TryGetValue(title.AppId, out stock);
                var settings = stock == null ? new GameSettings { Id = "steam-" + title.AppId, Name = title.Name,
                    SteamAppId = title.AppId, SteamNameNeedsRefresh = title.NameNeedsRefresh } : stock.Settings;
                settings.SteamInstallDirectory = ImportPath(title.Directory);
                if (instance != null)
                {
                    settings.Profiles = new List<LaunchProfile> { instance.Copy() };
                    ValidateProfiles(settings, null);
                }
                if (automatic && removed.Contains(settings.Id)) continue;
                var game = stock ?? Game.SteamGame(settings, root, ArtworkCacheDirectory);
                game.Apply(settings, null);
                additions.Add(game);
            }
            if (additions.Count > 0)
            {
                var addedIds = new HashSet<string>(additions.Select(game => game.Id));
                var entries = new List<GameSettings>(saved.Count + additions.Count);
                foreach (var previous in saved)
                    if (!addedIds.Contains(previous.Id)) entries.Add(previous);
                foreach (var game in additions) entries.Add(game.Settings);
                WriteEntries(entries);
                Games.AddRange(additions);
            }
            return additions;
        }

        internal ImportCandidate[] NewApps(IEnumerable<ImportCandidate> candidates, IEnumerable<string> additionalExecutables = null)
        {
            var targets = new HashSet<string>(Games.Select(g => g.Target), StringComparer.OrdinalIgnoreCase);
            var remaining = candidates.Where(candidate => !targets.Contains(candidate.Target)).ToArray();
            if (remaining.Length == 0) return Array.Empty<ImportCandidate>();
            var executables = ImportedExecutablePaths(Games);
            if (additionalExecutables != null) executables.UnionWith(additionalExecutables.Select(ImportPath).Where(path => path != null));
            var steamDirectories = Games.Where(game => game.SteamId != 0).Select(game => ImportPath(game.Settings.SteamInstallDirectory))
                .Where(path => path != null).Select(path => path + "\\").ToArray();
            return remaining.Where(c =>
                {
                    string executable = ImportPath(c.Executable);
                    if (executable == null || targets.Contains(c.Target) || executables.Contains(executable)) return false;
                    if (c.SteamAppId == 0 && steamDirectories.Any(path => executable.StartsWith(path, StringComparison.OrdinalIgnoreCase))) return false;
                    if (c.SteamAppId != 0 && HasExecutableIn(executables, c.InstallDirectory)) return false;
                    executables.Add(executable);
                    targets.Add(c.Target);
                    return true;
                })
                .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        }

        internal List<Game> ImportApps(IEnumerable<ImportCandidate> choices)
        {
            return AddApps(choices, automatic: false);
        }

        internal Game ImportAppWithInstance(ImportCandidate app, LaunchProfile instance)
        {
            return AddApps(new[] { app }, automatic: false, instance: instance).Single();
        }

        internal bool SyncEpic(List<ImportCandidate> choices, bool complete)
        {
            bool added = AddApps(choices, automatic: true).Count > 0;
            var installed = new HashSet<string>(choices.Select(item => item.Uri), StringComparer.OrdinalIgnoreCase);
            foreach (var game in Games.Where(g => g.Settings.EpicUri != null))
            {
                if (installed.Contains(game.Settings.EpicUri)) game.SetInstallation(true);
                else if (complete) game.SetInstallation(false);
            }
            return added;
        }

        private List<Game> AddApps(IEnumerable<ImportCandidate> choices, bool automatic, LaunchProfile instance = null)
        {
            if (LoadError != null) throw new InvalidOperationException(LoadError);
            var additions = new List<Game>();
            if (!(choices is ICollection<ImportCandidate>)) choices = choices.ToList();
            var moved = automatic ? FindMovedEpicApps(choices) : new Dictionary<Game, GameSettings>();
            var candidates = NewApps(choices, moved.Values.Select(settings => settings.Executable));
            if (candidates.Length == 0 && moved.Count == 0) return additions;
            var entries = new List<GameSettings>(saved);
            var removedEpic = saved.Where(s => s.Removed && s.EpicUri != null)
                .ToLookup(s => s.EpicUri, StringComparer.OrdinalIgnoreCase);
            var stockApps = candidates.Any(c => c.SteamAppId != 0)
                ? Game.Library(artworkCache: ArtworkCacheDirectory).Where(g => g.SteamId != 0).ToDictionary(g => g.SteamId) : null;
            string steamRoot = null;
            foreach (var item in candidates)
            {
                var removed = item.Uri == null ? null : removedEpic[item.Uri].FirstOrDefault();
                if (automatic && removed != null && !removed.RestoreOnSync) continue;
                var settings = new GameSettings { Id = (item.Uri == null ? "user-" : "epic-") + Guid.NewGuid().ToString("N"),
                    Name = item.Name, Executable = item.Executable, EpicUri = item.Uri,
                    EpicArguments = item.Uri == null ? null : item.Arguments,
                    Arguments = item.Uri == null && item.SteamAppId == 0 ? item.Arguments : null,
                    WorkingDirectory = item.Uri == null && item.SteamAppId == 0 ? item.WorkingDirectory : null };
                if (removed != null)
                {
                    settings.Id = removed.Id;
                    entries.RemoveAll(s => s.Id == settings.Id);
                }
                Game game;
                if (item.SteamAppId != 0)
                {
                    if (stockApps.TryGetValue(item.SteamAppId, out game)) settings = game.Settings;
                    else
                    {
                        settings.SteamAppId = item.SteamAppId;
                        settings.Id = "steam-" + item.SteamAppId;
                        settings.Executable = null;
                        game = Game.SteamGame(settings, steamRoot ?? (steamRoot = SteamLibrary.Locate()), ArtworkCacheDirectory);
                    }
                    settings.SteamInstallDirectory = ImportPath(item.InstallDirectory);
                    entries.RemoveAll(s => s.Id == settings.Id);
                }
                else game = item.Uri == null ? Game.CustomGame(settings) : Game.EpicGame(settings);
                if (instance != null)
                {
                    settings.Profiles = new List<LaunchProfile> { instance.Copy() };
                    ValidateProfiles(settings, null);
                }
                game.Apply(settings, null);
                entries.Add(settings);
                additions.Add(game);
            }
            foreach (var settings in moved.Values)
                entries[entries.FindIndex(s => s.Id == settings.Id)] = settings;
            if (additions.Count > 0 || moved.Count > 0)
            {
                WriteEntries(entries);
                Games.AddRange(additions);
                foreach (var update in moved) update.Key.Apply(update.Value, PictureLoader(update.Value.Picture));
            }
            return additions;
        }

        private Dictionary<Game, GameSettings> FindMovedEpicApps(IEnumerable<ImportCandidate> choices)
        {
            var current = choices.ToLookup(item => item.Uri, StringComparer.OrdinalIgnoreCase);
            var updates = new Dictionary<Game, GameSettings>();
            foreach (var game in Games.Where(g => g.Settings.EpicUri != null))
            {
                var previous = game.Settings;
                var matches = current[previous.EpicUri];
                var item = matches.FirstOrDefault(c => string.Equals(c.Executable, previous.Executable, StringComparison.OrdinalIgnoreCase))
                    ?? matches.FirstOrDefault();
                if (item == null || (string.Equals(previous.Executable, item.Executable, StringComparison.OrdinalIgnoreCase) &&
                    previous.EpicArguments == item.Arguments)) continue;
                var settings = previous.Copy();
                settings.Executable = item.Executable;
                settings.EpicArguments = item.Arguments;
                updates.Add(game, settings);
            }
            return updates;
        }

        internal void RestoreRemovedOnSync(bool steam, bool epic)
        {
            if (!steam && !epic) return;
            if (LoadError != null) throw new InvalidOperationException(LoadError);
            var entries = new List<GameSettings>(saved);
            bool changed = false;
            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (!entry.Removed || entry.RestoreOnSync ||
                    !((steam && entry.SteamAppId != 0) || (epic && entry.EpicUri != null))) continue;
                // Keep the old ID, so restoring a game also reconnects its play history.
                var restored = entry.Copy();
                restored.RestoreOnSync = true;
                entries[i] = restored;
                changed = true;
            }
            if (changed) WriteEntries(entries);
        }

        internal sealed class Removal
        {
            internal Game App;
            internal GameSettings Settings;
            internal int Index;
            internal bool Finished;
        }

        internal void Remove(Game game) => RemoveCore(game, false);

        internal Removal RemoveForUndo(Game game) => RemoveCore(game, true);

        private Removal RemoveCore(Game game, bool keepArtwork)
        {
            if (LoadError != null) throw new InvalidOperationException(LoadError);
            var source = game.IsWebsite ? websites : saved;
            var removal = new Removal { App = game, Settings = game.Settings.Copy(), Index = source.FindIndex(s => s.Id == game.Id) };
            var entries = source.Where(s => s.Id != game.Id).ToList();
            if (!game.IsWebsite && !game.Custom)
                entries.Add(new GameSettings { Id = game.Id, Name = game.Name, Removed = true,
                    SteamAppId = game.SteamId, EpicUri = game.Settings.EpicUri });
            WriteEntries(entries, game.IsWebsite);
            Games.Remove(game);
            if (!keepArtwork)
            {
                DiscardUnusedPicture(game.Settings.Picture);
                DiscardFile(BackgroundArtworkPath(game.Id));
            }
            return removal;
        }

        internal void RestoreRemoval(Removal removal)
        {
            if (LoadError != null) throw new InvalidOperationException(LoadError);
            if (removal.Finished) throw new InvalidOperationException("This removal has already expired.");
            var game = removal.App;
            if (Games.Any(other => other.Id == game.Id || string.Equals(other.Target, game.Target, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("This app or its replacement is already in the library.");
            var entries = (game.IsWebsite ? websites : saved).Where(s => s.Id != game.Id).ToList();
            entries.Insert(removal.Index < 0 ? entries.Count : Math.Min(removal.Index, entries.Count), removal.Settings);
            WriteEntries(entries, game.IsWebsite);
            game.Apply(removal.Settings, PictureLoader(removal.Settings.Picture));
            Games.Add(game);
            removal.Finished = true;
        }

        internal void DiscardRemoval(Removal removal)
        {
            if (removal.Finished) return;
            removal.Finished = true;
            DiscardUnusedPicture(removal.Settings.Picture);
            if (!Games.Any(game => game.Id == removal.App.Id)) DiscardFile(BackgroundArtworkPath(removal.App.Id));
        }

        private void DiscardUnusedPicture(string picture)
        {
            if (picture != null && !saved.Concat(websites).Any(entry => entry.Picture == picture)) DiscardFile(PicturePath(picture));
        }

        private bool importingProfiles;

        // Profile imports only append games or replace settings. Keep those changes visible
        // for duplicate checks, then commit the catalog once before returning to the UI.
        internal void ImportProfiles(Action import)
        {
            if (importingProfiles) throw new InvalidOperationException("An import is already in progress.");
            var originalEntries = saved;
            var settings = Games.Select(game => game.Settings).ToArray();
            try
            {
                importingProfiles = true;
                import();
                importingProfiles = false;
                if (!ReferenceEquals(saved, originalEntries)) WriteEntries(saved);
            }
            catch
            {
                saved = originalEntries;
                Games.RemoveRange(settings.Length, Games.Count - settings.Length);
                for (int i = 0; i < settings.Length; i++)
                    if (!ReferenceEquals(Games[i].Settings, settings[i]))
                        Games[i].Apply(settings[i], PictureLoader(settings[i].Picture));
                throw;
            }
            finally { importingProfiles = false; }
        }

        private void WriteEntries(List<GameSettings> entries, bool website = false)
        {
            if (importingProfiles && !website) { saved = entries; return; }
            Directory.CreateDirectory(directory);
            string target = website ? WebsitesFile : FileName;
            string temp = target + ".tmp";
            try
            {
                using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                { Serializer().WriteObject(output, entries); output.Flush(true); }
                if (File.Exists(target)) File.Replace(temp, target, null);
                else File.Move(temp, target);
                if (website) websites = entries;
                else saved = entries;
            }
            finally { DiscardFile(temp); }
        }

        private static void DiscardFile(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
