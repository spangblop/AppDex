using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security;
using System.Text;
using Microsoft.Win32;

namespace GameShelf
{
    internal sealed class ImportCandidate
    {
        internal string Name, Executable, Uri, Arguments, InstallDirectory, WorkingDirectory;
        internal uint SteamAppId;
        internal string Target { get { return SteamAppId == 0 ? Uri ?? Executable : "steam://rungameid/" + SteamAppId; } }
    }

    // Cache parsed metadata only. Each scan still checks the actual installation.
    internal sealed class ManifestCache<T>
    {
        private readonly Dictionary<string, (DateTime Modified, long Length, DateTime ReadAt, T Value)> entries =
            new Dictionary<string, (DateTime, long, DateTime, T)>(StringComparer.OrdinalIgnoreCase);

        internal T Read(string path, Func<string, T> parse, Predicate<T> canCache = null)
        {
            var file = new FileInfo(path);
            long length = file.Length;
            DateTime modified = file.LastWriteTimeUtc, now = DateTime.UtcNow;
            lock (entries)
            {
                if (entries.TryGetValue(path, out var cached) && cached.Modified == modified &&
                    cached.Length == length && now - cached.ReadAt < TimeSpan.FromMinutes(2))
                    return cached.Value;
            }
            var value = parse(path);
            if (canCache != null && !canCache(value)) return value;
            lock (entries)
            {
                if (entries.Count >= 4096 && !entries.ContainsKey(path)) entries.Clear();
                entries[path] = (modified, length, now, value);
            }
            return value;
        }
    }

    internal static class AppDiscovery
    {
        internal static string EpicFolder
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Epic", "EpicGamesLauncher", "Data", "Manifests"); }
        }

        // Keep the documented legacy URI as the stable library identity. The Preview
        // launcher generates links with literal colons and no silent parameter.
        private const string EpicPrefix = "com.epicgames.launcher://apps/";
        private const string EpicLaunchQuery = "?action=launch&silent=true";

        private static string ActiveEpicPreviewFolder()
        {
            try
            {
                using (var key = Registry.ClassesRoot.OpenSubKey(@"com.epicgames.launcher\shell\open\command"))
                {
                    string command = key?.GetValue(null) as string;
                    if (!string.IsNullOrWhiteSpace(command))
                    {
                        // The registered handler identifies the actual launcher, even if
                        // the old manifest directory is still present after migration.
                        command = command.TrimStart().TrimStart('"');
                        int marker = command.IndexOf(@"\Epic Games\Launcher\EpicGamesLauncher.exe",
                            StringComparison.OrdinalIgnoreCase);
                        if (marker < 0) return null;
                        string local = command.Substring(0, marker);
                        if (Path.IsPathRooted(local)) return Path.Combine(local, "com.epicgames.eglv2");
                        return null;
                    }
                }
            }
            catch (Exception error) when (IsEpicFileError(error)) { }
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "com.epicgames.eglv2");
            return File.Exists(Path.Combine(folder, "installations.jsonl")) && !Directory.Exists(EpicFolder) ? folder : null;
        }

        internal static bool EpicPreviewActive() => ActiveEpicPreviewFolder() != null;

        internal static string EpicLaunchUri(string uri, bool preview)
        {
            if (!preview || !uri.StartsWith(EpicPrefix, StringComparison.OrdinalIgnoreCase) ||
                !uri.EndsWith(EpicLaunchQuery, StringComparison.OrdinalIgnoreCase)) return uri;
            string id = uri.Substring(EpicPrefix.Length, uri.Length - EpicPrefix.Length - EpicLaunchQuery.Length);
            return EpicPrefix + id.Replace("%3A", ":").Replace("%3a", ":") + "?action=launch";
        }

        internal static string EpicTrackingExecutable(string uri, string executable)
        {
            if (string.IsNullOrEmpty(uri) || string.IsNullOrEmpty(executable)) return executable;
            string rocketLeague = EpicPrefix + "9773aa1aa54f4f7b80e44bef04986cea%3A530145df28a24424923f5828cc9031a1%3ASugar" + EpicLaunchQuery;
            string fortnite = EpicPrefix + "fn%3A4fe75bbc5a674f4f9b356b5c90567da5%3AFortnite" + EpicLaunchQuery;
            // These manifests point at short-lived bootstrappers. Track the full game.
            string name = Path.GetFileName(executable);
            string gameName = string.Equals(uri, rocketLeague, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(name, "Launcher.exe", StringComparison.OrdinalIgnoreCase) ? "RocketLeague.exe" :
                string.Equals(uri, fortnite, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(name, "FortniteBootstrapper.exe", StringComparison.OrdinalIgnoreCase) ? "FortniteClient-Win64-Shipping.exe" : null;
            if (gameName == null) return executable;
            string game = Path.Combine(Path.GetDirectoryName(executable), gameName);
            return File.Exists(game) ? game : executable;
        }

        [DataContract]
        private sealed class EpicManifest
        {
            [DataMember] public string DisplayName { get; set; }
            [DataMember] public string AppName { get; set; }
            [DataMember] public string CatalogItemId { get; set; }
            [DataMember] public string CatalogNamespace { get; set; }
            [DataMember] public string InstallLocation { get; set; }
            [DataMember] public string LaunchExecutable { get; set; }
            [DataMember] public string LaunchCommand { get; set; }
            [DataMember(Name = "bIsIncompleteInstall")] public bool Incomplete { get; set; }
        }

        internal static List<ImportCandidate> Epic(string folder)
        {
            return ScanEpic(folder, out _);
        }

        internal static (List<ImportCandidate> Apps, bool Complete) ScanInstalledEpic()
        {
            string preview = ActiveEpicPreviewFolder();
            var apps = preview != null ? ScanEpicPreview(preview, out bool complete) :
                ScanEpic(EpicFolder, out complete);
            return (apps, complete);
        }

        private static bool IsEpicFileError(Exception error)
        {
            return error is IOException || error is UnauthorizedAccessException || error is ArgumentException ||
                error is SerializationException || error is SecurityException || error is NotSupportedException ||
                error is System.Xml.XmlException;
        }

        private static readonly ManifestCache<EpicManifest> epicManifests = new ManifestCache<EpicManifest>();

        private static EpicManifest ReadEpicManifest(string file)
        {
            using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                return (EpicManifest)new DataContractJsonSerializer(typeof(EpicManifest)).ReadObject(stream)
                    ?? throw new InvalidDataException("Invalid Epic Games manifest.");
        }

        internal static List<ImportCandidate> ScanEpic(string folder, out bool complete)
        {
            var results = new List<ImportCandidate>();
            string[] files;
            try { files = Directory.GetFiles(folder, "*.item"); }
            catch (Exception error) when (IsEpicFileError(error)) { complete = false; return results; }
            complete = true;
            foreach (string file in files)
            {
                try
                {
                    var app = epicManifests.Read(file, ReadEpicManifest);
                    if (app.Incomplete || string.IsNullOrWhiteSpace(app.DisplayName) ||
                        string.IsNullOrWhiteSpace(app.AppName) || string.IsNullOrWhiteSpace(app.LaunchExecutable) ||
                        string.IsNullOrWhiteSpace(app.InstallLocation) || !Path.IsPathRooted(app.InstallLocation)) continue;
                    string directory = Path.GetFullPath(app.InstallLocation).TrimEnd('\\') + "\\";
                    string executable = Path.GetFullPath(Path.Combine(directory, app.LaunchExecutable));
                    if (!executable.StartsWith(directory, StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(Path.GetExtension(executable), ".exe", StringComparison.OrdinalIgnoreCase)) continue;
                    try { if ((File.GetAttributes(executable) & FileAttributes.Directory) != 0) continue; }
                    catch (FileNotFoundException) { continue; }
                    catch (DirectoryNotFoundException) { continue; }
                    string id = string.IsNullOrWhiteSpace(app.CatalogNamespace) || string.IsNullOrWhiteSpace(app.CatalogItemId)
                        ? app.AppName : app.CatalogNamespace + ":" + app.CatalogItemId + ":" + app.AppName;
                    results.Add(new ImportCandidate { Name = app.DisplayName, Executable = executable, Arguments = app.LaunchCommand,
                        InstallDirectory = directory,
                        Uri = EpicPrefix + Uri.EscapeDataString(id) + EpicLaunchQuery });
                }
                catch (Exception error) when (IsEpicFileError(error)) { complete = false; }
            }
            return results;
        }

        [DataContract]
        private sealed class PreviewHeader
        {
            [DataMember(Name = "version")] public int Version { get; set; }
        }

        [DataContract]
        private sealed class PreviewInstallation
        {
            [DataMember(Name = "installationId")] public string Id { get; set; }
            [DataMember(Name = "complete")] public bool Complete { get; set; }
            [DataMember(Name = "dir")] public string Directory { get; set; }
            [DataMember(Name = "platform")] public string Platform { get; set; }
            [DataMember(Name = "namespace")] public string Namespace { get; set; }
            [DataMember(Name = "itemId")] public string ItemId { get; set; }
            [DataMember(Name = "artifactId")] public string ArtifactId { get; set; }
            [DataMember(Name = "parentInstallationId")] public string Parent { get; set; }
            [DataMember(Name = "launchExecutable")] public string Executable { get; set; }
            [DataMember(Name = "launchCommand")] public string Arguments { get; set; }
        }

        [DataContract]
        private sealed class PreviewCatalog
        {
            [DataMember(Name = "items")] public Dictionary<string, PreviewCatalogEntry> Items { get; set; }
        }

        [DataContract]
        private sealed class PreviewCatalogEntry
        {
            [DataMember(Name = "item")] public PreviewCatalogItem Item { get; set; }
        }

        [DataContract]
        private sealed class PreviewCatalogItem
        {
            [DataMember(Name = "title")] public string Title { get; set; }
            [DataMember(Name = "namespace")] public string Namespace { get; set; }
        }

        private static readonly ManifestCache<PreviewCatalog> previewCatalogs = new ManifestCache<PreviewCatalog>();
        private static readonly ManifestCache<(PreviewInstallation[] Apps, bool Complete)> previewInstallations =
            new ManifestCache<(PreviewInstallation[], bool)>();

        private static T ReadPreviewJson<T>(string line)
        {
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(line)))
                return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(stream);
        }

        private static PreviewCatalog ReadPreviewCatalog(string file)
        {
            using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                return (PreviewCatalog)new DataContractJsonSerializer(typeof(PreviewCatalog),
                    new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true }).ReadObject(stream);
        }

        private static (PreviewInstallation[] Apps, bool Complete) ReadPreviewInstallations(string file)
        {
            bool complete = false;
            var installations = new Dictionary<string, PreviewInstallation>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using (var stream = new FileStream(file, FileMode.Open,
                    FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, new UTF8Encoding(false, true)))
                {
                    string header = reader.ReadLine();
                    if (header == null || ReadPreviewJson<PreviewHeader>(header)?.Version != 1)
                        return (Array.Empty<PreviewInstallation>(), false);
                    complete = true;
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        try
                        {
                            var installation = ReadPreviewJson<PreviewInstallation>(line);
                            if (string.IsNullOrWhiteSpace(installation?.Id)) { complete = false; continue; }
                            // This is a journal: later records replace earlier states, including
                            // incomplete installations and updates.
                            installations[installation.Id] = installation;
                        }
                        catch (Exception error) when (IsEpicFileError(error)) { complete = false; }
                    }
                }
            }
            catch (Exception error) when (IsEpicFileError(error)) { complete = false; }
            return (installations.Values.ToArray(), complete);
        }

        internal static List<ImportCandidate> ScanEpicPreview(string folder, out bool complete)
        {
            var results = new List<ImportCandidate>();
            PreviewInstallation[] installations;
            try
            {
                var journal = previewInstallations.Read(Path.Combine(folder, "installations.jsonl"),
                    ReadPreviewInstallations, snapshot => snapshot.Complete);
                installations = journal.Apps;
                complete = journal.Complete;
            }
            catch (Exception error) when (IsEpicFileError(error)) { complete = false; return results; }
            if (installations.Length == 0) return results;
            PreviewCatalog catalog = null;
            try
            {
                catalog = previewCatalogs.Read(Path.Combine(folder, "cache", "prod", "catalog-cache.json"), ReadPreviewCatalog);
            }
            catch (Exception error) when (IsEpicFileError(error)) { /* Names are optional when offline. */ }

            var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var app in installations)
            {
                if (!app.Complete || !string.IsNullOrEmpty(app.Parent) ||
                    !string.Equals(app.Platform, "Windows", StringComparison.OrdinalIgnoreCase) ||
                    string.IsNullOrWhiteSpace(app.Namespace) || string.IsNullOrWhiteSpace(app.ItemId) ||
                    string.IsNullOrWhiteSpace(app.ArtifactId) || string.IsNullOrWhiteSpace(app.Executable) ||
                    string.IsNullOrWhiteSpace(app.Directory) || !Path.IsPathRooted(app.Directory)) continue;
                try
                {
                    string directory = Path.GetFullPath(app.Directory).TrimEnd('\\') + "\\";
                    string executable = Path.GetFullPath(Path.Combine(directory, app.Executable));
                    if (!executable.StartsWith(directory, StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(Path.GetExtension(executable), ".exe", StringComparison.OrdinalIgnoreCase)) continue;
                    try { if ((File.GetAttributes(executable) & FileAttributes.Directory) != 0) continue; }
                    catch (FileNotFoundException) { continue; }
                    catch (DirectoryNotFoundException) { continue; }
                    string uri = EpicPrefix + Uri.EscapeDataString(app.Namespace + ":" + app.ItemId + ":" + app.ArtifactId) + EpicLaunchQuery;
                    if (!targets.Add(uri)) continue;
                    string name = null;
                    if (catalog?.Items != null && catalog.Items.TryGetValue(app.ItemId, out var entry) &&
                        string.Equals(entry?.Item?.Namespace, app.Namespace, StringComparison.OrdinalIgnoreCase))
                        name = entry.Item.Title;
                    if (string.Equals(app.Namespace, "ue", StringComparison.OrdinalIgnoreCase) &&
                        app.ArtifactId.StartsWith("UE_", StringComparison.OrdinalIgnoreCase))
                        name = "Unreal Engine " + app.ArtifactId.Substring(3);
                    if (string.IsNullOrWhiteSpace(name)) name = new DirectoryInfo(directory).Name;
                    results.Add(new ImportCandidate { Name = name, Executable = executable, Arguments = app.Arguments,
                        InstallDirectory = directory, Uri = uri });
                }
                catch (Exception error) when (IsEpicFileError(error)) { complete = false; }
            }
            return results;
        }

        internal static List<ImportCandidate> Running()
        {
            var results = new List<ImportCandidate>();
            string system = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";
            string steam = SteamLibrary.Locate();
            var steamApps = steam == null ? new List<SteamTitle>() : SteamLibrary.Installed(steam).Titles;
            var epicApps = ScanInstalledEpic().Apps.SelectMany(app => new[] { app.Executable, EpicTrackingExecutable(app.Uri, app.Executable) }
                .Distinct(StringComparer.OrdinalIgnoreCase).Select(path => new { Path = path, App = app }))
                .ToLookup(item => item.Path, item => item.App, StringComparer.OrdinalIgnoreCase);
            int session, self;
            using (var current = Process.GetCurrentProcess()) { session = current.SessionId; self = current.Id; }
            foreach (var process in Process.GetProcesses())
            using (process)
            {
                try
                {
                    if (process.Id == self || process.SessionId != session || process.MainWindowHandle == IntPtr.Zero) continue;
                    string executable = GameProcesses.ExecutablePath(process.Id);
                    if (string.IsNullOrWhiteSpace(executable)) continue;
                    if (executable.StartsWith(system, StringComparison.OrdinalIgnoreCase) ||
                        executable.IndexOf("\\WindowsApps\\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        process.ProcessName.Equals("AppDex", StringComparison.OrdinalIgnoreCase)) continue;
                    string name = FileVersionInfo.GetVersionInfo(executable).ProductName;
                    if (string.Equals(name, "AppDex", StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.IsNullOrWhiteSpace(name)) name = Path.GetFileNameWithoutExtension(executable);
                    var epicApp = epicApps[executable].FirstOrDefault();
                    if (epicApp != null) { results.Add(epicApp); continue; }
                    var steamApp = steamApps.FirstOrDefault(app => executable.StartsWith(app.Directory.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));
                    results.Add(new ImportCandidate { Name = steamApp == null ? name : steamApp.Name, Executable = executable,
                        SteamAppId = steamApp == null ? 0 : steamApp.AppId, InstallDirectory = steamApp?.Directory });
                }
                catch (Exception e) when (e is InvalidOperationException || e is Win32Exception || e is NotSupportedException || e is IOException) { }
            }
            return results;
        }
    }
}
