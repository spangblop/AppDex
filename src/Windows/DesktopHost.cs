using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace GameShelf
{
    internal sealed class DesktopHost
    {
        private readonly LibraryWindow window;
        private readonly string file = Path.Combine(AppBuild.DataDirectory, "activity.json");
        private readonly int session;
        private readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        private ActivityBook book;
        private long lastSave;
        private bool exiting;
        private string trackingError;
        private QuickLaunchWindow quickLaunch;
        private bool keepQuickLaunchWarm;
        private DispatcherOperation pendingQuickLaunchPreload;
        private MemoryMappedViewAccessor activityHandoff;

        [STAThread]
        public static void Main(string[] args)
        {
#if !APPDEX_MANUAL_DOWNLOAD
            if (AppUpdateInstaller.HandleArguments(args)) return;
#endif
            if (ReducedMemoryTray.TryRunWindow(args)) return;
            bool atSignIn = args.Contains(StartupRegistration.Argument, StringComparer.OrdinalIgnoreCase);
            string name = @"Local\" + AppBuild.Name + "-" + WindowsIdentity.GetCurrent().User.Value;
            bool first;
            bool restartAfterReset = false;
            using (var signal = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-open"))
            using (var instance = new Mutex(true, name, out first))
            {
                if (!first)
                {
                    if (!atSignIn) signal.Set();
                    return;
                }
                try
                {
                    if (ApplyPendingRemoval()) return;
                    ApplyPendingDataReset();
                }
                catch (Exception error)
                {
                    AppError.ShowDialog("Couldn't reset app data. " + error.Message, AppBuild.Name);
                    return;
                }
                try { LibraryBackup.ApplyPending(AppBuild.DataDirectory); }
                catch (Exception error)
                {
                    AppError.ShowDialog("Couldn't restore the AppDex backup. " + error.Message, AppBuild.Name);
                    if (!Directory.Exists(AppBuild.DataDirectory)) return;
                }
                try { LibraryPreferences.RecoverAfterDowngrade(AppBuild.DataDirectory); }
                catch (Exception error) { AppError.ShowDialog("Couldn't recover newer settings from before the downgrade. " + error.Message, AppBuild.Name); }
                var preferences = LibraryPreferences.Load(Path.Combine(AppBuild.DataDirectory, "preferences.json"));
                if (preferences.ReducedTrayMemory && !AppBuild.IsPreview)
                    ReducedMemoryTray.Run(signal, atSignIn, preferences, AppBuild.DataDirectory);
                else RunStandalone(signal, atSignIn, preferences);
                try { restartAfterReset = !ApplyPendingRemoval() && ApplyPendingDataReset(); }
                catch (Exception error) { AppError.ShowDialog("Couldn't reset app data. " + error.Message, AppBuild.Name); }
                instance.ReleaseMutex();
            }
            if (restartAfterReset)
            {
                try { using (Process.Start(new ProcessStartInfo(typeof(DesktopHost).Assembly.Location) { UseShellExecute = true })) { } }
                catch (Exception error) { AppError.ShowDialog("App data was reset. Reopen AppDex manually. " + error.Message, AppBuild.Name); }
            }
        }

        private static bool ApplyPendingDataReset()
        {
            if (!AppDataReset.ApplyPending(AppBuild.DataDirectory)) return false;
            try
            {
                var startup = new StartupRegistration(Environment.GetFolderPath(Environment.SpecialFolder.Startup), typeof(DesktopHost).Assembly.Location);
                if (startup.IsRegistered()) startup.SetRegistered(false);
            }
            catch (Exception error)
            {
                AppError.ShowDialog("App data was reset, but couldn't reset the startup shortcut. " + error.Message, AppBuild.Name);
            }
            return true;
        }

        private static bool ApplyPendingRemoval()
        {
            if (!AppDataReset.ApplyPendingRemoval(AppBuild.DataDirectory)) return false;
            string executable = typeof(DesktopHost).Assembly.Location;
            try
            {
                var startup = new StartupRegistration(Environment.GetFolderPath(Environment.SpecialFolder.Startup), executable);
                startup.SetRegistered(false);
            }
            catch (Exception error)
            {
                AppError.ShowDialog("AppDex is closing, but its startup shortcut could not be removed. " + error.Message, AppBuild.Name);
            }
            try
            {
                using (Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + executable + "\"") { UseShellExecute = true })) { }
            }
            catch (Exception error)
            {
                AppError.ShowDialog("Delete the executable after AppDex closes: " + executable +
                    "\n" + error.Message, AppBuild.Name);
            }
            return true;
        }
        private static void RunStandalone(WaitHandle signal, bool atSignIn, LibraryPreferences preferences)
        {
            var app = CreateApplication();
            new DesktopHost(preferences).Run(app, signal, atSignIn);
        }

        private static Application CreateApplication()
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            // Startup work can await before Application.Run has installed its dispatcher context.
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
            return app;
        }

        internal static void RunReducedMemoryWindow(EventWaitHandle signal, MemoryMappedViewAccessor activityHandoff, Process owner, string[] request)
        {
            var app = CreateApplication();
            var preferences = LibraryPreferences.Load(Path.Combine(AppBuild.DataDirectory, "preferences.json"));
            var host = new DesktopHost(preferences) { activityHandoff = activityHandoff };
            host.window.UpdateTrayCoordinator = owner;
            host.window.TrayPolls = activityHandoff;
            host.window.LastTrayWorkingSet = ReducedMemoryTray.ReadLastTrayWorkingSet(activityHandoff);
            host.Run(app, signal, false, request);
        }

        private DesktopHost(LibraryPreferences preferences)
        {
            window = new LibraryWindow(preferences);
            using (var current = Process.GetCurrentProcess()) session = current.SessionId;
        }

        private void Run(Application app, WaitHandle signal, bool atSignIn, string[] reducedMemoryRequest = null)
        {
            bool openingQuickLaunch = reducedMemoryRequest?.FirstOrDefault() == "quick";
            keepQuickLaunchWarm = reducedMemoryRequest == null && !AppBuild.IsPreview;
            using (var icon = Icon.ExtractAssociatedIcon(typeof(DesktopHost).Assembly.Location))
            using (var menu = new Forms.ContextMenuStrip())
            using (var tray = new Forms.NotifyIcon { Icon = icon, Text = AppBuild.Name + " · Playtime tracking", ContextMenuStrip = menu })
            using (var hotkeys = new LaunchHotkeys(ShowQuickLaunch, LaunchFromShortcut,
                window.QuickLaunchModifiers, window.QuickLaunchKey))
            using (var controller = new ControllerInput(ActiveControllerWindow, HandleController))
            {
#if !APPDEX_MANUAL_DOWNLOAD
                var updateNotices = new UpdateTrayNotifications(tray, ShowLibrary, activityHandoff);
                updateNotices.SetEnabled(window.UpdateNotificationsEnabled);
                window.UpdateFound = updateNotices.Notify;
                window.UpdateNotificationTest = updateNotices.ScheduleTest;
                window.UpdateNotificationPreferenceChanged = updateNotices.SetEnabled;
                tray.BalloonTipClicked += delegate { ShowLibrary(); };
#endif
                Action quit = delegate
                {
                    if (exiting) return;
                    exiting = true;
                    app.Shutdown();
                };
                menu.Items.Add("Open " + AppBuild.Name, null, delegate { ShowLibrary(); });
                var quickItem = menu.Items.Add("Quick launch", null, delegate { ShowQuickLaunch(); });
                Action updateQuickLabel = delegate
                {
                    string shortcut = hotkeys.QuickLaunchRegistered ? hotkeys.QuickLaunchLabel : null;
                    quickItem.Text = shortcut == null ? "Quick launch" : "Quick launch (" + shortcut + ")";
                    window.SetQuickLaunchHint(shortcut);
                };
                updateQuickLabel();
                window.RegisterQuickShortcut = (modifiers, key) =>
                {
                    string error = hotkeys.SetQuickLaunch(window.Games, modifiers, key);
                    if (error == null) updateQuickLabel();
                    return error;
                };
                menu.Items.Add("Quit " + AppBuild.Name, null, delegate { quit(); });
                window.QuitRequested += quit;
                window.ResetActivityRequested += ResetGameActivity;
                window.WebsiteOpened += RecordWebsiteOpen;
                window.SaveActivityRequested += () => book?.Save(file);
                window.StartAutomaticBackups();
                window.RefreshActivityRequested += () => Record(false);
                window.ValidateGameShortcut = (game, modifiers, key) => hotkeys.Validate(window.Games, game, modifiers, key);
                window.ValidateGameShortcuts = (game, draft) => hotkeys.ValidateDraft(window.Games, game, draft);
                window.ResumeGame = ResumeRunningGame;
                hotkeys.LaunchProfile = LaunchProfileFromShortcut;
                hotkeys.Capture = window.CaptureRegisteredShortcut;
                Action refreshShortcuts = delegate
                {
                    string warning = hotkeys.Refresh(window.Games);
                    if (warning != null) window.Announce(warning);
                };
                window.GameShortcutsChanged += refreshShortcuts;
                window.LibraryChanged += () => quickLaunch?.UpdateLibrary(window.Games, window.QuickLaunchLook, window.PinnedGameIds);
                window.QuickLaunchLookChanged += delegate
                {
                    quickLaunch?.Close();
                    QueueQuickLaunchPreload();
                };
                window.HiddenLaunchError += message => AppError.ShowTray(message, tray);
                tray.MouseClick += delegate(object sender, Forms.MouseEventArgs e)
                {
                    if (e.Button == Forms.MouseButtons.Left) ShowLibrary();
                };
                tray.Visible = true;
                window.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e)
                {
                    if (exiting) return;
                    e.Cancel = true;
                    if (window.QuitOnWindowClose) window.ConfirmQuit();
                    else window.Hide();
                };
                app.SessionEnding += delegate { exiting = true; };
                var waiter = ThreadPool.RegisterWaitForSingleObject(signal, delegate
                {
                    window.Dispatcher.BeginInvoke(new Action(ShowLibrary));
                }, null, Timeout.Infinite, false);
                timer.Tick += delegate
                {
#if !APPDEX_MANUAL_DOWNLOAD
                    updateNotices.Tick();
#endif
                    Record(false, background: true);
                    if (reducedMemoryRequest != null && !exiting && !window.IsVisible && quickLaunch == null &&
                        !window.HasPendingLaunch && !window.HasBackupOperation && !window.HasFeedbackSubmission
#if !APPDEX_MANUAL_DOWNLOAD
                        && !updateNotices.IsShowing
#endif
                        )
                    {
                        exiting = true;
                        app.Shutdown(ReducedMemoryTray.SleepExitCode);
                    }
                };
                app.Exit += delegate
                {
                    timer.Stop();
                    window.FinishAutomaticBackup();
#if !APPDEX_MANUAL_DOWNLOAD
                    updateNotices.Close();
#endif
                    try { window.FlushPreferences(); }
                    catch (Exception error)
                    {
                        AppError.ShowExitDialog("Couldn't save the latest settings. " + error.Message, AppBuild.Name);
                    }
                    Record(true);
                    waiter.Unregister(null);
                    tray.Visible = false;
                };
                bool deferProcessScan = openingQuickLaunch || keepQuickLaunchWarm;
                if (deferProcessScan) RestoreLastActivity();
                else Record(false);
                refreshShortcuts();
                if (window.QuickLaunchKey != 0 && !hotkeys.QuickLaunchRegistered)
                    window.AnnounceError(hotkeys.QuickLaunchLabel + " is unavailable. Use Quick launch from the AppDex tray menu.");
                timer.Start();
                app.MainWindow = window;
                if (keepQuickLaunchWarm)
                {
                    window.EnableLibraryPreload();
                    QueueQuickLaunchPreload();
                }
                if (reducedMemoryRequest != null && reducedMemoryRequest.Length != 0)
                {
                    if (openingQuickLaunch) ShowQuickLaunch();
                    else if (reducedMemoryRequest.Length == 3 && reducedMemoryRequest[0] == "game" &&
                        int.TryParse(reducedMemoryRequest[2], out int profileIndex))
                    {
                        string gameId = Encoding.UTF8.GetString(Convert.FromBase64String(reducedMemoryRequest[1]));
                        var game = window.Games.FirstOrDefault(item => item.Id == gameId);
                        if (game != null)
                            LaunchProfileFromShortcut(game, profileIndex < 0 ? window.PreferredInstance(game) : game.Settings.LaunchProfiles.ElementAtOrDefault(profileIndex));
                    }
                }
                else if (!atSignIn || !window.StartupInTray) window.Show();
                if (deferProcessScan)
                {
                    window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
                    {
                        if (!exiting) Record(false, background: true);
                    }));
                }
#if !APPDEX_MANUAL_DOWNLOAD
                window.StartUpdateChecks();
#endif
                int exitCode = app.Run();
                if (reducedMemoryRequest != null) Environment.ExitCode = exitCode;
            }
        }

        private void ShowLibrary()
        {
            if (exiting) return;
            window.Show();
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
        }

        private void ShowQuickLaunch()
        {
            if (exiting) return;
            if (quickLaunch?.IsVisible == true) { quickLaunch.Dismiss(); return; }
            if (quickLaunch == null) CreateQuickLaunch(prewarm: false);
            quickLaunch.Present();
        }

        private void QueueQuickLaunchPreload()
        {
            if (!keepQuickLaunchWarm || exiting || quickLaunch != null || pendingQuickLaunchPreload != null) return;
            pendingQuickLaunchPreload = window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
            {
                pendingQuickLaunchPreload = null;
                if (!exiting && quickLaunch == null) CreateQuickLaunch(prewarm: true);
            }));
        }

        private void CreateQuickLaunch(bool prewarm)
        {
            quickLaunch = new QuickLaunchWindow(window.Games, LaunchProfileFromShortcut, window.CancelPendingLaunch, window.PreferredInstance,
                window.ShouldAskQuickLaunchInstance, window.SetAskQuickLaunchInstance,
                window.DefaultInstanceId, window.SetDefaultInstance, window.InstanceBadgeLabel, ShowLibrary,
                ShowQuickLaunchCustomization, window.QuickLaunchLook,
                game => Task.Run(() => GameProcesses.RequestClose(game, session)), window.PinnedGameIds);
            quickLaunch.Closed += delegate
            {
                quickLaunch = null;
                QueueQuickLaunchPreload();
            };
            if (keepQuickLaunchWarm) quickLaunch.Prepare(prewarm);
        }

        private void ShowQuickLaunchCustomization()
        {
            if (exiting) return;
            ShowLibrary();
            window.OpenQuickLaunchCustomization();
        }

        private Window ActiveControllerWindow()
        {
            if (exiting) return null;
            if (quickLaunch?.IsActive == true) return quickLaunch;
            return window.IsActive ? window : null;
        }

        private void HandleController(Window active, ControllerCommand command)
        {
            if (active is QuickLaunchWindow quick) quick.HandleController(command);
            else if (command == ControllerCommand.Search) ShowQuickLaunch();
            else window.HandleController(command);
        }

        private async Task<bool> ResumeRunningGame(Game game)
        {
            IntPtr target = await Task.Run(() => GameProcesses.FindRunningWindow(game, session));
            return !exiting && GameProcesses.BringForward(target);
        }

        private void LaunchFromShortcut(Game game) => LaunchProfileFromShortcut(game, window.PreferredInstance(game));

        private void LaunchProfileFromShortcut(Game game, LaunchProfile profile)
        {
            if (exiting) return;
            quickLaunch?.Dismiss();
            if (!game.Playing && window.ShortcutNeedsLibrary(game, profile)) ShowLibrary();
            window.LaunchFromShortcutProfile(game, profile);
        }

        private bool scanningActivity;
        private int sampleRevision;

        private async void Record(bool flush, bool background = false)
        {
            if (background && scanningActivity) return;
            int revision = sampleRevision;
            try
            {
                ActivityBook.ProcessScan scan = null;
                if (background)
                {
                    scanningActivity = true;
                    LoadActivityBook();
                    scan = book.PreparePoll(window.Games);
                    await Task.Run(() => scan.Read(session));
                    if (exiting || revision != sampleRevision || !scan.IsCurrent(window.Games)) return;
                }
                long now = SampleActivity(out bool changed, scan);
                if (!exiting) window.ShowActivity(book);
                if (flush || changed || now - lastSave >= TimeSpan.FromSeconds(30).Ticks)
                {
                    book.Save(file);
                    lastSave = now;
                }
                if (flush) activityHandoff?.Write(0, now);
                if (trackingError != null) window.Announce("Activity tracking resumed.");
                trackingError = null;
            }
            catch (Exception error)
            {
                if (background && exiting) return;
                if (error.Message != trackingError) window.AnnounceError("Couldn't update app activity. " + error.Message);
                trackingError = error.Message;
            }
            finally { if (background) scanningActivity = false; }
        }

        private long SampleActivity(out bool changed, ActivityBook.ProcessScan scan = null)
        {
            sampleRevision++;
            LoadActivityBook();
            PollingDiagnostics.Record(PollSource.Playtime);
            return book.ObserveLibrary(window.Games, session, out changed, scan);
        }

        private void LoadActivityBook()
        {
            if (book != null) return;
            book = ActivityBook.Load(file);
            if (activityHandoff != null) book.ResumeSampling(ReducedMemoryTray.TakeActivityHandoff(activityHandoff));
        }

        private void RestoreLastActivity()
        {
            try
            {
                LoadActivityBook();
                window.ShowActivity(book);
            }
            catch (Exception error)
            {
                trackingError = error.Message;
                window.AnnounceError("Couldn't load app activity. " + error.Message);
            }
        }

        private void ResetGameActivity(Game game)
        {
            // Refresh the active process identities and start the next playtime sample at the reset time.
            SampleActivity(out _);
            book.ResetGame(game.Id, file);
            window.ShowActivity(book);
        }

        private void RecordWebsiteOpen(Game game)
        {
            try
            {
                if (book == null) book = ActivityBook.Load(file);
                book.RecordWebsiteOpen(game.Id);
                book.Save(file);
                window.ShowActivity(book);
            }
            catch (Exception error) { window.AnnounceError("Couldn't record website launch. " + error.Message); }
        }
    }
}
