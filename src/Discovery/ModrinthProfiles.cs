using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace GameShelf
{
    internal class ModdedSetupException : InvalidOperationException
    {
        internal ModdedSetupException(string message) : base(message) { }
    }

    internal sealed class MinecraftModProfile
    {
        internal string Provider, Id, Name, Version, Loader, Directory, Launcher, Java, Icon, Shortcut, DirectUri;
        internal int? ModCount;
        internal bool Installed = true;
    }

    internal static class ModrinthProfiles
    {
        internal static string DefaultFolder => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ModrinthApp");

        internal static string RegisteredLauncher(string scheme)
        {
            try
            {
                using (var key = Registry.ClassesRoot.OpenSubKey(scheme + @"\shell\open\command"))
                {
                    string command = Environment.ExpandEnvironmentVariables(key?.GetValue(null) as string ?? "").Trim();
                    string path;
                    if (command.StartsWith("\"", StringComparison.Ordinal))
                    {
                        int end = command.IndexOf('"', 1);
                        if (end < 0) return null;
                        path = command.Substring(1, end - 1);
                    }
                    else
                    {
                        int end = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                        if (end < 0) return null;
                        path = command.Substring(0, end + 4);
                    }
                    return Path.IsPathRooted(path) && File.Exists(path) && Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase) ? path : null;
                }
            }
            catch (UnauthorizedAccessException) { return null; }
            catch (System.Security.SecurityException) { return null; }
        }

        internal static string FindLauncher() => RegisteredLauncher("modrinth") ?? new[] {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Modrinth App", "Modrinth App.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Modrinth App", "Modrinth App.exe")
        }.FirstOrDefault(File.Exists);

        internal static bool IsLauncherExecutable(string path)
        {
            string name = Path.GetFileNameWithoutExtension(path);
            return string.Equals(name, "Modrinth App", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "modrinth-app", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "modrinth", StringComparison.OrdinalIgnoreCase);
        }

        internal static MinecraftModProfile[] Scan(string preferred)
        {
            string launcher = FindLauncher();
            var roots = new[] { preferred, DefaultFolder }.Where(path => !string.IsNullOrWhiteSpace(path))
                .Select(path => Path.GetFileName(path.TrimEnd('\\')).Equals("profiles", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(path.TrimEnd('\\')) : path)
                .Distinct(StringComparer.OrdinalIgnoreCase);
            var profiles = new List<MinecraftModProfile>();
            foreach (string root in roots)
            {
                string db = Path.Combine(root, "app.db");
                if (!File.Exists(db)) continue;
                try
                {
                    using (var reader = new ProfileDatabase(db))
                    {
                        string data = reader.Rows("SELECT custom_dir FROM settings LIMIT 1")?.FirstOrDefault()?.FirstOrDefault();
                        if (string.IsNullOrWhiteSpace(data) || !Directory.Exists(Path.Combine(data, "profiles"))) data = root;
                        var runtimes = reader.Rows("SELECT major_version,path FROM java_versions");
                        var rows = reader.Rows("SELECT i.id,i.path,i.name,s.game_version,s.loader,i.icon_path,i.install_stage FROM instances i LEFT JOIN instance_content_sets s ON i.applied_content_set_id=s.id");
                        // Earlier app versions kept profile metadata in a different table. Upgrade for direct launch.
                        if (rows == null) rows = reader.Rows("SELECT NULL,path,name,game_version,mod_loader,icon_path,'installed' FROM profiles");
                        if (rows == null) continue;
                        foreach (string[] row in rows)
                        {
                            string directory = ProfileDirectory(data, row[1]);
                            if (directory == null || !Directory.Exists(directory)) continue;
                            int java = JavaMajor(row[3]);
                            string runtime = runtimes?.FirstOrDefault(item => item[0] == java.ToString() && File.Exists(item[1]))?[1];
                            profiles.Add(new MinecraftModProfile { Provider = "Modrinth", Id = row[0], Directory = directory,
                                Name = string.IsNullOrWhiteSpace(row[2]) ? Path.GetFileName(directory) : row[2], Version = row[3], Loader = row[4],
                                Icon = File.Exists(row[5]) ? row[5] : null, Launcher = launcher, Java = runtime, ModCount = CountMods(directory),
                                Installed = string.Equals(row[6], "installed", StringComparison.OrdinalIgnoreCase) });
                        }
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            var distinct = profiles.GroupBy(profile => profile.Directory, StringComparer.OrdinalIgnoreCase).Select(group => group.First()).ToArray();
            foreach (var duplicate in distinct.GroupBy(profile => profile.Name, StringComparer.CurrentCultureIgnoreCase).Where(group => group.Count() > 1))
                foreach (var profile in duplicate) profile.Name = Path.GetFileName(profile.Directory);
            return distinct.OrderBy(profile => profile.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        }

        private static string ProfileDirectory(string data, string relative)
        {
            if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative)) return null;
            string root = Path.GetFullPath(Path.Combine(data, "profiles")) + Path.DirectorySeparatorChar;
            string path = Path.GetFullPath(Path.Combine(root, relative));
            return path.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? path : null;
        }

        internal static int JavaMajor(string version)
        {
            if (!Version.TryParse(version, out Version parsed)) return 21;
            if (parsed.Major >= 26) return 25;
            if (parsed >= new Version(1, 20, 5)) return 21;
            if (parsed.Minor >= 18) return 17;
            return parsed.Minor == 17 ? 16 : 8;
        }

        internal static int? CountMods(string directory)
        {
            try { return Directory.Exists(Path.Combine(directory, "mods")) ? Directory.GetFiles(Path.Combine(directory, "mods"), "*.jar").Length : 0; }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        internal static string LaunchUri(string id) => "modrinth://launch/instance/" + Uri.EscapeDataString(id);

        internal static ProcessStartInfo StartInfo(LaunchProfile profile)
        {
            if (!Directory.Exists(profile.ModrinthProfileDirectory))
                throw new ModdedSetupException("This Modrinth instance folder is missing. Rescan your Modrinth library and add the instance again.");
            if (string.IsNullOrWhiteSpace(profile.ModrinthInstanceId))
                throw new ModdedSetupException("Update Modrinth, then rescan your instances to enable direct launch.");
            string launcher = FindLauncher();
            if (launcher == null) throw new ModdedSetupException("Install or repair Modrinth App, sign in, then try again.");
            return new ProcessStartInfo(launcher, LaunchUri(profile.ModrinthInstanceId)) {
                UseShellExecute = true, WindowStyle = ProcessWindowStyle.Minimized };
        }

        // Windows includes SQLite. Only query instance metadata and runtime locations, using a read-only connection.
        private sealed class ProfileDatabase : IDisposable
        {
            private IntPtr connection;
            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_open_v2(byte[] file, out IntPtr db, int flags, IntPtr vfs);
            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_close(IntPtr db);
            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_busy_timeout(IntPtr db, int ms);
            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int length, out IntPtr statement, IntPtr tail);
            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_step(IntPtr statement);
            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_finalize(IntPtr statement);
            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_column_count(IntPtr statement);
            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr sqlite3_column_text(IntPtr statement, int index);
            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_column_bytes(IntPtr statement, int index);

            internal ProfileDatabase(string file)
            {
                if (sqlite3_open_v2(Encoding.UTF8.GetBytes(file + "\0"), out connection, 1, IntPtr.Zero) != 0)
                {
                    Dispose();
                    throw new IOException("Unable to open Modrinth's instance database.");
                }
                sqlite3_busy_timeout(connection, 1500);
            }

            internal List<string[]> Rows(string sql)
            {
                IntPtr statement;
                if (sqlite3_prepare_v2(connection, Encoding.UTF8.GetBytes(sql + "\0"), -1, out statement, IntPtr.Zero) != 0) return null;
                try
                {
                    var rows = new List<string[]>();
                    int result;
                    while ((result = sqlite3_step(statement)) == 100)
                    {
                        var row = new string[sqlite3_column_count(statement)];
                        for (int i = 0; i < row.Length; i++)
                        {
                            IntPtr value = sqlite3_column_text(statement, i);
                            if (value == IntPtr.Zero) continue;
                            var bytes = new byte[sqlite3_column_bytes(statement, i)];
                            Marshal.Copy(value, bytes, 0, bytes.Length);
                            row[i] = Encoding.UTF8.GetString(bytes);
                        }
                        rows.Add(row);
                    }
                    return result == 101 ? rows : null;
                }
                finally { sqlite3_finalize(statement); }
            }

            public void Dispose()
            {
                if (connection != IntPtr.Zero) sqlite3_close(connection);
                connection = IntPtr.Zero;
            }
        }
    }
}
