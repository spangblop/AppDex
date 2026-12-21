using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace GameShelf
{
    internal static class ReliabilityChecks
    {
        [STAThread]
        private static int Main(string[] args)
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
                CheckFreddyEasterEgg(root, args.Length == 1 ? args[0] : null);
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

        private sealed class FixedRoll : Random
        {
            private readonly int result;
            internal int Calls;
            internal FixedRoll(int result) { this.result = result; }
            public override int Next(int maxValue)
            {
                if (maxValue != 100) throw new InvalidOperationException("The natural scare roll must use 100 possible outcomes.");
                Calls++;
                return result;
            }
        }

        private static void CheckFreddyEasterEgg(string root, string personalProfile)
        {
            Game Custom(string name) => Game.CustomGame(new GameSettings {
                Id = "user-" + Guid.NewGuid().ToString("N"), Name = name,
                Executable = Path.Combine(root, "test-game.exe") });
            var titles = new List<Game> {
                Custom("My 5 Nights at Freddy's (modded)"), Custom("Custom Freddy’s 3"), Custom("My FNAF4 build"),
                Custom("Freddys Fan Game"), Custom("Ultimate Custom Night")
            };
            Verify(!FreddyEasterEgg.IsFreddyGame(Custom("Fred's Cooking Simulator")), "Skip an unrelated custom application");
            if (!string.IsNullOrEmpty(personalProfile))
            {
                string copiedProfile = Directory.CreateDirectory(Path.Combine(root, "freddy-profile")).FullName;
                foreach (string name in new[] { "library.json", "preferences.json", "websites.json" })
                {
                    var source = Path.Combine(personalProfile, name);
                    if (File.Exists(source)) File.Copy(source, Path.Combine(copiedProfile, name));
                }
                var catalog = new GameCatalog(copiedProfile);
                Verify(catalog.LoadError == null, "Read the copied personal library");
                var personal = catalog.Games.Where(game => game.Name.IndexOf("Freddy", StringComparison.OrdinalIgnoreCase) >= 0).ToArray();
                Verify(personal.Length > 0, "Find personal Freddy titles");
                titles.AddRange(personal);
            }

            foreach (var game in titles)
            {
                Verify(FreddyEasterEgg.IsFreddyGame(game), "Match " + game.Name);
                var book = new ActivityBook();
                var now = DateTime.UtcNow.Ticks;
                var sample = new[] { new RunningGame { GameId = game.Id, Instance = "test-instance", StartedUtcTicks = now } };
                book.Observe(sample, TimeSpan.TicksPerSecond, now);
                var launches = book.TakeNewLaunches();
                Verify(launches.SequenceEqual(new[] { game.Id }), "Record initial session for " + game.Name);
                int naturalHits = 0;
                for (int value = 0; value < 100; value++)
                {
                    var roll = new FixedRoll(value);
                    var prefs = new LibraryPreferences();
                    if (FreddyEasterEgg.TryArm(prefs, book, new[] { game }, launches, roll)) naturalHits++;
                    if (roll.Calls != 1) throw new InvalidOperationException("Expected one natural roll for " + game.Name);
                }
                Verify(naturalHits == 1, "Exactly one successful roll out of 100 for " + game.Name);
                var prime = new LibraryPreferences { FreddyScarePrimed = true };
                var noRoll = new FixedRoll(99);
                Verify(FreddyEasterEgg.TryArm(prime, book, new[] { game }, launches, noRoll) &&
                    prime.FreddyScareTarget == game.Id && !prime.FreddyScarePrimed && noRoll.Calls == 0, "Prime once for " + game.Name);
                book.Observe(sample, 2 * TimeSpan.TicksPerSecond, now + TimeSpan.TicksPerSecond);
                Verify(book.TakeNewLaunches().Length == 0, "Skip subsequent tracking samples for " + game.Name);

                var path = Path.Combine(root, "freddy-pending.json");
                prime.Save(path);
                var reopened = LibraryPreferences.Load(path, strict: true);
                Verify(reopened.FreddyScareTarget == game.Id && !reopened.FreddyScareSeen, "Restore pending scare for " + game.Name);
                Verify(!FreddyEasterEgg.TryArm(reopened, book, new[] { game }, launches, new FixedRoll(0)), "Retain the pending game until completion");
                FreddyEasterEgg.Complete(reopened, game.Id);
                reopened.Save(path);
                var triggered = LibraryPreferences.Load(path, strict: true);
                Verify(triggered.FreddyScareTarget == null && triggered.FreddyScareSeen, "Consume the scare only when completed");
            }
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
