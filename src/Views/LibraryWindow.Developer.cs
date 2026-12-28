using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
#if !APPDEX_MANUAL_DOWNLOAD
using System.IO;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;
#endif
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace GameShelf
{
    public partial class LibraryWindow
    {
        internal long LastTrayWorkingSet;
        internal MemoryMappedViewAccessor TrayPolls;
        private bool libraryWasHidden;

        private void DeveloperLogoClick(object sender, MouseButtonEventArgs e)
        {
            if (TryOpenDeveloperSettings(e.ClickCount, Keyboard.Modifiers)) e.Handled = true;
        }

        private bool TryOpenDeveloperSettings(int clickCount, ModifierKeys modifiers)
        {
            if (clickCount != 3 || (modifiers & ModifierKeys.Shift) == 0) return false;
            OpenDeveloperSettings();
            return true;
        }

        private void OpenDeveloperSettings()
        {
            var dragTargets = DeveloperToggle("Show drag targets", preferences.ShowDragTargets,
                enabled => preferences.ShowDragTargets = enabled);
            var frameTiming = DeveloperToggle("Drag frame timing", preferences.ShowDragFrameTiming,
                enabled => preferences.ShowDragFrameTiming = enabled);
            var trayMemory = DeveloperToggle("Show tray memory", preferences.ShowTrayMemory,
                enabled => preferences.ShowTrayMemory = enabled);
            var memory = DeveloperNote("");
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += delegate
            {
                PollingDiagnostics.Record(PollSource.MemoryDisplay);
                memory.Text = DescribeTrayMemory();
            };
#if !APPDEX_MANUAL_DOWNLOAD
            var status = DeveloperNote("");
            status.Visibility = Visibility.Collapsed;
            AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
            var check = SmallButton("Check for updates (debug)");
            check.HorizontalAlignment = HorizontalAlignment.Left;
            check.Click += async delegate { await RunUpdateDiagnostics(check, status); };
            var testUpdate = SmallButton(showTestUpdate ? "Hide test update" : "Test update button");
            testUpdate.HorizontalAlignment = HorizontalAlignment.Left;
            testUpdate.Margin = new Thickness(0, 10, 0, 0);
            testUpdate.ToolTip = "Show the update button and a tray notification after 10 seconds.";
            testUpdate.Click += delegate
            {
                showTestUpdate = !showTestUpdate;
                UpdateNotificationTest?.Invoke(showTestUpdate);
                RefreshUpdateButton();
                testUpdate.Content = showTestUpdate ? "Hide test update" : "Test update button";
                if (showTestUpdate) ClosePanel();
            };
            var history = SmallButton("Update history");
            history.HorizontalAlignment = HorizontalAlignment.Left;
            history.Margin = new Thickness(0, 10, 0, 0);
            history.Click += async delegate { await OpenUpdateHistory(); };
            var simulateBlockage = SmallButton(simulateNextUpdateFailure ? "Cancel simulated update failure" :
                "Simulate update blockage (test)");
            simulateBlockage.HorizontalAlignment = HorizontalAlignment.Left;
            simulateBlockage.Margin = new Thickness(0, 10, 0, 0);
            var simulationNote = DeveloperNote("The next install attempt will stop before downloading and send one labeled test report to Formspree. No system security settings are changed.");
            simulateBlockage.Click += delegate
            {
                simulateNextUpdateFailure = !simulateNextUpdateFailure;
                simulateBlockage.Content = simulateNextUpdateFailure ? "Cancel simulated update failure" :
                    "Simulate update blockage (test)";
                if (simulateNextUpdateFailure) Announce("Next update attempt will send a test failure report.");
            };
#endif
            var toast = SmallButton("Test toast notification");
            toast.HorizontalAlignment = HorizontalAlignment.Left;
            toast.Margin = new Thickness(0, 10, 0, 0);
            toast.Click += delegate { ShowErrorToast(" Working notification that tells you things aren't working"); };
            var whatsNew = SmallButton("Show what's new");
            whatsNew.HorizontalAlignment = HorizontalAlignment.Left;
            whatsNew.Margin = new Thickness(0, 10, 0, 0);
            whatsNew.Visibility = WhatsNew.IsAvailable ? Visibility.Visible : Visibility.Collapsed;
            whatsNew.Click += delegate { OpenWhatsNew(); };
            var firstOpen = SmallButton("Trigger first-time open");
            firstOpen.HorizontalAlignment = HorizontalAlignment.Left;
            firstOpen.Margin = new Thickness(0, 10, 0, 0);
            firstOpen.Click += delegate
            {
                preferences.LastSeenWhatsNewVersion = null;
                preferences.SawVersionOneIntro = false;
                preferences.SeenModdedIntro = false;
                preferences.SeenBulkModdedIntro = false;
                QueuePreferences();
                ClosePanel();
            };
            var feedback = SmallButton("Feedback");
            feedback.HorizontalAlignment = HorizontalAlignment.Left;
            feedback.Margin = new Thickness(0, 10, 0, 0);
            feedback.Click += delegate { OpenFeedback(OpenDeveloperSettings); };
            var primeFreddy = SmallButton(preferences.FreddyScarePrimed ? "Easter egg 2 primed" : "Prime Easter egg 2");
            primeFreddy.HorizontalAlignment = HorizontalAlignment.Left;
            primeFreddy.Margin = new Thickness(0, 10, 0, 0);
            primeFreddy.Click += delegate
            {
                preferences.FreddyScarePrimed = true;
                SaveFreddyScareState();
                primeFreddy.Content = "Easter egg 2 primed";
            };
            var reset = SmallButton("Reset app data");
            reset.HorizontalAlignment = HorizontalAlignment.Left;
            reset.Margin = new Thickness(0, 12, 0, 0);
            reset.SetResourceReference(BackgroundProperty, "AppDanger");
            reset.SetResourceReference(BorderBrushProperty, "AppDanger");
            reset.Foreground = System.Windows.Media.Brushes.Black;
            reset.Click += delegate { ConfirmResetAppData(); };

            var panel = new StackPanel { Children = {
                CreateExperimentalLayoutSelector(),
                CreatePollingDiagnostics(),
                dragTargets,
                DeveloperNote("Cyan shows reorder slots in Custom order, green shows grouping zones, and amber shows pin targets."),
                frameTiming, trayMemory, memory,
#if !APPDEX_MANUAL_DOWNLOAD
                check, status, testUpdate, history, simulateBlockage, simulationNote,
#endif
                toast, whatsNew, firstOpen, feedback, primeFreddy, reset,
                CreateEasterEggDeveloperToggle(feedback)
            } };
            Action refreshMemory = delegate
            {
                bool enabled = trayMemory.IsChecked == true;
                memory.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
                if (enabled && panel.IsVisible)
                {
                    memory.Text = DescribeTrayMemory();
                    timer.Start();
                }
                else timer.Stop();
            };
            trayMemory.Click += delegate { refreshMemory(); };
            panel.IsVisibleChanged += delegate { refreshMemory(); };
            panel.Unloaded += delegate { timer.Stop(); };
            refreshMemory();

            ShowPanel("Developer settings", new ScrollViewer {
                Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            });
        }

        private void ConfirmResetAppData(Action back = null)
        {
            var status = DeveloperNote("");
            var cancel = ToolButton("Cancel", back ?? (Action)OpenDeveloperSettings);
            var reset = ToolButton("Reset everything");
            reset.SetResourceReference(BackgroundProperty, "AppDanger");
            reset.SetResourceReference(BorderBrushProperty, "AppDanger");
            reset.Foreground = System.Windows.Media.Brushes.Black;
            reset.Click += delegate
            {
                if (HasBackupOperation) { status.Text = "Wait for the backup operation to finish."; return; }
                if (QuitRequested == null) { AppError.Write(status, "The application host is unavailable."); return; }
                reset.IsEnabled = cancel.IsEnabled = false;
                try
                {
                    AppDataReset.Stage(ProfileFolder);
                    QuitRequested.Invoke();
                }
                catch (Exception error)
                {
                    AppError.Write(status, "Couldn't reset app data. " + error.Message);
                    reset.IsEnabled = cancel.IsEnabled = true;
                }
            };
            ShowPanel("Reset app data?", new StackPanel { Children = {
                DeveloperNote("This permanently removes imported apps, playtime, artwork, presets, hotkeys, settings and internal restore copies. AppDex will restart as a fresh install. Installed games, automatic backups and exported backups remain available."),
                new WrapPanel { Children = { cancel, reset } }, status
            } }, cancel, centered: true);
        }

        private void ConfirmRemoveAppDex(Action back)
        {
            var status = DeveloperNote("");
            var cancel = ToolButton("Cancel", back);
            var keepData = ToolButton("Delete AppDex");
            var removeData = ToolButton("Delete AppDex and its data");
            foreach (var button in new[] { keepData, removeData })
            {
                button.SetResourceReference(BackgroundProperty, "AppDanger");
                button.SetResourceReference(BorderBrushProperty, "AppDanger");
                button.Foreground = System.Windows.Media.Brushes.Black;
            }
            void Remove(bool deleteData)
            {
                if (HasBackupOperation || HasFeedbackSubmission) { status.Text = "Wait for the current operation to finish."; return; }
                if (QuitRequested == null) { AppError.Write(status, "The application host is unavailable."); return; }
                ShowRemovalFeedback(deleteData);
            }
            keepData.Click += delegate { Remove(false); };
            removeData.Click += delegate { Remove(true); };
            ShowPanel("Delete AppDex?", new StackPanel { Children = {
                DeveloperNote("You can keep your AppDex data for a future reinstall, or permanently delete it. Neither option affects installed games, game saves, mods, or data outside AppDex."),
                DeveloperNote("Deleting AppDex and its data removes your saved playtime, library, settings, keybinds, custom artwork and automatic backups."),
                DeveloperNote("AppDex will close and File Explorer will select its executable for you to delete."),
                new WrapPanel { Children = { keepData, removeData, cancel } }, status
            } }, cancel, centered: true);
        }

        private FrameworkElement CreateExperimentalLayoutSelector()
        {
            var enabled = new CheckBox { Content = "Experimental library layouts", IsChecked = preferences.CurrentLibraryLayout != LibraryLayout.Standard,
                Margin = new Thickness(0, 0, 0, 7) };
            enabled.SetResourceReference(ForegroundProperty, "AppText");
            var layouts = new[] { LibraryLayout.Editorial, LibraryLayout.Workshop, LibraryLayout.Playground, LibraryLayout.Cinematic };
            var selected = preferences.CurrentLibraryLayout != LibraryLayout.Standard ? preferences.CurrentLibraryLayout : preferences.LastExperimentalLayout;
            var picker = new ComboBox { ItemsSource = layouts, SelectedIndex = Math.Max(0, Array.IndexOf(layouts, selected)), Height = 32,
                Margin = new Thickness(0, 0, 0, 7) };
            AutomationProperties.SetName(picker, "Experimental library layout");
            var detail = DeveloperNote("Each layout saves its own appearance. Turn this off to return to the standard library.");
            var choices = new StackPanel { Children = { picker, detail }, Visibility = enabled.IsChecked == true ? Visibility.Visible : Visibility.Collapsed };
            enabled.Checked += delegate { choices.Visibility = Visibility.Visible; ChangeLibraryLayout((LibraryLayout)picker.SelectedItem); };
            enabled.Unchecked += delegate { choices.Visibility = Visibility.Collapsed; ChangeLibraryLayout(LibraryLayout.Standard); };
            picker.SelectionChanged += delegate
            {
                if (enabled.IsChecked == true && picker.SelectedItem is LibraryLayout layout) ChangeLibraryLayout(layout);
            };
            return new StackPanel { Margin = new Thickness(0, 0, 0, 12), Children = { enabled, choices } };
        }

        private CheckBox DeveloperToggle(string label, bool value, Action<bool> save)
        {
            var toggle = new CheckBox { Content = label, IsChecked = value, Margin = new Thickness(0, 0, 0, 6) };
            toggle.SetResourceReference(ForegroundProperty, "AppText");
            toggle.Click += delegate { save(toggle.IsChecked == true); QueuePreferences(); };
            return toggle;
        }

        private TextBlock DeveloperNote(string text)
        {
            var note = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
            note.SetResourceReference(ForegroundProperty, "AppMuted");
            return note;
        }

        private StackPanel CreatePollingDiagnostics()
        {
            var rows = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
            rows.Children.Add(new TextBlock { Text = "Polling diagnostics", FontSize = 16,
                FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
            var sources = new[] {
#if !APPDEX_MANUAL_DOWNLOAD
                (PollSource.ReleaseSignal, "GitHub release feed"),
                (PollSource.ReleaseMetadata, "GitHub release details"),
                (PollSource.TrayReleaseSignal, "Tray GitHub release feed"),
                (PollSource.TrayReleaseMetadata, "Tray GitHub release details"),
#endif
                (PollSource.SteamLibrary, "Steam library sync"),
                (PollSource.EpicLibrary, "Epic Games library sync"),
                (PollSource.Playtime, "Running games and playtime"),
                (PollSource.Controller, "Controller input"),
                (PollSource.LaunchTimeout, "Launch timeout"),
                (PollSource.MemoryDisplay, "Tray memory display"),
                (PollSource.TrayPlaytime, "Tray playtime tracking"),
                (PollSource.TraySteamLibrary, "Tray Steam library sync"),
                (PollSource.TrayEpicLibrary, "Tray Epic Games library sync"),
                (PollSource.TrayWindowStatus, "Tray library process status")
            };
            var refresh = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
            Action sample = delegate { };
            foreach (var (source, label) in sources)
            {
                if (source >= PollSource.TrayPlaytime && TrayPolls == null) continue;
                var row = new Grid { Margin = new Thickness(0, 0, 0, 4) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
                row.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 10, 0) });
                var value = new TextBlock { TextWrapping = TextWrapping.Wrap };
                value.SetResourceReference(TextBlock.ForegroundProperty, "AppMuted");
                Grid.SetColumn(value, 1);
                row.Children.Add(value);
                rows.Children.Add(row);
                sample += delegate
                {
                    var poll = PollingDiagnostics.Read(source, TrayPolls);
                    string detail = poll.Count == 0 ? "No polls yet" :
                        $"{new DateTime(poll.Ticks, DateTimeKind.Utc).ToLocalTime():MMM d, HH:mm:ss.fff}  ·  {poll.Count:N0} polls";
                    if (value.Text != detail) value.Text = detail;
                };
            }
            refresh.Tick += delegate { sample(); };
            rows.IsVisibleChanged += delegate
            {
                if (rows.IsVisible) { sample(); refresh.Start(); }
                else refresh.Stop();
            };
            rows.Unloaded += delegate { refresh.Stop(); };
            return rows;
        }

#if !APPDEX_MANUAL_DOWNLOAD
        private async Task RunUpdateDiagnostics(Button button, TextBlock status)
        {
            button.IsEnabled = false;
            status.Visibility = Visibility.Visible;
            string installed = "Installed build " + AppUpdates.CurrentLabel;
            status.Text = installed + "\nChecking GitHub…";
            try
            {
                using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25)))
                {
                    var report = await AppUpdates.CheckForDiagnostics(timeout.Token);
                    var newest = report.NewestInstallable?.Version;
                    string result = newest == null ? "No installable release package was found."
                        : newest > AppUpdates.BuildVersion ? "An update is available."
                        : "No newer installable release is available.";
                    status.Text = installed + "\nNewest published release " + (report.NewestPublished?.ToString(3) ?? "none")
                        + "\nNewest installable package " + (newest?.ToString(3) ?? "none") + "\n" + result;
                    if (report.NewestPublished != null && (newest == null || report.NewestPublished > newest))
                        status.Text += "\nThe newest release has no eligible Windows ZIP.";
                }
            }
            catch (Exception error) when (error is HttpRequestException || error is OperationCanceledException ||
                error is IOException || error is SerializationException)
            {
                AppError.Write(status, installed + "\nCheck failed. " + (error is OperationCanceledException ? "The request timed out." : error.Message));
            }
            finally { button.IsEnabled = true; }
        }

#endif

        private string DescribeTrayMemory()
        {
            using (var process = Process.GetCurrentProcess())
            {
                string result = UpdateTrayCoordinator == null
                    ? "Combined library and tray process  " + FormatWorkingSet(process)
                    : "Library process  " + FormatWorkingSet(process)
                        + "\nTray coordinator  " + FormatWorkingSet(UpdateTrayCoordinator);
                return result + (LastTrayWorkingSet > 0
                    ? "\nLast tray-only reading  " + FormatWorkingSet(LastTrayWorkingSet)
                    : "\nMinimize to the tray, then reopen to capture a tray-only reading.");
            }
        }

        private static string FormatWorkingSet(Process process)
        {
            try { process.Refresh(); return process.HasExited ? "stopped" : FormatWorkingSet(process.WorkingSet64); }
            catch (Exception error) when (error is InvalidOperationException || error is Win32Exception) { return "unavailable"; }
        }

        private static string FormatWorkingSet(long bytes) => (bytes / 1048576d).ToString("0.0") + " MiB working set";
    }
}
