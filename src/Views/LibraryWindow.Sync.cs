using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace GameShelf
{
    public partial class LibraryWindow
    {
        private readonly DispatcherTimer librarySync = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(10)
        };
        private readonly HashSet<string> syncingStores = new HashSet<string>();
        private readonly Dictionary<string, string> syncErrors = new Dictionary<string, string>();
        private int syncRevision;
        private bool previousSteamSync, previousEpicSync;
        private bool awaitingSteamIdentityScan;
        private Dictionary<uint, long> steamPlaytimes;
        private bool HasSteamPlaytimeLinks => preferences.GlobalSteamPlaytime ||
            Games.Any(game => game.SteamId != 0 && preferences.SteamPlaytimeLinked(game.Id));

        private void SetGameSteamPlaytime(Game game, bool linked)
        {
            if (game.SteamId == 0) return;
            preferences.SetSteamPlaytimeLink(game.Id, linked);
            QueuePreferences();
            UpdateLibrarySync();
        }

        private void ToggleEmptyLibrarySync(object sender, RoutedEventArgs e)
        {
            if (EmptyLibraryIntro.Visibility != Visibility.Visible) return;
            bool enable = !(preferences.SyncSteam && preferences.SyncEpic);
            preferences.SyncSteam = preferences.SyncEpic = enable;
            QueuePreferences();
            UpdateLibrarySync();
            if (enable) OfferModdedLibrarySync();
        }

        private void RefreshEmptyLibrarySync()
        {
            bool both = preferences.SyncSteam && preferences.SyncEpic;
            bool one = preferences.SyncSteam != preferences.SyncEpic;
            EmptyLibrarySync.Content = both ? "Turn off library sync" : !one ? "Turn on library sync" :
                preferences.SyncSteam ? "Also sync Epic Games" : "Also sync Steam";
            EmptyLibraryStatus.Text = both ? "Steam and Epic Games sync is on. Installed games will appear here." :
                one ? (preferences.SyncSteam ? "Steam" : "Epic Games") + " sync is on. Manage each store in Settings." :
                "You can also add apps and websites manually.";
        }

        private void InitializeLibrarySync()
        {
            librarySync.Tick += delegate { PollLibrarySync(); };
            Closed += delegate { librarySync.Stop(); syncRevision++; };
            awaitingSteamIdentityScan = catalog.NeedsSteamInstallDirectoryRepair;
            previousSteamSync = preferences.SyncSteam;
            previousEpicSync = preferences.SyncEpic;
            UpdateLibrarySync();
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (libraryClosed || catalog.LoadError != null || AppBuild.IsPreview || preferences.SyncSteam || HasSteamPlaytimeLinks ||
                    !(catalog.NeedsSteamNameRepair || catalog.NeedsSteamInstallDirectoryRepair)) return;
                RefreshStore("Steam", SteamLocation.ScanInstalled, result => result.Scan != null && catalog.RepairSteamNames(result.Scan.Titles));
            }));
        }

        private void UpdateLibrarySync()
        {
            ImportButton.Visibility = preferences.SyncSteam && preferences.SyncEpic ? Visibility.Collapsed : Visibility.Visible;
            ResizeLibrary();
            if (AppBuild.IsPreview || catalog.LoadError != null) return;
            RefreshEmptyLibrarySync();

            try
            {
                catalog.RestoreRemovedOnSync(preferences.SyncSteam && !previousSteamSync,
                    preferences.SyncEpic && !previousEpicSync);
                previousSteamSync = preferences.SyncSteam;
                previousEpicSync = preferences.SyncEpic;
            }
            catch (Exception error)
            {
                AnnounceError("Couldn't reset library sync exclusions. " + error.Message);
            }

            syncRevision++;
            syncErrors.Clear();
            bool hadPlaytimes = steamPlaytimes != null;
            if (!HasSteamPlaytimeLinks) steamPlaytimes = null;
            if (hadPlaytimes && trackedActivity != null) ShowActivity(trackedActivity);
            foreach (var game in Games)
            {
                if ((game.SteamId != 0 && !preferences.SyncSteam) ||
                    (game.Settings.EpicUri != null && !preferences.SyncEpic))
                    game.SetInstallation(null);
            }
            if (preferences.SyncSteam || preferences.SyncEpic || HasSteamPlaytimeLinks)
            {
                librarySync.Start();
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    if (librarySync.IsEnabled) PollLibrarySync();
                }));
            }
            else librarySync.Stop();
        }

        private void PollLibrarySync()
        {
            if (backupBusy || bulkModImportBusy || tileDrag != null || pressedTile != null || DrawerContent.Content is ImportPane) return;
            bool syncInstalled = preferences.SyncSteam;
            bool includePlaytime = HasSteamPlaytimeLinks;
            if (!syncInstalled && !preferences.SyncEpic && !includePlaytime)
            {
                librarySync.Stop();
                steamPlaytimes = null;
                return;
            }
            if ((syncInstalled || includePlaytime) && !syncingStores.Contains("Steam"))
            {
                bool repairSteamIdentity = !syncInstalled && (catalog.NeedsSteamNameRepair || catalog.NeedsSteamInstallDirectoryRepair);
                RefreshStore("Steam", () =>
                {
                    var result = syncInstalled || repairSteamIdentity ? SteamLocation.ScanInstalled() :
                        (Scan: (SteamScan)null, Client: SteamLibrary.Locate());
                    return (result.Scan, result.Client, Playtimes: includePlaytime ? SteamLibrary.ReadPlaytimes(result.Client) : null);
                }, result =>
                {
                    bool changed = result.Scan != null && (syncInstalled ? catalog.SyncSteam(result.Scan, result.Client) :
                        catalog.RepairSteamNames(result.Scan.Titles));
                    if (includePlaytime && (!ReferenceEquals(steamPlaytimes, result.Playtimes) || changed))
                    {
                        steamPlaytimes = result.Playtimes;
                        if (trackedActivity != null) ShowActivity(trackedActivity);
                    }
                    return changed;
                });
            }
            if (preferences.SyncEpic && !awaitingSteamIdentityScan && !syncingStores.Contains("Epic Games"))
                RefreshStore("Epic Games", AppDiscovery.ScanInstalledEpic, scan => catalog.SyncEpic(scan.Apps, scan.Complete));
        }

        private async void RefreshStore<T>(string source, Func<T> scan, Func<T, bool> apply)
        {
            if (libraryClosed || !syncingStores.Add(source)) return;
            int revision = syncRevision;
            T result = default;
            Exception failure = null;
            try
            {
                result = await Task.Run(() =>
                {
                    PollingDiagnostics.Record(source == "Steam" ? PollSource.SteamLibrary : PollSource.EpicLibrary);
                    return scan();
                }).ConfigureAwait(false);
            }
            catch (Exception error) { failure = error; }

            // A scan may have been started before the WPF message loop, so don't rely on an implicit await context.
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => CompleteStoreRefresh(source, revision, result, failure, apply)));
        }

        private void CompleteStoreRefresh<T>(string source, int revision, T result, Exception failure, Func<T, bool> apply)
        {
            try
            {
                if (libraryClosed || revision != syncRevision || backupBusy || bulkModImportBusy || tileDrag != null || pressedTile != null ||
                    DrawerContent.Content is ImportPane) return;
                if (failure == null)
                {
                    try
                    {
                        if (apply(result)) CommitPreferences();
                        syncErrors.Remove(source);
                    }
                    catch (Exception error) { failure = error; }
                }
                if (failure != null && (!syncErrors.TryGetValue(source, out string previous) || previous != failure.Message))
                {
                    syncErrors[source] = failure.Message;
                    AnnounceError("Couldn't sync " + source + ". " + failure.Message);
                }
            }
            finally
            {
                syncingStores.Remove(source);
                if (source == "Steam") awaitingSteamIdentityScan = false;
                if (!libraryClosed && revision != syncRevision && librarySync.IsEnabled) PollLibrarySync();
            }
        }
    }
}
