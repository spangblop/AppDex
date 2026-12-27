using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Security.AccessControl;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Forms = System.Windows.Forms;

namespace GameShelf
{
    internal sealed class ReducedMemoryTray
    {
        internal const int SleepExitCode = 10;
        private const string WindowArgument = "--reduced-memory-window";
        private const string ViewSignalPrefix = @"Local\AppDex.ReducedMemory.Window.";
        private const int TrayWorkingSetOffset = sizeof(long);
        internal const int TrayPollsOffset = TrayWorkingSetOffset + sizeof(long);
        internal const int UpdateNotificationOffset = TrayPollsOffset + PollingDiagnostics.TrayBytes;
#if !APPDEX_MANUAL_DOWNLOAD
        private const int SharedStatusSize = UpdateNotificationOffset + UpdateTrayNotifications.SharedBytes;
#else
        private const int SharedStatusSize = UpdateNotificationOffset;
#endif
        private readonly string profileDirectory;
        private readonly string activityFile;
        private readonly int session;
        private readonly Forms.NotifyIcon tray;
        private readonly Forms.ToolStripItem quickItem;
        private readonly Forms.Timer timer;
        private readonly EventWaitHandle reveal;
        private readonly MemoryMappedViewAccessor activityHandoff;
        private readonly string viewId;
        private readonly HashSet<string> syncingStores = new HashSet<string>();
        private readonly Dictionary<string, string> syncErrors = new Dictionary<string, string>();
        private LaunchHotkeys hotkeys;
        private GameCatalog catalog;
        private ActivityBook activity;
        private string trackingError;
        private long lastSave;
        private long lastSample;
        private int ticksUntilSync;
        private bool scanningActivity;
        private Process window;
        private bool stopping;
        private bool syncSteam, syncEpic;
        private bool automaticBackupsDisabled, automaticBackupRunning;
        private Task automaticBackupTask;
        private DateTime nextAutomaticBackupCheck;
        private bool awaitingSteamIdentityScan;
#if !APPDEX_MANUAL_DOWNLOAD
        private readonly UpdateTrayNotifications updateNotices;
        private readonly AppUpdates.Poller updatePoller;
        private CancellationTokenSource updateCheck;
        private int ticksUntilUpdate;
#endif

        private ReducedMemoryTray(Forms.NotifyIcon tray, Forms.ToolStripItem quickItem, Forms.Timer timer,
            EventWaitHandle reveal, MemoryMappedViewAccessor activityHandoff, string viewId, string profileDirectory)
        {
            this.tray = tray;
            this.quickItem = quickItem;
            this.timer = timer;
            this.reveal = reveal;
            this.activityHandoff = activityHandoff;
            this.viewId = viewId;
            this.profileDirectory = profileDirectory;
#if !APPDEX_MANUAL_DOWNLOAD
            updateNotices = new UpdateTrayNotifications(tray, () => ShowWindow(), activityHandoff);
            updatePoller = new AppUpdates.Poller(tray: activityHandoff);
#endif
            activityFile = Path.Combine(profileDirectory, "activity.json");
            using (var process = Process.GetCurrentProcess()) session = process.SessionId;
        }

        internal static bool TryRunWindow(string[] args)
        {
            if (args.Length == 0 || args[0] != WindowArgument) return false;
            if (args.Length < 3 || !Guid.TryParseExact(args[1], "N", out _) || !int.TryParse(args[2], out int ownerId))
                return true;
            using (var owner = Process.GetProcessById(ownerId))
            using (var reveal = EventWaitHandle.OpenExisting(ViewSignalPrefix + args[1], EventWaitHandleRights.Synchronize))
            using (var shared = MemoryMappedFile.OpenExisting(ViewSignalPrefix + args[1] + ".Activity", MemoryMappedFileRights.ReadWrite))
            using (var sample = shared.CreateViewAccessor(0, SharedStatusSize))
                DesktopHost.RunReducedMemoryWindow(reveal, sample, owner, args.Skip(3).ToArray());
            return true;
        }

        internal static void Run(EventWaitHandle open, bool atSignIn, LibraryPreferences preferences, string profileDirectory)
        {
            string viewId = Guid.NewGuid().ToString("N");
            using (var reveal = new EventWaitHandle(false, EventResetMode.AutoReset, ViewSignalPrefix + viewId))
            using (var shared = MemoryMappedFile.CreateNew(ViewSignalPrefix + viewId + ".Activity", SharedStatusSize))
            using (var sample = shared.CreateViewAccessor(0, SharedStatusSize))
            using (var dispatch = new Forms.Control())
            using (var menu = new Forms.ContextMenuStrip())
            using (var icon = Icon.ExtractAssociatedIcon(typeof(ReducedMemoryTray).Assembly.Location))
            using (var tray = new Forms.NotifyIcon { Icon = icon, Text = AppBuild.Name + " · Playtime tracking", ContextMenuStrip = menu })
            using (var timer = new Forms.Timer())
            {
                menu.Items.Add("Open " + AppBuild.Name);
                var quick = menu.Items.Add("Quick launch");
                var quit = menu.Items.Add("Quit " + AppBuild.Name);
                var host = new ReducedMemoryTray(tray, quick, timer, reveal, sample, viewId, profileDirectory);
                menu.Items[0].Click += delegate { host.ShowWindow(); };
                quick.Click += delegate { host.ShowWindow("quick"); };
                quit.Click += delegate { host.Quit(); };
                tray.MouseClick += (sender, e) =>
                {
                    if (e.Button == Forms.MouseButtons.Left) host.ShowWindow();
                };
#if !APPDEX_MANUAL_DOWNLOAD
                tray.BalloonTipClicked += delegate { host.ShowWindow(); };
#endif
                timer.Tick += delegate { host.Tick(); };

                dispatch.CreateControl();
                var waiter = ThreadPool.RegisterWaitForSingleObject(open, delegate
                {
                    try { dispatch.BeginInvoke(new Action(() => host.ShowWindow())); }
                    catch (InvalidOperationException) { }
                }, null, Timeout.Infinite, false);
                try
                {
                    if (atSignIn && preferences.StartupInTray) host.ResumeTray(preferences);
                    else host.ShowWindow();
                    Forms.Application.Run();
                }
                finally
                {
                    waiter.Unregister(null);
                    host.StopTray();
                    host.window?.Dispose();
                }
            }
        }

        private void ResumeTray(LibraryPreferences preferences = null)
        {
            preferences = preferences ?? LibraryPreferences.Load(Path.Combine(profileDirectory, "preferences.json"));
            catalog = new GameCatalog(profileDirectory, preferences);
#if !APPDEX_MANUAL_DOWNLOAD
            updateNotices.SetEnabled(!preferences.DisableUpdateNotifications);
#endif
            syncSteam = preferences.SyncSteam;
            syncEpic = preferences.SyncEpic;
            automaticBackupsDisabled = preferences.DisableAutomaticBackups || preferences.LoadError != null;
            nextAutomaticBackupCheck = DateTime.UtcNow;
            awaitingSteamIdentityScan = syncEpic && catalog.NeedsSteamInstallDirectoryRepair;
            syncErrors.Clear();
            hotkeys = new LaunchHotkeys(() => ShowWindow("quick"), game => OpenGame(game, null),
                preferences.QuickLaunchModifiers ?? LaunchHotkeys.DefaultModifiers,
                preferences.QuickLaunchKey ?? LaunchHotkeys.DefaultKey, useNativeWindow: true);
            hotkeys.LaunchProfile = OpenGame;
            quickItem.Text = hotkeys.QuickLaunchRegistered ? "Quick launch (" + hotkeys.QuickLaunchLabel + ")" : "Quick launch";
            tray.Visible = true;
            string unavailable = hotkeys.Refresh(catalog.Games);
            if (unavailable != null) Notify(unavailable);
            Record(false);
            ticksUntilSync = 0;
#if !APPDEX_MANUAL_DOWNLOAD
            ticksUntilUpdate = 0;
#endif
            timer.Interval = 3000;
            timer.Start();
        }

        private void StopTray(bool handOffRecentSample = false)
        {
            if (hotkeys == null) return;
            // The window owns the profile after this handoff. Finish any in-flight backup first.
            try { automaticBackupTask?.GetAwaiter().GetResult(); }
            catch (Exception error) { if (!stopping) Notify("Automatic backup couldn't complete. " + error.Message); }
#if !APPDEX_MANUAL_DOWNLOAD
            updateCheck?.Cancel();
            updateNotices.Close();
#endif
            timer.Stop();
            Record(true, handOffRecentSample);
            hotkeys.Dispose();
            hotkeys = null;
            catalog = null;
            activity = null;
            lastSample = 0;
            tray.Visible = false;
        }

        private void OpenGame(Game game, LaunchProfile profile)
        {
            int index = profile == null ? -1 : game.Settings.LaunchProfiles.ToList().IndexOf(profile);
            string gameId = Convert.ToBase64String(Encoding.UTF8.GetBytes(game.Id));
            ShowWindow("game " + gameId + " " + index.ToString(CultureInfo.InvariantCulture));
        }

        private void ShowWindow(string request = "")
        {
            if (stopping) return;
            if (window != null)
            {
                if (!window.HasExited) { reveal.Set(); return; }
                WindowExited();
                if (stopping) return;
            }

            if (hotkeys != null)
            {
                using (var process = Process.GetCurrentProcess())
                    activityHandoff.Write(TrayWorkingSetOffset, process.WorkingSet64);
            }
            StopTray(handOffRecentSample: request == "quick");
            reveal.Reset();
            try
            {
                string executable = typeof(ReducedMemoryTray).Assembly.Location;
                using (var owner = Process.GetCurrentProcess())
                window = Process.Start(new ProcessStartInfo(executable, WindowArgument + " " + viewId +
                    " " + owner.Id.ToString(CultureInfo.InvariantCulture) + (request.Length == 0 ? "" : " " + request)) {
                    WorkingDirectory = Path.GetDirectoryName(executable), UseShellExecute = false
                }) ?? throw new IOException("No AppDex window process started.");
                timer.Interval = 250;
                timer.Start();
            }
            catch (Exception error) when (error is IOException || error is System.ComponentModel.Win32Exception ||
                error is InvalidOperationException)
            {
                ResumeTray();
                Notify("Couldn't open the library. " + error.Message);
            }
        }

        private void Tick()
        {
            CheckAutomaticBackup();
            if (window == null)
            {
#if !APPDEX_MANUAL_DOWNLOAD
                updateNotices.Tick();
                if (ticksUntilUpdate-- <= 0)
                {
                    CheckTrayUpdates();
                    ticksUntilUpdate = 4;
                }
#endif
                Record(false, background: true);
                if (ticksUntilSync-- <= 0)
                {
                    PollLibrarySync();
                    ticksUntilSync = 4; // Check stores every 15 seconds, independently of playtime.
                }
            }
            else
            {
                PollingDiagnostics.Record(PollSource.TrayWindowStatus, activityHandoff);
                if (window.HasExited) WindowExited();
            }
        }

        private async void CheckAutomaticBackup()
        {
            if (catalog == null || stopping || automaticBackupsDisabled || automaticBackupRunning ||
                catalog.LoadError != null || DateTime.UtcNow < nextAutomaticBackupCheck) return;
            nextAutomaticBackupCheck = DateTime.UtcNow.AddMinutes(30);
            automaticBackupRunning = true;
            try
            {
                if (!LibraryBackup.AutomaticBackupDue(profileDirectory, DateTime.UtcNow)) return;
                activity?.Save(activityFile);
                automaticBackupTask = Task.Run(() => LibraryBackup.CreateAutomaticBackup(profileDirectory, DateTime.UtcNow));
                await automaticBackupTask;
            }
            catch (Exception error) { if (!stopping) Notify("Automatic backup couldn't complete. " + error.Message); }
            finally { automaticBackupRunning = false; automaticBackupTask = null; }
        }

#if !APPDEX_MANUAL_DOWNLOAD
        private async void CheckTrayUpdates()
        {
            if (stopping || window != null || updateCheck != null || AppBuild.IsPreview) return;
            using (var check = new CancellationTokenSource())
            {
                updateCheck = check;
                try
                {
                    var update = await updatePoller.Check(check.Token);
                    if (!check.IsCancellationRequested && !stopping && window == null) updateNotices.Notify(update);
                }
                catch (OperationCanceledException) when (check.IsCancellationRequested) { }
                finally { updateCheck = null; }
            }
        }
#endif

        private void PollLibrarySync()
        {
            if (catalog == null || catalog.LoadError != null) return;
            if (syncSteam)
                RefreshStore("Steam", SteamLocation.ScanInstalled, (target, scan) =>
                {
                    if (scan.Scan != null) target.SyncSteam(scan.Scan, scan.Client);
                });
            else if (awaitingSteamIdentityScan)
                RefreshStore("Steam", SteamLocation.ScanInstalled, (target, scan) =>
                {
                    if (scan.Scan != null) target.RepairSteamNames(scan.Scan.Titles);
                });
            if (syncEpic && !awaitingSteamIdentityScan)
                RefreshStore("Epic Games", AppDiscovery.ScanInstalledEpic, (target, scan) => target.SyncEpic(scan.Apps, scan.Complete));
        }

        private async void RefreshStore<T>(string source, Func<T> scan, Action<GameCatalog, T> apply)
        {
            if (!syncingStores.Add(source)) return;
            PollingDiagnostics.Record(source == "Steam" ? PollSource.TraySteamLibrary : PollSource.TrayEpicLibrary, activityHandoff);
            var target = catalog;
            try
            {
                var result = await Task.Run(scan);
                // Reopening the library hands catalog writes over to the window process.
                if (target != catalog) return;
                apply(target, result);
                syncErrors.Remove(source);
            }
            catch (Exception error)
            {
                if (target == catalog && (!syncErrors.TryGetValue(source, out string previous) || previous != error.Message))
                {
                    syncErrors[source] = error.Message;
                    Notify("Couldn't sync " + source + ". " + error.Message);
                }
            }
            finally
            {
                syncingStores.Remove(source);
                if (source == "Steam" && target == catalog) awaitingSteamIdentityScan = false;
            }
        }

        private void WindowExited()
        {
            timer.Stop();
            int exitCode = window.ExitCode;
            window.Dispose();
            window = null;
            if (exitCode == 0) { Quit(); return; }
            ResumeTray();
            if (exitCode != SleepExitCode) Notify("The library closed unexpectedly. Open AppDex from the tray to try again.");
        }

        private void Quit()
        {
            stopping = true;
            Forms.Application.ExitThread();
        }

        private async void Record(bool flush, bool useRecentSample = false, bool background = false)
        {
            if (background && scanningActivity) return;
            var target = catalog;
            try
            {
                if (activity == null)
                {
                    activity = ActivityBook.Load(activityFile);
                    activity.ResumeSampling(TakeActivityHandoff(activityHandoff));
                }
                bool changed = false;
                if (!useRecentSample || lastSample == 0)
                {
                    PollingDiagnostics.Record(PollSource.TrayPlaytime, activityHandoff);
                    ActivityBook.ProcessScan scan = null;
                    if (background)
                    {
                        scanningActivity = true;
                        scan = activity.PreparePoll(target.Games);
                        await Task.Run(() => scan.Read(session));
                        if (target != catalog || !scan.IsCurrent(target.Games)) return;
                    }
                    lastSample = activity.ObserveLibrary(catalog.Games, session, out changed, scan);
                }
                long now = lastSample;
                if (flush || changed || now - lastSave >= TimeSpan.FromSeconds(30).Ticks)
                {
                    activity.Save(activityFile);
                    lastSave = now;
                }
                var launches = activity.TakeNewLaunches();
                if (catalog.LoadError == null && launches.Length > 0 && catalog.Games.Any(game => launches.Contains(game.Id) && FreddyEasterEgg.IsFreddyGame(game)))
                {
                    var preferences = LibraryPreferences.Load(catalog.PreferencesFile);
                    if (FreddyEasterEgg.TryArm(preferences, activity, catalog.Games, launches)) preferences.Save(catalog.PreferencesFile);
                }
                if (flush) activityHandoff.Write(0, now);
                trackingError = null;
            }
            catch (Exception error)
            {
                if (target != catalog) return;
                if (trackingError != error.Message) Notify("Couldn't update app activity. " + error.Message);
                trackingError = error.Message;
            }
            finally { if (background) scanningActivity = false; }
        }

        internal static long TakeActivityHandoff(MemoryMappedViewAccessor handoff)
        {
            long sample = handoff.ReadInt64(0);
            handoff.Write(0, 0L);
            return sample;
        }

        internal static long ReadLastTrayWorkingSet(MemoryMappedViewAccessor handoff) => handoff.ReadInt64(TrayWorkingSetOffset);

        private void Notify(string message) => AppError.ShowTray(message, tray);
    }
}
