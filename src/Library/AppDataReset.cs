using System;
using System.IO;
using System.Text;

namespace GameShelf
{
    internal static class AppDataReset
    {
        private const string MarkerHeader = "AppDex reset 1:";

        // The library window stages the request. Only the outer host may apply it,
        // after the activity tracker, preference writer and tray process have stopped.
        internal static void Stage(string folder)
        {
            folder = CheckedFolder(folder);
            string marker = folder + ".pending-reset";
            if (File.Exists(marker)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(folder));
            byte[] contents = Encoding.UTF8.GetBytes(MarkerHeader + Guid.NewGuid().ToString("N"));
            string staging = marker + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(contents, 0, contents.Length);
                    stream.Flush(true);
                }
                File.Move(staging, marker);
            }
            finally { if (File.Exists(staging)) File.Delete(staging); }
        }

        internal static bool ApplyPending(string folder)
        {
            folder = CheckedFolder(folder);
            string marker = folder + ".pending-reset";
            if (!File.Exists(marker)) return false;
            if (new FileInfo(marker).Length != MarkerHeader.Length + 32)
                throw new InvalidDataException("The app data reset request is invalid.");
            string request = File.ReadAllText(marker);
            if (!request.StartsWith(MarkerHeader, StringComparison.Ordinal) ||
                !Guid.TryParseExact(request.Substring(MarkerHeader.Length), "N", out Guid id))
                throw new InvalidDataException("The app data reset request is invalid.");

            string retired = folder + ".reset-" + id.ToString("N");
            if (Directory.Exists(folder))
            {
                if (Directory.Exists(retired)) throw new IOException("An unfinished app data reset already exists.");
                if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("The app data folder is redirected. It could not be safely reset.");
                Directory.Move(folder, retired);
            }
            if (Directory.Exists(retired)) DeleteTree(retired);

            // Clear only AppDex's own internal restore snapshots. Exported backups elsewhere are independent.
            string parent = Path.GetDirectoryName(folder);
            string name = Path.GetFileName(folder);
            foreach (string prefix in new[] { name + ".restore-", name + ".before-restore-" })
            foreach (string snapshot in Directory.GetDirectories(parent, prefix + "*"))
            {
                string leaf = Path.GetFileName(snapshot);
                if (leaf.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                    Guid.TryParseExact(leaf.Substring(prefix.Length), "N", out _)) DeleteTree(snapshot);
            }
            string restore = folder + ".pending-restore";
            if (File.Exists(restore)) File.Delete(restore);
            File.Delete(marker);
            return true;
        }

        private static string CheckedFolder(string folder)
        {
            string path = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.IsNullOrEmpty(Path.GetDirectoryName(path)) ||
                !string.Equals(Path.GetFileName(path), AppBuild.Name, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Choose the AppDex data folder.");
            return path;
        }

        private static void DeleteTree(string path)
        {
            var directory = new DirectoryInfo(path);
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                directory.Delete(false);
                return;
            }
            foreach (var child in directory.GetDirectories()) DeleteTree(child.FullName);
            foreach (var file in directory.GetFiles())
            {
                if ((file.Attributes & FileAttributes.ReparsePoint) == 0 && file.IsReadOnly) file.IsReadOnly = false;
                file.Delete();
            }
            directory.Delete(false);
        }
    }
}
