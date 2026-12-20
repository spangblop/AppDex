using System;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace GameShelf
{
    internal static class ReliabilityChecks
    {
        [STAThread]
        private static int Main()
        {
            string root = Path.Combine(Path.GetTempPath(), "AppDex-checks-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                CheckSettings(root);
                CheckBackups(root);
                CheckSessions(root);
                CheckImports(root);
                CheckCurseForge(root);
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
            finally { Directory.Delete(root, recursive: true); }
        }

        private static void Verify(bool condition, string description)
        {
            if (!condition) throw new InvalidOperationException(description);
            Console.WriteLine("PASS " + description);
        }

        private static void Expect<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new InvalidOperationException("Expected " + typeof(T).Name);
        }

        private static void CheckSettings(string root)
        {
            string path = Path.Combine(root, "preferences.json");
            var prefs = new LibraryPreferences { Sort = 2 };
            var writer = new PreferenceWriter(path, error => { });
            // Simulate an unwritable staging file without changing any file permissions.
            Directory.CreateDirectory(path + ".tmp");
            writer.Queue(prefs);
            Expect<UnauthorizedAccessException>(writer.Flush);
            Directory.Delete(path + ".tmp");
            writer.Flush();
            Verify(LibraryPreferences.Load(path, strict: true).Sort == 2, "Retry the latest failed save");
            for (int i = 0; i < 200; i++)
            {
                prefs.Sort = i % 3;
                writer.Queue(prefs);
            }
            writer.Flush();
            Verify(LibraryPreferences.Load(path, strict: true).Sort == 1, "Keep the last of 200 updates");
        }

        private static void CheckBackups(string root)
        {
            string profile = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
            string prefs = Path.Combine(profile, "preferences.json");
            new LibraryPreferences { Sort = 2 }.Save(prefs);
            string backup = Path.Combine(root, "good.appdexbackup");
            LibraryBackup.Export(profile, backup);
            byte[] original = File.ReadAllBytes(backup);
            string target = Directory.CreateDirectory(Path.Combine(root, "target")).FullName;
            new LibraryPreferences { Sort = 1 }.Save(Path.Combine(target, "preferences.json"));
            LibraryBackup.StageRestore(target, backup);
            LibraryBackup.ApplyPending(target);
            string previous = Directory.GetDirectories(root, "target.before-restore-*").Single();
            Verify(LibraryPreferences.Load(Path.Combine(target, "preferences.json"), true).Sort == 2 &&
                LibraryPreferences.Load(Path.Combine(previous, "preferences.json"), true).Sort == 1,
                "Restore the backup and retain the previous profile");

            File.WriteAllText(prefs, "{broken");
            Expect<InvalidOperationException>(() => LibraryPreferences.Load(prefs).Save(prefs));
            Expect<InvalidDataException>(() => LibraryBackup.Export(profile, backup));
            Verify(File.ReadAllText(prefs) == "{broken" && original.SequenceEqual(File.ReadAllBytes(backup)),
                "Keep damaged settings and the last good export intact");

            string invalid = Path.Combine(root, "invalid.appdexbackup");
            using (var zip = ZipFile.Open(invalid, ZipArchiveMode.Create))
            {
                using (var header = new StreamWriter(zip.CreateEntry("format.txt").Open())) header.Write("AppDex backup 1");
                using (var settings = new StreamWriter(zip.CreateEntry("preferences.json").Open())) settings.Write("{}");
            }
            Expect<InvalidDataException>(() => LibraryBackup.StageRestore(target, invalid));
            Verify(!File.Exists(target + ".pending-restore") && !Directory.GetDirectories(root, "target.restore-*").Any(),
                "Reject an invalid restore without staging it");
        }

        private static void CheckSessions(string root)
        {
            const long second = TimeSpan.TicksPerSecond;
            var history = new ActivityBook();
            var game = new RunningGame { GameId = "game", Instance = "first", StartedUtcTicks = 100 * second };
            history.Observe(new[] { game }, second, 100 * second);
            history.Observe(new[] { game }, 4 * second, 103 * second);
            game.Instance = "second";
            game.StartedUtcTicks = 104 * second;
            history.Observe(new[] { game }, 7 * second, 106 * second);
            var stats = history.Games["game"];
            Verify(stats.Launches == 2 && stats.PlayTicks == 6 * second && stats.Current.Duration == 2 * second &&
                stats.Sessions.Single().Duration == 4 * second && stats.Sessions.Single().End == stats.Current.Start,
                "Split time when a game restarts between polls");
            history.ResetGame("game", Path.Combine(root, "activity.json"));
            history.Observe(new[] { game }, 10 * second, 109 * second);
            stats = history.Games["game"];
            Verify(stats.Launches == 0 && stats.Current.Duration == 3 * second && stats.PlayTicks == 3 * second,
                "Reset while playing without duplicating the launch or losing the next interval");
        }

        private static void CheckCurseForge(string root)
        {
            string logs = Path.Combine(root, "CurseForgeLogs");
            Directory.CreateDirectory(logs);
            string path = Path.Combine(logs, "background.html.log");
            string agent = Path.Combine(logs, "CurseClient");
            Directory.CreateDirectory(agent);
            DateTime now = DateTime.UtcNow;
            DateTime start = now.AddMinutes(-2);
            string Line(int seconds, string message) => now.AddSeconds(-seconds).ToLocalTime()
                .ToString("yyyy-MM-dd HH:mm:ss,fff", System.Globalization.CultureInfo.InvariantCulture) + " - " + message + "\n";
            bool Ready() => CurseForgeProfiles.LauncherAlreadyReady(path, agent, start);

            Verify(!Ready(), "Missing readiness logs do not authorize a launch");
            File.WriteAllText(path, Line(180, "Mods agent was initialized successfully"));
            Verify(!Ready(), "Ignore initialization from an older launcher process");
            File.WriteAllText(path, Line(45, "[ModpacksAppServiceImpl] Getting installed modpack sample"));
            Verify(!Ready(), "A frontend library request alone is not proof of agent readiness");
            File.AppendAllText(path, Line(30, "[BackgroundController] App version: sample"));
            Verify(!Ready(), "A new CurseForge startup clears old library evidence");
            File.AppendAllText(path, Line(2, "Mods agent was initialized successfully"));
            Verify(Ready(), "Launch immediately after the agent reports successful initialization");
            string rotated = Path.Combine(logs, "background.html.1.log");
            File.Move(path, rotated);
            File.WriteAllText(path, Line(1, "[DesktopWindow] Restoring main window"));
            Verify(Ready(), "Preserve readiness across log rotation");
            File.AppendAllText(path, Line(0, "Failed to connect to mods agent"));
            Verify(!Ready(), "Agent failure invalidates previous readiness");
            File.AppendAllText(path, Line(0, "Mods agent was initialized successfully"));
            Verify(Ready(), "Recovery does not require an additional timer");

            string AgentEvent(int seconds, string message) => "\"timestamp\": \"" +
                now.AddSeconds(-seconds).ToString("o", System.Globalization.CultureInfo.InvariantCulture) +
                "\",\n\"message\": \"" + message + "\"\n";
            string agentLog = Path.Combine(agent, "20260101000000-0001.json");
            bool AgentReady() => CurseForgeProfiles.LauncherAlreadyReady(null, agent, start);
            File.WriteAllText(agentLog, AgentEvent(50, "Initializing Curse Mods Agent"));
            Verify(!AgentReady(), "Standalone startup is not readiness");
            File.AppendAllText(agentLog, AgentEvent(1, "Getting modpacks for game 432"));
            Verify(AgentReady(), "Minecraft library query reaches initialized standalone agent");
            File.WriteAllText(Path.Combine(agent, "20260101000001-0002.json"), AgentEvent(0, "Initializing Curse Mods Agent"));
            Verify(!AgentReady(), "A new agent session invalidates an earlier session's library query");
        }

        private static void CheckImports(string root)
        {
            string folder = Directory.CreateDirectory(Path.Combine(root, "imports")).FullName;
            string exe = Path.Combine(folder, "sample.exe");
            File.WriteAllText(exe, "");
            var catalog = new GameCatalog(folder);
            var game = catalog.Save(new GameSettings { Name = "Original", Executable = exe }, null);
            Directory.CreateDirectory(Path.Combine(folder, "library.json.tmp"));
            Expect<UnauthorizedAccessException>(() => catalog.ImportProfiles(() =>
            {
                var draft = game.Settings.Copy();
                draft.Name = "Changed";
                catalog.Save(draft, null);
            }));
            Verify(game.Name == "Original" && new GameCatalog(folder).Games.Single().Name == "Original",
                "Roll back a failed import in memory and on disk");
        }
    }
}
