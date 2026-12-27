using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace GameShelf
{
    internal sealed class DesktopShortcut
    {
        internal string Name, Url;
        internal ImportCandidate App;

        internal static bool Supports(string path)
        {
            string extension = Path.GetExtension(path);
            return string.Equals(extension, ".lnk", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(extension, ".url", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(extension, ".exe", StringComparison.OrdinalIgnoreCase);
        }

        internal static DesktopShortcut Read(string path)
        {
            if (!Supports(path) || !File.Exists(path))
                throw new ArgumentException("Choose an application shortcut or executable.");

            string name = Path.GetFileNameWithoutExtension(path);
            string extension = Path.GetExtension(path);
            if (string.Equals(extension, ".url", StringComparison.OrdinalIgnoreCase))
            {
                if (new FileInfo(path).Length > 65536) throw new InvalidDataException("The shortcut is too large.");
                string line = File.ReadLines(path).FirstOrDefault(value => value.StartsWith("URL=", StringComparison.OrdinalIgnoreCase));
                if (line == null || string.IsNullOrWhiteSpace(line.Substring(4)))
                    throw new InvalidDataException("The shortcut has no destination.");
                return new DesktopShortcut { Name = name, Url = line.Substring(4).Trim() };
            }

            string executable = path, arguments = null, workingDirectory = null;
            if (string.Equals(extension, ".lnk", StringComparison.OrdinalIgnoreCase))
            {
                object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
                object link = null;
                try
                {
                    link = ((dynamic)shell).CreateShortcut(path);
                    executable = ((dynamic)link).TargetPath;
                    arguments = ((dynamic)link).Arguments;
                    workingDirectory = ((dynamic)link).WorkingDirectory;
                }
                finally
                {
                    if (link != null) Marshal.ReleaseComObject(link);
                    Marshal.ReleaseComObject(shell);
                }
            }
            executable = Environment.ExpandEnvironmentVariables(executable ?? "");
            if (string.Equals(extension, ".lnk", StringComparison.OrdinalIgnoreCase))
                executable = CorrectRedirectedProgramFiles(path, executable);
            if (!Path.IsPathRooted(executable) || !string.Equals(Path.GetExtension(executable), ".exe", StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(executable)) throw new FileNotFoundException("The shortcut doesn't point to an installed Windows app.");
            if (!string.IsNullOrWhiteSpace(workingDirectory))
                workingDirectory = Environment.ExpandEnvironmentVariables(workingDirectory);
            if (string.IsNullOrEmpty(workingDirectory) || !Path.IsPathRooted(workingDirectory) || !Directory.Exists(workingDirectory))
                workingDirectory = null;
            return new DesktopShortcut { Name = name, App = new ImportCandidate {
                Name = name, Executable = Path.GetFullPath(executable), Arguments = arguments,
                WorkingDirectory = workingDirectory == null ? null : Path.GetFullPath(workingDirectory)
            } };
        }

        private static string CorrectRedirectedProgramFiles(string shortcut, string executable)
        {
            if (!Environment.Is64BitOperatingSystem || Environment.Is64BitProcess) return executable;
            string x86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string native = Environment.GetEnvironmentVariable("ProgramW6432");
            if (string.IsNullOrEmpty(x86) || string.IsNullOrEmpty(native) ||
                !executable.StartsWith(x86 + "\\", StringComparison.OrdinalIgnoreCase)) return executable;

            string original = Path.Combine(native, executable.Substring(x86.Length + 1));
            // The 32-bit shell can redirect an explicit 64-bit Program Files target.
            // Confirm the original path stored in LinkInfo before correcting it.
            return File.Exists(original) && string.Equals(ReadStoredLocalTarget(shortcut), original,
                StringComparison.OrdinalIgnoreCase) ? original : executable;
        }

        private static string ReadStoredLocalTarget(string shortcut)
        {
            try
            {
                using (var reader = new BinaryReader(File.OpenRead(shortcut)))
                {
                    if (reader.ReadUInt32() != 76 || reader.BaseStream.Length < 76) return null;
                    reader.BaseStream.Position = 20;
                    uint flags = reader.ReadUInt32();
                    if ((flags & 2) == 0) return null; // HasLinkInfo
                    reader.BaseStream.Position = 76;
                    if ((flags & 1) != 0) // HasLinkTargetIDList
                    {
                        int idListSize = reader.ReadUInt16();
                        reader.BaseStream.Position += idListSize;
                    }
                    long start = reader.BaseStream.Position;
                    uint size = reader.ReadUInt32();
                    uint headerSize = reader.ReadUInt32();
                    if (headerSize < 28 || headerSize > size || start + size > reader.BaseStream.Length) return null;
                    if ((reader.ReadUInt32() & 1) == 0) return null; // VolumeIDAndLocalBasePath
                    reader.BaseStream.Position = start + 16;
                    uint offset = reader.ReadUInt32();
                    uint unicodeOffset = 0;
                    if (headerSize >= 36)
                    {
                        reader.BaseStream.Position = start + 28;
                        unicodeOffset = reader.ReadUInt32();
                    }
                    bool unicode = unicodeOffset != 0;
                    if (unicode) offset = unicodeOffset;
                    if (offset < headerSize || offset >= size) return null;
                    reader.BaseStream.Position = start + offset;
                    int length = (int)Math.Min(size - offset, 65536);
                    var bytes = reader.ReadBytes(length);
                    return (unicode ? Encoding.Unicode : Encoding.Default).GetString(bytes).Split('\0')[0];
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        internal bool IsSteam => Url != null && Url.StartsWith("steam://", StringComparison.OrdinalIgnoreCase);
        internal bool IsEpic => Url != null && Url.StartsWith("com.epicgames.launcher://apps/", StringComparison.OrdinalIgnoreCase);

        internal uint SteamId()
        {
            if (Uri.TryCreate(Url, UriKind.Absolute, out var uri) && uri.Scheme == "steam" &&
                (uri.Host == "rungameid" || uri.Host == "launch") &&
                uint.TryParse(uri.AbsolutePath.Trim('/'), out uint id)) return id;
            return 0;
        }

        internal ImportCandidate FindEpic(IEnumerable<ImportCandidate> installed)
        {
            string Id(string uri)
            {
                const string prefix = "com.epicgames.launcher://apps/";
                if (uri == null || !uri.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
                int query = uri.IndexOf('?');
                return Uri.UnescapeDataString(uri.Substring(prefix.Length,
                    (query < 0 ? uri.Length : query) - prefix.Length));
            }
            string id = Id(Url);
            if (string.IsNullOrWhiteSpace(id)) return null;
            var matches = installed.Where(app =>
            {
                string candidate = Id(app.Uri);
                return string.Equals(id, candidate, StringComparison.OrdinalIgnoreCase) ||
                    (id.IndexOf(':') < 0 && candidate != null &&
                    string.Equals(id, candidate.Split(':').Last(), StringComparison.OrdinalIgnoreCase));
            }).ToArray();
            return matches.Length == 1 ? matches[0] : null;
        }
    }
}
