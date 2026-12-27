using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Globalization;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Windows.Media.Imaging;

namespace GameShelf
{
    internal static class LibraryBackup
    {
        private const string Header = "AppDex backup 1";
        private const string WallpaperFolder = "Shared wallpapers";
        private const long MaxBytes = 1024L * 1024 * 1024;
        private static readonly string[] ProfileFiles = {
            "activity.json", "library.json", "websites.json", "preferences.json", "steam-location.json", GameCatalog.CornerArtworkFileName
        };
        private static readonly string[] ArtworkFolders = { "Pictures", WallpaperFolder };
        private const string AutomaticPrefix = "AppDex-auto-";
        private const string AutomaticExtension = ".appdexbackup";
        private const int AutomaticRetention = 7;

        internal static bool HasProfileData(string folder) => ProfileFiles.Any(name => File.Exists(Path.Combine(folder, name)));

        internal static string AutomaticFolder(string profileFolder) =>
            Path.GetFullPath(profileFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + " Automatic backups";

        private static string[] AutomaticFiles(string profileFolder)
        {
            string folder = AutomaticFolder(profileFolder);
            return !Directory.Exists(folder) ? Array.Empty<string>() : Directory.GetFiles(folder, AutomaticPrefix + "*" + AutomaticExtension)
                .Where(path => DateTime.TryParseExact(Path.GetFileNameWithoutExtension(path).Substring(AutomaticPrefix.Length),
                    "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                .OrderByDescending(path => path, StringComparer.Ordinal).ToArray();
        }

        internal static DateTime? LastAutomaticBackup(string profileFolder)
        {
            string latest = AutomaticFiles(profileFolder).FirstOrDefault();
            return latest == null ? (DateTime?)null : File.GetLastWriteTimeUtc(latest);
        }

        internal static bool AutomaticBackupDue(string profileFolder, DateTime utcNow)
        {
            DateTime? last = LastAutomaticBackup(profileFolder);
            return !last.HasValue || utcNow - last.Value >= TimeSpan.FromDays(1);
        }

        internal static string CreateAutomaticBackup(string profileFolder, DateTime utcNow)
        {
            if (!AutomaticBackupDue(profileFolder, utcNow)) return null;
            string folder = AutomaticFolder(profileFolder);
            Directory.CreateDirectory(folder);
            FileStream gate;
            try { gate = new FileStream(Path.Combine(folder, ".backup.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
            catch (IOException) { return null; }
            using (gate)
            {
                if (!AutomaticBackupDue(profileFolder, utcNow)) return null;
                string destination = Path.Combine(folder, AutomaticPrefix + utcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + AutomaticExtension);
                Export(profileFolder, destination);
                File.SetLastWriteTimeUtc(destination, utcNow);
                // Prune only our own dated backups, and only after a new backup succeeds.
                foreach (string old in AutomaticFiles(profileFolder).Skip(AutomaticRetention))
                {
                    try { File.Delete(old); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                return destination;
            }
        }

        internal static void Export(string folder, string file)
        {
            string staging = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file)), ".backup-" + Path.GetRandomFileName());
            try
            {
                var catalog = new GameCatalog(folder);
                if (catalog.LoadError != null) throw new InvalidDataException(catalog.LoadError);
                ActivityBook.Load(Path.Combine(folder, "activity.json"));
                using (var zip = ZipFile.Open(staging, ZipArchiveMode.Create))
                {
                    using (var header = new StreamWriter(zip.CreateEntry("format.txt").Open())) header.Write(Header);
                    foreach (string name in ProfileFiles)
                    {
                        string path = Path.Combine(folder, name);
                        if (!File.Exists(path)) continue;
                        if (name == "preferences.json") SavePreferences(zip, path);
                        else AddFile(zip, path, name);
                    }
                    foreach (string name in ArtworkFolders)
                    {
                        string path = Path.Combine(folder, name);
                        if (!Directory.Exists(path)) continue;
                        foreach (string image in Directory.EnumerateFiles(path, "*.png"))
                        {
                            string entry = name + "/" + Path.GetFileName(image);
                            if (IsProfileEntry(entry)) AddFile(zip, image, entry);
                        }
                    }
                }
                // Never replace a usable backup with one this version cannot restore.
                using (var check = ZipFile.OpenRead(staging))
                {
                    if (!check.Entries.Any(entry => ProfileFiles.Contains(entry.FullName)))
                        throw new InvalidDataException("There is no AppDex profile data to back up yet.");
                    if (check.Entries.Where(entry => entry.FullName != "format.txt").Sum(entry => entry.Length) > MaxBytes)
                        throw new InvalidDataException("The profile exceeds the 1 GB restore limit.");
                }
                if (File.Exists(file)) File.Replace(staging, file, null);
                else File.Move(staging, file);
            }
            finally { if (File.Exists(staging)) File.Delete(staging); }
        }

        private static void AddFile(ZipArchive zip, string path, string name)
        {
            using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            using (var output = zip.CreateEntry(name).Open()) input.CopyTo(output);
        }

        private static bool IsProfileEntry(string name)
        {
            if (ProfileFiles.Contains(name, StringComparer.Ordinal)) return true;
            string[] parts = name.Split('/');
            if (parts.Length != 2 || !ArtworkFolders.Contains(parts[0], StringComparer.Ordinal) ||
                !parts[1].EndsWith(".png", StringComparison.OrdinalIgnoreCase)) return false;
            string stem = parts[1].Substring(0, parts[1].Length - 4);
            return (stem.Length == 32 || parts[0] == WallpaperFolder && stem.Length == 64) &&
                stem.All(Uri.IsHexDigit);
        }

        internal static void StageRestore(string folder, string file)
        {
            folder = Path.GetFullPath(folder);
            string id = Guid.NewGuid().ToString("N");
            string stage = folder + ".restore-" + id;
            string pending = folder + ".pending-restore";
            string marker = pending + "." + id + ".tmp";
            if (File.Exists(pending)) throw new InvalidOperationException("Restart AppDex to finish the pending restore.");
            try
            {
                using (var zip = ZipFile.OpenRead(file))
                {
                    var header = zip.GetEntry("format.txt");
                    if (header == null || header.Length != Header.Length) throw new InvalidDataException("Choose an AppDex backup.");
                    using (var reader = new StreamReader(header.Open()))
                        if (reader.ReadToEnd() != Header) throw new InvalidDataException("Unsupported AppDex backup format.");
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "format.txt" };
                    long remaining = MaxBytes;
                    bool hasData = false;
                    foreach (var entry in zip.Entries)
                    {
                        if (ReferenceEquals(entry, header)) continue;
                        if (!IsProfileEntry(entry.FullName) || !seen.Add(entry.FullName) || entry.Length > remaining)
                            throw new InvalidDataException("The backup contains an unsupported or oversized file.");
                        remaining -= entry.Length;
                        hasData |= ProfileFiles.Contains(entry.FullName, StringComparer.Ordinal);
                        string destination = Path.Combine(stage, entry.FullName);
                        Directory.CreateDirectory(Path.GetDirectoryName(destination));
                        Extract(entry, destination);
                    }
                    if (!hasData) throw new InvalidDataException("The backup does not contain an AppDex profile.");
                }

                var catalog = new GameCatalog(stage);
                if (catalog.LoadError != null) throw new InvalidDataException(catalog.LoadError);
                ActivityBook.Load(Path.Combine(stage, "activity.json"));
                MapRestoredWallpapers(stage, folder);
                File.WriteAllText(marker, id);
                File.Move(marker, pending);
            }
            catch
            {
                if (File.Exists(marker)) File.Delete(marker);
                if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
                throw;
            }
        }

        private static void Extract(ZipArchiveEntry entry, string file)
        {
            using (var input = entry.Open())
            using (var output = File.Open(file, FileMode.CreateNew, FileAccess.Write))
            {
                var buffer = new byte[65536];
                long left = entry.Length;
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (read > left) throw new InvalidDataException("Backup contents exceed the declared size.");
                    output.Write(buffer, 0, read);
                    left -= read;
                }
                if (left != 0) throw new InvalidDataException("The backup contains a truncated file.");
            }
        }

        internal static void ApplyPending(string folder)
        {
            folder = Path.GetFullPath(folder);
            string pending = folder + ".pending-restore";
            if (!File.Exists(pending)) return;
            string id = File.ReadAllText(pending);
            if (!Guid.TryParseExact(id, "N", out _))
                throw new InvalidDataException("The restore marker is invalid.");
            string stage = folder + ".restore-" + id;
            string previous = folder + ".before-restore-" + id;

            if (!Directory.Exists(stage))
            {
                if (Directory.Exists(folder) && Directory.Exists(previous)) { File.Delete(pending); return; }
                if (!Directory.Exists(folder) && Directory.Exists(previous)) Directory.Move(previous, folder);
                File.Delete(pending);
                throw new InvalidDataException("The staged backup could not be found.");
            }

            if (Directory.Exists(folder)) Directory.Move(folder, previous);
            try { Directory.Move(stage, folder); }
            catch
            {
                if (Directory.Exists(previous) && !Directory.Exists(folder)) Directory.Move(previous, folder);
                throw;
            }
            File.Delete(pending);
        }

        private static IEnumerable<AppearanceOptions> Looks(LibraryPreferences preferences) =>
            new[] { preferences.Appearance }.Concat(preferences.Presets.Select(preset => preset.Appearance))
                .Concat(preferences.LayoutLooks?.Values.Select(preset => preset.Appearance) ?? Enumerable.Empty<AppearanceOptions>());

        private static void SavePreferences(ZipArchive zip, string path)
        {
            var preferences = LibraryPreferences.Load(path, strict: true);
            var wallpapers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var appearance in Looks(preferences))
            {
                string source = appearance.BackgroundImage;
                if (!File.Exists(source)) continue;
                // Restored/shared wallpapers are already copied with the artwork folders.
                string existing = WallpaperFolder + "/" + Path.GetFileName(source);
                if (IsProfileEntry(existing) && string.Equals(Path.GetFullPath(source),
                    Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path), existing)), StringComparison.OrdinalIgnoreCase))
                {
                    appearance.BackgroundImage = existing;
                    continue;
                }
                if (!wallpapers.TryGetValue(source, out string name))
                {
                    name = WallpaperFolder + "/" + Guid.NewGuid().ToString("N") + ".png";
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(GameCatalog.ReadSizedPicture(source, 1920)));
                    using (var buffer = new MemoryStream())
                    using (var output = zip.CreateEntry(name).Open())
                    {
                        encoder.Save(buffer);
                        buffer.Position = 0;
                        buffer.CopyTo(output);
                    }
                    wallpapers.Add(source, name);
                }
                appearance.BackgroundImage = name;
            }
            using (var output = zip.CreateEntry("preferences.json").Open())
                new DataContractJsonSerializer(typeof(LibraryPreferences)).WriteObject(output, preferences);
        }

        private static void MapRestoredWallpapers(string stage, string folder)
        {
            string file = Path.Combine(stage, "preferences.json");
            if (!File.Exists(file)) return;
            var preferences = LibraryPreferences.Load(file, strict: true);
            string prefix = WallpaperFolder + "/";
            foreach (var appearance in Looks(preferences))
            {
                string path = appearance.BackgroundImage;
                if (path?.StartsWith(prefix, StringComparison.Ordinal) != true) continue;
                if (!IsProfileEntry(path) || !File.Exists(Path.Combine(stage, path)))
                    throw new InvalidDataException("The backup is missing a wallpaper.");
                appearance.BackgroundImage = Path.Combine(folder, path);
            }
            preferences.Save(file);
        }
    }
}
