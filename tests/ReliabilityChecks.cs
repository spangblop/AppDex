using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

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
                if (args.Length == 2 && args[0] == "--startup-threading")
                {
                    CheckStartupThreading(root, args[1]);
                    return 0;
                }
                CheckSettings(root);
                CheckBackups(root);
                CheckGameBackgroundArtwork(root);
                CheckDowngradeRecovery(root);
                CheckSessions(root);
                CheckImports(root);
                CheckCurseForge(root);
                CheckSteamPlaytime(root);
                CheckHistoricalProfiles(root);
                CheckNewImports(root);
#if !APPDEX_MANUAL_DOWNLOAD
                CheckUpdatePolling();
#endif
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

        private static void CheckHistoricalProfiles(string root)
        {
            string source = @"C:\Users\noah2\AppData\Local\AppDex";
            var folders = Directory.GetDirectories(Path.Combine(source, "Version backups")).Concat(new[] { source });
            foreach (string folder in folders)
            {
                string copy = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
                foreach (string file in new[] { "library.json", "websites.json", "preferences.json", "activity.json", "steam-location.json" })
                {
                    string original = Path.Combine(folder, file);
                    if (File.Exists(original)) File.Copy(original, Path.Combine(copy, file));
                }
                string settingsPath = Path.Combine(copy, "preferences.json");
                string activityPath = Path.Combine(copy, "activity.json");
                var prefs = LibraryPreferences.Load(settingsPath, strict: true);
                var catalog = new GameCatalog(copy, prefs);
                Verify(catalog.LoadError == null, "Open historical profile: " + Path.GetFileName(folder));
                var activity = ActivityBook.Load(activityPath);
                prefs.Save(settingsPath);
                activity.Save(activityPath);
                var loadedPrefs = LibraryPreferences.Load(settingsPath, strict: true);
                var loadedCatalog = new GameCatalog(copy, loadedPrefs);
                var loadedActivity = ActivityBook.Load(activityPath);
                Verify(loadedCatalog.LoadError == null && catalog.Games.Select(game => game.Id).SequenceEqual(loadedCatalog.Games.Select(game => game.Id)) &&
                    prefs.Pins.SequenceEqual(loadedPrefs.Pins) && prefs.Order.SequenceEqual(loadedPrefs.Order) &&
                    activity.Games.Count == loadedActivity.Games.Count && activity.Games.All(pair =>
                        loadedActivity.Games.TryGetValue(pair.Key, out GameActivity value) && value.PlayTicks == pair.Value.PlayTicks &&
                        value.Launches == pair.Value.Launches && (value.Sessions?.Count ?? 0) == (pair.Value.Sessions?.Count ?? 0)),
                    "Preserve library identities, settings and playtime on roundtrip: " + catalog.Games.Count + " apps");
            }
        }

        private static void CheckNewImports(string root)
        {
            string folder = Directory.CreateDirectory(Path.Combine(root, "new-imports")).FullName;
            string exe = Path.Combine(folder, "Sample.exe");
            File.WriteAllText(exe, "test fixture only");
            var shortcut = DesktopShortcut.Read(exe);
            Verify(shortcut.App.Executable == exe && shortcut.Name == "Sample", "Import a dropped executable");
            string url = Path.Combine(folder, "Steam.url");
            File.WriteAllText(url, "[InternetShortcut]\nURL=steam://rungameid/620\n");
            Verify(DesktopShortcut.Read(url).SteamId() == 620, "Recognize a Steam desktop shortcut");
            string manifest = Path.Combine(folder, "game.item");
            string path = folder.Replace("\\", "\\\\");
            File.WriteAllText(manifest, "{\"DisplayName\":\"Sample\",\"AppName\":\"sample\",\"CatalogItemId\":\"item\",\"CatalogNamespace\":\"ns\",\"InstallLocation\":\"" + path + "\",\"LaunchExecutable\":\"Sample.exe\"}");
            var legacy = AppDiscovery.ScanEpic(folder, out bool complete);
            Verify(complete && legacy.Count == 1, "Discover legacy Epic manifest");
            string preview = Directory.CreateDirectory(Path.Combine(folder, "preview")).FullName;
            File.WriteAllText(Path.Combine(preview, "installations.jsonl"), "{\"version\":1}\n{\"installationId\":\"sample\",\"complete\":true,\"dir\":\"" + path + "\",\"platform\":\"Windows\",\"namespace\":\"ns\",\"itemId\":\"item\",\"artifactId\":\"sample\",\"launchExecutable\":\"Sample.exe\"}\n");
            var modern = AppDiscovery.ScanEpicPreview(preview, out complete);
            Verify(complete && modern.Count == 1 && modern[0].Uri == legacy[0].Uri, "Preserve Epic game identity across launcher migration");
            var catalog = new GameCatalog(Directory.CreateDirectory(Path.Combine(folder, "profile")).FullName);
            catalog.SyncEpic(legacy, true);
            var game = catalog.Games.Single();
            string id = game.Id;
            catalog.SyncEpic(modern, true);
            Verify(catalog.Games.Count == 1 && catalog.Games[0].Id == id, "Avoid duplicate games after Epic launcher migration");
            catalog.Remove(game);
            catalog.SyncEpic(modern, true);
            Verify(catalog.Games.Count == 0, "Respect previously removed Epic games");
            catalog.RestoreRemovedOnSync(false, true);
            catalog.SyncEpic(modern, true);
            Verify(catalog.Games.Count == 1 && catalog.Games[0].Id == id, "Restore previously removed Epic game without losing identity");
        }

        private static void Expect<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new InvalidOperationException("Expected " + typeof(T).Name);
        }

        private static void CheckStartupThreading(string root, string executable)
        {
            // Load the real release assembly so the test also exercises its WPF resources.
            var release = Assembly.LoadFrom(Path.GetFullPath(executable));
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var catalogType = release.GetType("GameShelf.GameCatalog", throwOnError: true);
            var windowType = release.GetType("GameShelf.LibraryWindow", throwOnError: true);
            string profile = Directory.CreateDirectory(Path.Combine(root, "startup-threading")).FullName;
            var catalog = Activator.CreateInstance(catalogType, new object[] { profile });
            var constructor = windowType.GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)
                .Single(item => item.GetParameters().Length == 2);
            var window = (Window)constructor.Invoke(new[] { null, catalog });
            try
            {
                string startupFolder = Directory.CreateDirectory(Path.Combine(root, "startup-registration")).FullName;
                string startupLink = Path.Combine(startupFolder, "AppDex.lnk");
                var startupType = release.GetType("GameShelf.StartupRegistration", throwOnError: true);
                var registration = Activator.CreateInstance(startupType, BindingFlags.Instance | BindingFlags.NonPublic,
                    null, new object[] { startupFolder, Path.GetFullPath(executable) }, null);
                var initializeStartup = windowType.GetMethod("InitializeStartupPicker", BindingFlags.Instance | BindingFlags.NonPublic);
                var startupPicker = (ComboBox)window.FindName("StartupPicker");
                initializeStartup.Invoke(window, new[] { registration });
                Verify(startupPicker.SelectedIndex == (int)StartupMode.LaunchApp && File.Exists(startupLink),
                    "Fresh profiles default to Launch app at Windows sign-in");
                initializeStartup.Invoke(window, new[] { registration });
                Verify(startupPicker.SelectedIndex == (int)StartupMode.LaunchApp && File.Exists(startupLink),
                    "Existing Launch app startup mode is preserved");
                startupPicker.SelectedIndex = (int)StartupMode.None;
                initializeStartup.Invoke(window, new[] { registration });
                Verify(startupPicker.SelectedIndex == (int)StartupMode.None && !File.Exists(startupLink),
                    "An existing disabled startup choice remains disabled");

                startupPicker.SelectedIndex = (int)StartupMode.LaunchInTray;
                Verify(File.Exists(startupLink), "Users can opt in to launch in the tray at Windows sign-in");
                initializeStartup.Invoke(window, new[] { registration });
                Verify(startupPicker.SelectedIndex == (int)StartupMode.LaunchInTray && File.Exists(startupLink),
                    "Existing startup registrations and tray preference are preserved");

                File.Delete(startupLink);
                initializeStartup.Invoke(window, new[] { registration });
                Verify(startupPicker.SelectedIndex == (int)StartupMode.None && !File.Exists(startupLink),
                    "A startup shortcut removed outside AppDex is not recreated");

                var status = (TextBlock)window.FindName("Status");
                var toast = (TextBlock)window.FindName("LaunchNoticeText");
                var syncErrors = (Dictionary<string, string>)windowType.GetField("syncErrors",
                    BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
                var refresh = windowType.GetMethod("RefreshStore", BindingFlags.Instance | BindingFlags.NonPublic)
                    .MakeGenericMethod(typeof(int));
                void StartWithoutContext(Func<int> scan, Func<int, bool> apply)
                {
                    var context = SynchronizationContext.Current;
                    SynchronizationContext.SetSynchronizationContext(null);
                    try { refresh.Invoke(window, new object[] { "Steam", scan, apply }); }
                    finally { SynchronizationContext.SetSynchronizationContext(context); }
                }

                const string marker = "Startup sync regression marker";
                bool appliedFailedScan = false;
                StartWithoutContext(() => { Thread.Sleep(25); throw new IOException(marker); },
                    value => { appliedFailedScan = true; return false; });
                bool reported = WaitForDispatcher(() => syncErrors.TryGetValue("Steam", out string message) && message == marker &&
                    (status.Text.Contains(marker) || toast.Text.Contains(marker)));
                if (!reported) Console.Error.WriteLine("Startup sync diagnostic: " + string.Join(", ", syncErrors.Values) +
                    " / " + status.Text + " / " + toast.Text);
                Verify(reported && !appliedFailedScan,
                    "A startup scan failure is reported on the WPF dispatcher without crashing");

                bool workerThread = false, applied = false, correctThread = false;
                StartWithoutContext(() => { Thread.Sleep(25); workerThread = !window.Dispatcher.CheckAccess(); return 42; }, value =>
                {
                    correctThread = window.Dispatcher.CheckAccess();
                    applied = value == 42;
                    return false;
                });
                Verify(WaitForDispatcher(() => applied) && workerThread && correctThread,
                    "A failed startup scan can retry and apply data on the UI thread");

                var drawer = (ContentControl)window.FindName("DrawerContent");
                var openWhatsNew = windowType.GetMethod("OpenWhatsNew", BindingFlags.Instance | BindingFlags.NonPublic);
                UniformGrid WhatsNewCards()
                {
                    openWhatsNew.Invoke(window, null);
                    return (UniformGrid)((DockPanel)drawer.Content).Children.OfType<ScrollViewer>().Single().Content;
                }
                var cards = WhatsNewCards();
                Verify(cards.Children.Count == 3 && cards.Children.OfType<Button>().Select(AutomationProperties.GetName)
                    .SequenceEqual(new[] { "Automatic backups", "Improved shortcuts", "Custom background artwork" }),
                    "What's New contains only the three approved features");
                Verify(cards.Children.OfType<Button>().All(button => ((DockPanel)button.Content).Children.OfType<Border>()
                    .Single().Child is Image preview && preview.Source != null), "Every What's New feature has a screenshot");
                void OpenCard(string title)
                {
                    var card = WhatsNewCards().Children.OfType<Button>().Single(button => AutomationProperties.GetName(button) == title);
                    card.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                OpenCard("Automatic backups");
                Verify(((TextBlock)window.FindName("DrawerTitle")).Text == "Backup and restore", "Backup tools are reachable from What's New");
                OpenCard("Custom background artwork");
                var artworkSettings = (UserControl)drawer.Content;
                Verify(WaitForDispatcher(() => ((FrameworkElement)artworkSettings.FindName("ArtworkSettingsPanel")).Visibility == Visibility.Visible),
                    "Background customization can be opened from What's New");
                OpenCard("Improved shortcuts");
                Verify(!(bool)windowType.GetField("panelOpen", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window),
                    "Shortcut feature closes the panel for drag-and-drop importing");
                windowType.GetMethod("ShowSettings", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(window, new object[] { false, null, false, true });
                var settings = (UserControl)drawer.Content;
                Verify(settings.FindName("EpicSyncToggle") is CheckBox, "Epic sync settings are available");
                var gamesToggle = (CheckBox)settings.FindName("SteamSyncToggle");
                var playtimeToggle = (CheckBox)settings.FindName("SteamPlaytimeToggle");
                Verify(gamesToggle.IsChecked == false && playtimeToggle.IsChecked == false && playtimeToggle.Visibility == Visibility.Visible,
                    "Steam playtime is independently available and off on a fresh profile");
                playtimeToggle.IsChecked = true;
                Verify(gamesToggle.IsChecked == false && playtimeToggle.IsChecked == true, "Enable playtime without importing Steam games");
                playtimeToggle.IsChecked = false;
                var updateToggle = (CheckBox)settings.FindName("UpdateNotificationsToggle");
                Verify(updateToggle.IsChecked == true, "Update notification settings are reachable and enabled by default");
                windowType.GetMethod("OpenCredits", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(window, new object[] { null, null });
                Verify(((TextBlock)window.FindName("DrawerTitle")).Text == "Credits", "Open Credits");

                foreach (string resource in new[] { "Assets/EasterEgg2Face.jpg", "Assets/EasterEgg2Scare.jpg", "Assets/ModProviders/Thunderstore-setup-error.jpg", "Assets/MorphoReveal.jpg" })
                {
                    var data = Application.GetResourceStream(new Uri("pack://application:,,,/AppDex;component/" + resource));
                    Verify(data != null && data.Stream.Length > 0, "Read embedded resource " + resource);
                    data.Stream.Dispose();
                }
            }
            finally
            {
                windowType.GetMethod("FlushPreferences", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(window, null);
                window.Close();
                app.Shutdown();
            }
        }

        private static bool WaitForDispatcher(Func<bool> ready)
        {
            if (ready()) return true;
            var frame = new DispatcherFrame();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
            timer.Tick += delegate { if (ready() || clock.Elapsed >= TimeSpan.FromSeconds(5)) frame.Continue = false; };
            timer.Start();
            try { Dispatcher.PushFrame(frame); }
            finally { timer.Stop(); }
            return ready();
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
            prefs.Sort = 3;
            prefs.Save(path);
            Verify(LibraryPreferences.Load(path, strict: true).Sort == 3, "Last played sort persists in preferences");
            prefs.Sort = 4;
            prefs.AlphabeticalSortDescending = true;
            prefs.Save(path);
            var alphabetical = LibraryPreferences.Load(path, strict: true);
            Verify(alphabetical.Sort == 4 && alphabetical.AlphabeticalSortDescending, "Alphabetical sorting and reverse direction persist");
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes("{\"items\":[{\"id\":620,\"name\":\"Portal 2\"}]}")))
                Verify(SteamLibrary.ReadArtworkSearch(stream).Single().ToString() == "Portal 2", "Artwork search displays the matching game title");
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

        private static void CheckDowngradeRecovery(string root)
        {
            string folder = Directory.CreateDirectory(Path.Combine(root, "downgrade")).FullName;
            string file = Path.Combine(folder, "preferences.json");
            var newer = new LibraryPreferences { Sort = 1, DisableAutomaticBackups = true,
                LibraryPageLimit = 23, ArtworkBackgroundLayout = BackgroundArtworkLayout.Full };
            newer.QuickLaunchLook.RecentlyPlayedOnly = true;
            newer.Save(file);
            LibraryPreferences.PreserveBeforeDowngrade(folder);
            new LibraryPreferences { Sort = 2 }.Save(file);
            LibraryPreferences.RecoverAfterDowngrade(folder);
            var recovered = LibraryPreferences.Load(file, strict: true);
            Verify(recovered.Sort == 2 && recovered.LibraryPageSize == 23 && recovered.DisableAutomaticBackups &&
                recovered.ArtworkBackgroundLayout == BackgroundArtworkLayout.Full && recovered.QuickLaunchLook.RecentlyPlayedOnly,
                "Recover 1.3 preferences without losing older-build changes");
            Verify(!File.Exists(Path.Combine(folder, "preferences-before-downgrade.json")), "Consume downgrade preference recovery once");
#if !APPDEX_MANUAL_DOWNLOAD
            string executable = Path.Combine(root, "test-app.exe");
            File.WriteAllText(executable, "test fixture");
            string artwork = Guid.NewGuid().ToString("N") + ".png";
            Directory.CreateDirectory(Path.Combine(folder, "Pictures"));
            File.WriteAllBytes(Path.Combine(folder, "Pictures", artwork), Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a7i8AAAAASUVORK5CYII="));
            AppUpdateInstaller.SaveVersionBackup(folder, executable, Guid.NewGuid().ToString("N"));
            string backup = Directory.GetFiles(Path.Combine(folder, "Version backups"), "*.appdexbackup", SearchOption.AllDirectories).Single();
            string restored = Path.Combine(root, "v");
            LibraryBackup.StageRestore(restored, backup);
            LibraryBackup.ApplyPending(restored);
            Verify(LibraryPreferences.Load(Path.Combine(restored, "preferences.json"), strict: true).LibraryPageSize == 23 &&
                File.Exists(Path.Combine(restored, "Pictures", artwork)),
                "Version backup contains a restorable full profile");
            string report = AppUpdateInstaller.FormatFailureReport(new Version(1, 2, 7), "Installing and restarting", new IOException(), false);
            Verify(AppUpdateInstaller.TryWriteFailureReport(folder, report) && File.ReadAllText(Path.Combine(folder, "last-update-failure.txt")) == report,
                "Persist update failure details after the window exits");
#endif
        }

        private static void CheckGameBackgroundArtwork(string root)
        {
            string folder = Directory.CreateDirectory(Path.Combine(root, "art")).FullName;
            string executable = Path.Combine(folder, "fixture.exe");
            File.WriteAllText(executable, "test fixture");
            var catalog = new GameCatalog(folder);
            System.Windows.Media.Imaging.BitmapSource Image(int width) => System.Windows.Media.Imaging.BitmapSource.Create(
                width, 8, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, new byte[width * 8 * 4], width * 4);
            var game = catalog.SaveWithBackgroundArtwork(new GameSettings { Name = "Artwork fixture", Executable = executable }, Image(16), Image(32), true);
            Verify(((System.Windows.Media.Imaging.BitmapSource)game.Artwork).PixelWidth == 16 &&
                ((System.Windows.Media.Imaging.BitmapSource)catalog.ReadBackgroundArtwork(game.Id)).PixelWidth == 32,
                "Save separate cover and background artwork");
            game = catalog.Save(game.Settings.Copy(), Image(24));
            Verify(((System.Windows.Media.Imaging.BitmapSource)game.Artwork).PixelWidth == 24 && catalog.HasBackgroundArtwork(game.Id),
                "Updating the cover doesn't replace custom background artwork");
            string backup = Path.Combine(root, "art.appdexbackup");
            LibraryBackup.Export(folder, backup);
            string restored = Path.Combine(root, "ar");
            LibraryBackup.StageRestore(restored, backup);
            LibraryBackup.ApplyPending(restored);
            Verify(new GameCatalog(restored).HasBackgroundArtwork(game.Id), "Per-game background artwork survives backup and restore");
            var removal = catalog.RemoveForUndo(game);
            catalog.RestoreRemoval(removal);
            Verify(catalog.HasBackgroundArtwork(game.Id), "Undo removal retains background artwork");
            catalog.SaveWithBackgroundArtwork(game.Settings.Copy(), null, null, true);
            Verify(!catalog.HasBackgroundArtwork(game.Id) && ((System.Windows.Media.Imaging.BitmapSource)game.Artwork).PixelWidth == 24,
                "Reset background to app picture without changing cover artwork");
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

        private static void CheckSteamPlaytime(string root)
        {
            var prefs = new LibraryPreferences();
            Verify(!prefs.GlobalSteamPlaytime && !prefs.SteamPlaytimeLinked("steam-730"), "Steam playtime is off by default");
            prefs.SetSteamPlaytimeLink("steam-730", true);
            Verify(!prefs.SyncSteam && prefs.SteamPlaytimeLinked("steam-730") && !prefs.SteamPlaytimeLinked("steam-620"),
                "Link an individual Steam game independently");
            prefs.SetGlobalSteamPlaytime(true);
            Verify(!prefs.SyncSteam && prefs.SteamPlaytimeLinked("steam-620"), "Link all Steam playtime without game syncing");
            prefs.SetSteamPlaytimeLink("steam-620", false);
            Verify(!prefs.SteamPlaytimeLinked("steam-620") && prefs.SteamPlaytimeLinked("steam-730"), "Override an individual linked game");
            string file = Path.Combine(root, "steam-playtime-prefs.json");
            prefs.Save(file);
            var reopened = LibraryPreferences.Load(file, true);
            Verify(reopened.GlobalSteamPlaytime && !reopened.SteamPlaytimeLinked("steam-620"), "Restore Steam playtime preferences");

            string config = Path.Combine(root, "localconfig.vdf");
            File.WriteAllText(config, "\"UserLocalConfigStore\" { \"Software\" { \"Valve\" { \"Steam\" { \"apps\" { " +
                "\"730\" { \"Playtime\" \"123\" } \"620\" { \"Playtime\" \"0\" } \"10\" { \"Playtime\" \"invalid\" } } } } } }");
            var parser = typeof(SteamLibrary).GetMethod("ReadPlaytimeConfig", BindingFlags.Static | BindingFlags.NonPublic);
            var totals = (Dictionary<uint, long>)parser.Invoke(null, new object[] { config });
            Verify(totals.Count == 2 && totals[730] == 123 * TimeSpan.TicksPerMinute && totals[620] == 0,
                "Read Steam's cached minutes exactly and ignore invalid entries");
        }

#if !APPDEX_MANUAL_DOWNLOAD
        private sealed class TestReleaseFeed : HttpMessageHandler
        {
            internal readonly Version NewVersion;
            internal TestReleaseFeed()
            {
                var current = new Version(AppBuild.VersionNumber);
                NewVersion = new Version(current.Major, current.Minor, current.Build + 1);
            }
            internal bool Published;
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                var response = new HttpResponseMessage(HttpStatusCode.OK);
                if (request.RequestUri.AbsolutePath.EndsWith(".atom", StringComparison.Ordinal))
                {
                    response.Headers.ETag = new EntityTagHeaderValue(Published ? "\"new\"" : "\"old\"");
                    response.Content = new StringContent("<feed/>");
                }
                else
                {
                    string version = Published ? NewVersion.ToString(3) : "1.0.0";
                    string filename = "AppDex-" + version + "-Windows.zip";
                    string json = "[{\"tag_name\":\"v" + version + "\",\"draft\":false,\"assets\":[{\"name\":\"" + filename +
                        "\",\"state\":\"uploaded\",\"size\":1000,\"digest\":\"sha256:" + new string('a', 64) +
                        "\",\"browser_download_url\":\"https://github.com/spangblop/AppDex/releases/download/v" + version + "/" + filename + "\"}]}]";
                    response.Content = new StringContent(json, Encoding.UTF8, "application/json");
                }
                return Task.FromResult(response);
            }
        }

        private static void CheckUpdatePolling()
        {
            using (var feed = new TestReleaseFeed())
            using (var client = new HttpClient(feed))
            {
                var poller = new AppUpdates.Poller(client);
                Verify(poller.Check(CancellationToken.None).GetAwaiter().GetResult() == null, "Ignore an older release");
                feed.Published = true;
                var update = poller.Check(CancellationToken.None).GetAwaiter().GetResult();
                Verify(update?.Version == feed.NewVersion, "Detect a newly published update without restarting");
            }
        }
#endif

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
