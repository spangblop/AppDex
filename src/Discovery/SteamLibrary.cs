using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace GameShelf
{
    [DataContract]
    internal sealed class SteamTitle : INotifyPropertyChanged
    {
        [DataMember(Name = "appid")] public uint AppId { get; set; }
        [DataMember(Name = "name")] public string Name { get; set; }
        public string Directory { get; set; }
        internal bool NameNeedsRefresh { get; set; }
        internal ImportCandidate Candidate { get; set; }
        private bool selected;
        public event PropertyChangedEventHandler PropertyChanged;
        public bool Selected
        {
            get { return selected; }
            set
            {
                if (selected == value) return;
                selected = value;
                var notify = PropertyChanged;
                if (notify != null) notify(this, new PropertyChangedEventArgs("Selected"));
            }
        }
    }

    internal sealed class SteamScan
    {
        public List<SteamTitle> Titles = new List<SteamTitle>();
        public int Unreadable;

        internal List<SteamTitle> InstalledForAccount(IEnumerable<SteamTitle> owned)
        {
            var names = owned.GroupBy(title => title.AppId).ToDictionary(group => group.Key, group => group.First().Name);
            return Titles.Where(title => names.ContainsKey(title.AppId)).Select(title =>
            {
                if (title.NameNeedsRefresh && !SteamLibrary.IsPlaceholderName(names[title.AppId], title.AppId))
                {
                    title.Name = names[title.AppId];
                    title.NameNeedsRefresh = false;
                }
                return title;
            }).ToList();
        }
    }

    internal static class SteamLibrary
    {
        public static string Locate()
        {
            return SteamLocation.Read(SteamLocation.PreferencesFile).FindClient();
        }

        private static readonly Regex Tokens = new Regex(@"""(?:\\.|[^""\\])*""|//[^\r\n]*|[{}]|[^\s{}""]+", RegexOptions.Compiled);

        // Both libraryfolders.vdf and app manifests use Valve's text KeyValues format.
        private static Dictionary<string, object> Parse(string text)
        {
            var root = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            var stack = new Stack<Dictionary<string, object>>();
            stack.Push(root);
            string key = null;
            // NextMatch lets the previous token go, even for a large localconfig.vdf.
            for (Match match = Tokens.Match(text); match.Success; match = match.NextMatch())
            {
                string token = match.Value;
                if (token.StartsWith("//", StringComparison.Ordinal)) continue;
                if (token == "{")
                {
                    if (key == null) throw new InvalidDataException("Missing Steam section name.");
                    var child = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                    stack.Peek()[key] = child;
                    stack.Push(child);
                    key = null;
                }
                else if (token == "}")
                {
                    if (key != null || stack.Count == 1) throw new InvalidDataException("Invalid Steam section.");
                    stack.Pop();
                }
                else
                {
                    if (token[0] == '"')
                    {
                        token = token.Substring(1, token.Length - 2);
                        if (token.IndexOf('\\') >= 0) token = Regex.Replace(token, @"\\([""\\])", "$1");
                    }
                    if (key == null) key = token;
                    else { stack.Peek()[key] = token; key = null; }
                }
            }
            if (key != null || stack.Count != 1) throw new InvalidDataException("Incomplete Steam file.");
            return root;
        }

        private static T Value<T>(Dictionary<string, object> node, string key) where T : class
        {
            object value;
            return node != null && node.TryGetValue(key, out value) ? value as T : null;
        }

        private static Dictionary<string, object> Section(string file, string name)
        {
            using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream, Encoding.UTF8, true))
                return Value<Dictionary<string, object>>(Parse(reader.ReadToEnd()), name)
                    ?? throw new InvalidDataException("Missing " + name + " section.");
        }

        private static bool IsFileError(Exception e)
        {
            return e is IOException || e is InvalidDataException || e is UnauthorizedAccessException ||
                e is SecurityException || e is ArgumentException || e is NotSupportedException;
        }

        private static readonly ManifestCache<Dictionary<uint, long>> playtimeByPath = new ManifestCache<Dictionary<uint, long>>();
        private static readonly Dictionary<uint, long> emptyPlaytimes = new Dictionary<uint, long>();

        internal static Dictionary<uint, long> ReadPlaytimes(string steamRoot)
        {
            if (string.IsNullOrEmpty(steamRoot)) return emptyPlaytimes;
            try
            {
                uint account = ActiveSteamAccount(steamRoot);
                if (account == 0) return emptyPlaytimes;
                string file = Path.Combine(steamRoot, "userdata", account.ToString(CultureInfo.InvariantCulture), "config", "localconfig.vdf");
                return playtimeByPath.Read(file, ReadPlaytimeConfig);
            }
            catch (Exception error) when (IsFileError(error)) { return emptyPlaytimes; }
        }

        private static uint ActiveSteamAccount(string steamRoot)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam\ActiveProcess"))
                    if (key?.GetValue("ActiveUser") is int active && active != 0) return unchecked((uint)active);
            }
            catch (Exception error) when (IsFileError(error)) { }

            try
            {
                const ulong steamIdBase = 76561197960265728UL;
                var accounts = Section(Path.Combine(steamRoot, "config", "loginusers.vdf"), "users");
                var candidates = new List<(uint Account, bool MostRecent, long Timestamp)>();
                foreach (var entry in accounts)
                {
                    if (!ulong.TryParse(entry.Key, NumberStyles.None, CultureInfo.InvariantCulture, out ulong id) ||
                        id <= steamIdBase || id - steamIdBase > uint.MaxValue ||
                        !(entry.Value is Dictionary<string, object> details)) continue;
                    long.TryParse(Value<string>(details, "Timestamp"), NumberStyles.None, CultureInfo.InvariantCulture, out long timestamp);
                    candidates.Add(((uint)(id - steamIdBase), Value<string>(details, "MostRecent") == "1", timestamp));
                }
                var recent = candidates.Where(item => item.MostRecent).ToArray();
                if (recent.Length == 1) return recent[0].Account;
                var ordered = candidates.OrderByDescending(item => item.Timestamp).ToArray();
                if (ordered.Length == 1 || ordered.Length > 1 && ordered[0].Timestamp > ordered[1].Timestamp) return ordered[0].Account;
            }
            catch (Exception error) when (IsFileError(error)) { }

            // Without an identifiable account, only use a single unambiguous local profile.
            var local = new List<uint>();
            foreach (string folder in Directory.GetDirectories(Path.Combine(steamRoot, "userdata")))
                if (uint.TryParse(Path.GetFileName(folder), out uint account) && account != 0 &&
                    File.Exists(Path.Combine(folder, "config", "localconfig.vdf"))) local.Add(account);
            return local.Count == 1 ? local[0] : 0;
        }

        private static Dictionary<uint, long> ReadPlaytimeConfig(string file)
        {
            var config = Section(file, "UserLocalConfigStore");
            var software = Value<Dictionary<string, object>>(config, "Software");
            var valve = Value<Dictionary<string, object>>(software, "Valve");
            var steam = Value<Dictionary<string, object>>(valve, "Steam");
            var apps = Value<Dictionary<string, object>>(steam, "apps");
            var result = new Dictionary<uint, long>();
            if (apps == null) return result;
            foreach (var app in apps)
            {
                if (!uint.TryParse(app.Key, NumberStyles.None, CultureInfo.InvariantCulture, out uint id) || id == 0 ||
                    !long.TryParse(Value<string>(app.Value as Dictionary<string, object>, "Playtime"), NumberStyles.None,
                        CultureInfo.InvariantCulture, out long minutes) || minutes < 0 || minutes > long.MaxValue / TimeSpan.TicksPerMinute) continue;
                result[id] = minutes * TimeSpan.TicksPerMinute;
            }
            return result;
        }

        private static readonly ManifestCache<string[]> libraryRoots = new ManifestCache<string[]>();

        private static string[] ReadLibraryRoots(string file)
        {
            var paths = new List<string>();
            foreach (var row in Section(file, "libraryfolders"))
            {
                if (!uint.TryParse(row.Key, out _)) continue;
                string path = row.Value as string ?? Value<string>(row.Value as Dictionary<string, object>, "path");
                paths.Add(path);
            }
            return paths.ToArray();
        }

        private static string[] LibraryFolders(string root)
        {
            foreach (string directory in new[] { "steamapps", "config" })
            {
                try { return libraryRoots.Read(Path.Combine(root, directory, "libraryfolders.vdf"), ReadLibraryRoots); }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
            }
            return Array.Empty<string>();
        }

        public static SteamScan Installed(string steamRoot)
        {
            return ScanInstalled(steamRoot, null);
        }

        internal static SteamTitle FindInstalled(uint appId)
        {
            var location = SteamLocation.Read(SteamLocation.PreferencesFile);
            string client = location.FindClient();
            if (client == null && string.IsNullOrWhiteSpace(location.LibraryFolder)) return null;
            return ScanInstalled(client, location.LibraryFolder, appId).Titles.FirstOrDefault(title => title.AppId == appId);
        }

        internal static bool IsPlaceholderName(string name, uint appId)
        {
            if (string.IsNullOrWhiteSpace(name)) return true;
            name = name.Trim();
            if (name.StartsWith("appid_", StringComparison.OrdinalIgnoreCase)) name = name.Substring(6);
            else if (name.StartsWith("Steam app ", StringComparison.OrdinalIgnoreCase)) name = name.Substring(10);
            else if (name[0] < '0' || name[0] > '9') return false;
            return name == appId.ToString(CultureInfo.InvariantCulture);
        }

        private static string InstalledFolderName(string directory, uint appId)
        {
            if (IsPlaceholderName(directory, appId)) return "Steam app " + appId;
            string name = directory.Replace('_', ' ').Trim();
            return name == name.ToLowerInvariant() ? CultureInfo.InvariantCulture.TextInfo.ToTitleCase(name) : name;
        }

        private static readonly ManifestCache<(string Name, string Directory, string Id, string Flags)> manifestsByPath =
            new ManifestCache<(string, string, string, string)>();

        private static (string, string, string, string) ReadSteamManifest(string file)
        {
            var info = Section(file, "AppState");
            return (Value<string>(info, "name"), Value<string>(info, "installdir"),
                Value<string>(info, "appid"), Value<string>(info, "StateFlags"));
        }

        internal static SteamScan ScanInstalled(string steamRoot, string additionalLibrary, uint? onlyApp = null)
        {
            steamRoot = steamRoot ?? additionalLibrary;
            if (string.IsNullOrEmpty(steamRoot)) throw new DirectoryNotFoundException("Choose your Steam installation or library folder to find installed apps.");
            var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { steamRoot };
            if (!string.IsNullOrEmpty(additionalLibrary)) folders.Add(additionalLibrary);
            var result = new SteamScan();
            try
            {
                foreach (var path in LibraryFolders(steamRoot))
                {
                    if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path))
                        throw new InvalidDataException("Invalid Steam library folder.");
                    folders.Add(Path.GetFullPath(path));
                }
            }
            catch (Exception e) when (IsFileError(e)) { result.Unreadable++; }

            var ids = new HashSet<uint>();
            string pattern = onlyApp.HasValue ? "appmanifest_" + onlyApp.Value.ToString(CultureInfo.InvariantCulture) + ".acf" : "appmanifest_*.acf";
            foreach (string folder in folders)
            {
                string apps = Path.Combine(folder, "steamapps");
                string[] manifests;
                try { manifests = Directory.GetFiles(apps, pattern); }
                catch (Exception e) when (IsFileError(e)) { result.Unreadable++; continue; }
                foreach (string manifest in manifests)
                {
                    try
                    {
                        var info = manifestsByPath.Read(manifest, ReadSteamManifest);
                        uint id;
                        string name = info.Name, dir = info.Directory;
                        if (!uint.TryParse(info.Id, out id) ||
                            id == 0 || !string.Equals(Path.GetFileName(manifest), "appmanifest_" + id + ".acf", StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("Invalid Steam app manifest.");
                        if (id == 228980) continue;
                        uint flags;
                        if (!uint.TryParse(info.Flags, out flags))
                            throw new InvalidDataException("Invalid Steam install state.");
                        if ((flags & 1) != 0 || (flags & 4) == 0) continue;
                        if (string.IsNullOrWhiteSpace(dir) || dir != Path.GetFileName(dir) || dir == "." || dir == "..")
                            throw new InvalidDataException("Invalid Steam install directory.");
                        string install = Path.Combine(apps, "common", dir);
                        try { if ((File.GetAttributes(install) & FileAttributes.Directory) == 0) continue; }
                        catch (FileNotFoundException) { continue; }
                        catch (DirectoryNotFoundException) { continue; }
                        bool fallback = IsPlaceholderName(name, id);
                        if (ids.Add(id)) result.Titles.Add(new SteamTitle { AppId = id,
                            Name = fallback ? InstalledFolderName(dir, id) : name, Directory = install, NameNeedsRefresh = fallback });
                        if (onlyApp == id) return result;
                    }
                    catch (Exception e) when (IsFileError(e)) { result.Unreadable++; }
                }
            }
            return result;
        }

        private static readonly string[] coverFiles =
            (from type in new[] { "library_header", "library_header_2x", "header", "library_hero", "library_capsule", "library_600x900" }
             from extension in new[] { ".jpg", ".png", ".jpeg" }
             select type + extension).ToArray();

        public static ImageSource Artwork(string root, uint id, string artworkCache = null, int bound = 720)
        {
            if (root != null)
            {
                try
                {
                    string cache = Path.Combine(root, "appcache", "librarycache");
                    string number = id.ToString(CultureInfo.InvariantCulture);
                    string dir = Path.Combine(cache, number);
                    var files = Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                        .ToLookup(Path.GetFileName, StringComparer.OrdinalIgnoreCase) : null;
                    foreach (string filename in coverFiles)
                    {
                        if (files != null)
                            foreach (string image in files[filename])
                            {
                                var cover = TryReadArtwork(image, bound);
                                if (cover != null) return cover;
                            }
                        var legacy = TryReadArtwork(Path.Combine(cache, number + "_" + filename), bound);
                        if (legacy != null) return legacy;
                    }
                }
                catch (Exception e) when (IsFileError(e) || e is FormatException) { }
            }
            return artworkCache == null ? null : TryReadArtwork(CachedArtworkFile(artworkCache, id), bound);
        }

        private static BitmapSource TryReadArtwork(string path, int bound)
        {
            try { return File.Exists(path) ? GameCatalog.ReadSizedPicture(path, bound) : null; }
            catch (Exception e) when (IsFileError(e) || e is FormatException) { return null; }
        }

        private static string CachedArtworkFile(string folder, uint id) => Path.Combine(folder, id.ToString(CultureInfo.InvariantCulture) + ".png");

        internal static async Task<BitmapSource> FindMissingArtwork(uint id, string cache)
        {
            var cover = await DownloadArtwork(id, 720).ConfigureAwait(false);
            if (cover == null) return null;
            string destination = CachedArtworkFile(cache, id);
            string staging = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(cache);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(cover));
                using (var output = File.Open(staging, FileMode.CreateNew, FileAccess.Write)) encoder.Save(output);
                if (File.Exists(destination)) File.Replace(staging, destination, null);
                else File.Move(staging, destination);
            }
            catch (Exception e) when (IsFileError(e)) { }
            finally { try { File.Delete(staging); } catch (Exception e) when (IsFileError(e)) { } }
            return cover;
        }

        private static readonly Lazy<HttpClient> artworkClient = new Lazy<HttpClient>(() =>
            new HttpClient(new HttpClientHandler { UseCookies = false })
            { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 4 * 1024 * 1024 });

        private static async Task<BitmapSource> DownloadArtwork(uint id, int bound)
        {
            string app = id.ToString(CultureInfo.InvariantCulture);
            var client = artworkClient.Value;
            foreach (string url in new[] {
                "https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/" + app + "/header.jpg",
                "https://cdn.cloudflare.steamstatic.com/steam/apps/" + app + "/header.jpg",
                "https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/" + app + "/library_hero.jpg" })
            {
                try
                {
                    byte[] bytes = await client.GetByteArrayAsync(url).ConfigureAwait(false);
                    using (var stream = new MemoryStream(bytes)) return GameCatalog.ReadSizedPicture(stream, bound);
                }
                catch (Exception e) when (e is HttpRequestException || e is TaskCanceledException || IsFileError(e) || e is FormatException) { }
            }
            return null;
        }

        internal static async Task<BitmapSource> RefreshArtwork(uint id)
        {
            return await DownloadArtwork(id, 1280).ConfigureAwait(false) ?? Artwork(Locate(), id) as BitmapSource ??
                throw new IOException("Steam artwork is unavailable for this app.");
        }

        [DataContract]
        internal sealed class ArtworkTitle
        {
            [DataMember(Name = "id")] public uint AppId { get; set; }
            [DataMember(Name = "name")] public string Name { get; set; }
        }

        [DataContract]
        private sealed class ArtworkSearchResults
        {
            [DataMember(Name = "items")] public ArtworkTitle[] Items { get; set; }
        }

        internal static ArtworkTitle[] ReadArtworkSearch(Stream stream)
        {
            var results = (ArtworkSearchResults)new DataContractJsonSerializer(typeof(ArtworkSearchResults)).ReadObject(stream);
            return (results?.Items ?? Array.Empty<ArtworkTitle>()).Where(item => item != null && item.AppId != 0 &&
                !string.IsNullOrWhiteSpace(item.Name)).GroupBy(item => item.AppId).Select(group => group.First()).Take(12).ToArray();
        }

        internal static async Task<ArtworkTitle[]> SearchArtwork(string query)
        {
            if (string.IsNullOrWhiteSpace(query)) return Array.Empty<ArtworkTitle>();
            string endpoint = "https://store.steampowered.com/api/storesearch/?l=english&cc=US&term=" + Uri.EscapeDataString(query.Trim());
            byte[] response = await artworkClient.Value.GetByteArrayAsync(endpoint).ConfigureAwait(false);
            using (var stream = new MemoryStream(response)) return ReadArtworkSearch(stream);
        }

        internal sealed class ArtworkChoice
        {
            internal string Name;
            internal BitmapSource Artwork;
        }

        internal static async Task<ArtworkChoice[]> ArtworkChoices(uint appId)
        {
            var variants = new[] { (Name: "Landscape", File: "header.jpg"), (Name: "Portrait", File: "library_600x900.jpg"),
                (Name: "Wide hero", File: "library_hero.jpg") };
            var results = await Task.WhenAll(variants.Select(async variant =>
            {
                string app = appId.ToString(CultureInfo.InvariantCulture);
                foreach (string root in new[] { "https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/",
                    "https://cdn.cloudflare.steamstatic.com/steam/apps/" })
                {
                    try
                    {
                        byte[] data = await artworkClient.Value.GetByteArrayAsync(root + app + "/" + variant.File).ConfigureAwait(false);
                        using (var stream = new MemoryStream(data)) return new ArtworkChoice {
                            Name = variant.Name, Artwork = GameCatalog.ReadSizedPicture(stream, 1280) };
                    }
                    catch (Exception e) when (e is HttpRequestException || e is TaskCanceledException || IsFileError(e) || e is FormatException) { }
                }
                return null;
            })).ConfigureAwait(false);
            return results.Where(choice => choice != null).ToArray();
        }

        public static string ActiveUser()
        {
            try
            {
                object value = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam\ActiveProcess", "ActiveUser", null);
                if (value is int && (int)value != 0) return (76561197960265728UL + unchecked((uint)(int)value)).ToString(CultureInfo.InvariantCulture);
            }
            catch (Exception e) when (IsFileError(e)) { }
            return "";
        }

        internal static List<RunningGame> Running(Dictionary<string, string> tracked, string client)
        {
            var result = new List<RunningGame>();
            if (tracked.Count == 0 || client == null) return result;
            try
            {
                using (var steam = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                using (var apps = steam == null ? null : steam.OpenSubKey("Apps"))
                {
                    if (steam == null) return result;
                    var active = new HashSet<string>();
                    object foreground = steam.GetValue("RunningAppID");
                    if (foreground is int) active.Add(unchecked((uint)(int)foreground).ToString(CultureInfo.InvariantCulture));
                    if (apps != null)
                        foreach (string key in apps.GetSubKeyNames())
                        {
                            if (!tracked.ContainsKey(key) || active.Contains(key)) continue;
                            using (var app = apps.OpenSubKey(key))
                                if (app != null && object.Equals(app.GetValue("Running"), 1)) active.Add(key);
                        }
                    foreach (string id in active.Where(tracked.ContainsKey))
                        result.Add(new RunningGame { GameId = tracked[id], Instance = client + "/" + id });
                }
            }
            catch (Exception e) when (IsFileError(e)) { }
            return result;
        }

        [DataContract] private sealed class Envelope { [DataMember(Name = "response")] public Owned Response { get; set; } }
        [DataContract] private sealed class Owned
        {
            [DataMember(Name = "game_count")] public int? Count { get; set; }
            [DataMember(Name = "games")] public SteamTitle[] Games { get; set; }
        }

        internal static SteamTitle[] ReadOwned(Stream stream)
        {
            var envelope = (Envelope)new DataContractJsonSerializer(typeof(Envelope)).ReadObject(stream);
            var data = envelope == null ? null : envelope.Response;
            if (data == null || !data.Count.HasValue) throw new InvalidDataException("Steam did not share this library. Check the SteamID and use that account’s personal Web API key.");
            if (data.Count > 0 && data.Games == null) throw new InvalidDataException("Steam returned an incomplete app list. Try again.");
            return (data.Games ?? new SteamTitle[0]).Where(g => g != null && g.AppId > 0 && !string.IsNullOrWhiteSpace(g.Name))
                .GroupBy(g => g.AppId).Select(g => g.First()).ToArray();
        }

        public static async Task<SteamTitle[]> OwnedGames(string user, string key, CancellationToken cancel)
        {
            if (!Regex.IsMatch(user, @"\A[0-9]{17}\z")) throw new ArgumentException("Enter your 17-digit SteamID.");
            if (!Regex.IsMatch(key, @"\A[0-9a-fA-F]{32}\z")) throw new ArgumentException("Enter your personal Steam Web API key.");
            string json = "{\"steamid\":\"" + user + "\",\"include_appinfo\":true,\"include_played_free_games\":true,\"skip_unvetted_apps\":false}";
            string endpoint = "https://api.steampowered.com/IPlayerService/GetOwnedGames/v1/?format=json&input_json=" + Uri.EscapeDataString(json);
            using (var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(25) })
            using (var request = new HttpRequestMessage(HttpMethod.Get, endpoint))
            {
                request.Headers.Add("x-webapi-key", key);
                using (var response = await client.SendAsync(request, cancel).ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode) throw new HttpRequestException("Steam returned HTTP " + (int)response.StatusCode + ". Check the key and try again.");
                    using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false)) return ReadOwned(stream);
                }
            }
        }
    }
}
