using System;
using System.ComponentModel;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;

namespace GameShelf
{
    public partial class LibraryWindow
    {
        private readonly DispatcherTimer updateTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(15)
        };
        private readonly DispatcherTimer updatePulseTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(2.5)
        };
        private readonly AppUpdates.Poller updatePoller = new AppUpdates.Poller();
        private CancellationTokenSource updateCheck;
        private AppUpdate availableUpdate;
        private bool installingUpdate, updatesClosed, showTestUpdate;
        private bool simulateNextUpdateFailure;
        private Func<string, bool, Task<HttpStatusCode>> updateFailureSender = SendFeedback;
        internal Action<AppUpdate> UpdateFound;
        internal Action<bool> UpdateNotificationTest;
        internal Action<bool> UpdateNotificationPreferenceChanged;
        internal bool UpdateNotificationsEnabled => !preferences.DisableUpdateNotifications;
        private bool UpdateWindowVisible => !updatesClosed && IsVisible && WindowState != WindowState.Minimized;
        private bool CanCheckUpdates => !updatesClosed && !AppBuild.IsPreview && !installingUpdate;

        internal void StartUpdateChecks()
        {
            updateTimer.Tick += delegate { CheckUpdateFeed(); };
            updatePulseTimer.Tick += delegate { PlayUpdatePulse(); };
            IsVisibleChanged += delegate { RefreshUpdateActivity(); };
            StateChanged += delegate { RefreshUpdateActivity(); };
            PanelLayer.IsVisibleChanged += delegate { RefreshUpdatePulse(); };
            Closed += delegate { updatesClosed = true; RefreshUpdateActivity(); };
            RefreshUpdateActivity();
        }

        private void RefreshUpdateActivity()
        {
            if (!CanCheckUpdates)
            {
                updateTimer.Stop();
                updateCheck?.Cancel();
            }
            else if (!updateTimer.IsEnabled)
            {
                updateTimer.Start();
                if (updateCheck == null)
                    Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(CheckUpdateFeed));
            }
            RefreshUpdatePulse();
        }

        private async void CheckUpdateFeed()
        {
            if (!CanCheckUpdates || updateCheck != null) return;
            using (var check = new CancellationTokenSource())
            {
                updateCheck = check;
                try
                {
                    var update = await updatePoller.Check(check.Token);
                    if (!check.IsCancellationRequested && CanCheckUpdates) SetAvailableUpdate(update);
                }
                catch (OperationCanceledException) when (check.IsCancellationRequested) { }
                finally
                {
                    updateCheck = null;
                    if (check.IsCancellationRequested && CanCheckUpdates)
                        _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(CheckUpdateFeed));
                }
            }
        }

        private void SetAvailableUpdate(AppUpdate update)
        {
            if (ReferenceEquals(availableUpdate, update)) return;
            availableUpdate = update;
            RefreshUpdateButton();
            if (update != null) UpdateFound?.Invoke(update);
        }

        private void RefreshUpdateButton()
        {
            UpdateAvailableButton.Visibility = showTestUpdate || availableUpdate != null ? Visibility.Visible : Visibility.Collapsed;
            UpdateAvailableButton.ToolTip = showTestUpdate ? "Test update" :
                availableUpdate == null ? null : "AppDex " + availableUpdate.Version.ToString(3);
            RefreshUpdatePulse();
        }

        private void RefreshUpdatePulse()
        {
            if (!UpdateWindowVisible || installingUpdate || PanelLayer.IsVisible ||
                UpdateAvailableButton.Visibility != Visibility.Visible || preferences.Appearance.Motion <= 0)
            {
                updatePulseTimer.Stop();
                UpdateRipple.Clear();
                UpdateButtonScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                UpdateButtonScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            }
            else if (!updatePulseTimer.IsEnabled)
            {
                updatePulseTimer.Start();
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(PlayUpdatePulse));
            }
        }

        private void PlayUpdatePulse()
        {
            if (!updatePulseTimer.IsEnabled) return;
            UpdateRipple.Play(preferences.Appearance, preferences.Appearance.ControlCorner, LaunchAnimation.Ripple, durationMilliseconds: 620);
            var swell = Motion(1, 1.07, 200);
            swell.AutoReverse = true;
            UpdateButtonScale.BeginAnimation(ScaleTransform.ScaleXProperty, swell);
            UpdateButtonScale.BeginAnimation(ScaleTransform.ScaleYProperty, swell);
        }

        private void OpenAvailableUpdate(object sender, RoutedEventArgs e)
        {
            if (showTestUpdate)
            {
                var done = SmallButton("End test");
                done.HorizontalAlignment = HorizontalAlignment.Left;
                done.Click += delegate { showTestUpdate = false; UpdateNotificationTest?.Invoke(false); RefreshUpdateButton(); ClosePanel(); };
                var message = new TextBlock { Text = "This is a preview of the update button.",
                    TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
                ShowPanel("Test update", new StackPanel { Children = { message, done } }, done);
                return;
            }
            ShowUpdatePanel(availableUpdate);
        }

        private void ShowUpdatePanel(AppUpdate update, AppRelease selectedRelease = null, Action back = null)
        {
            if (update == null || installingUpdate) return;
            bool downgrade = selectedRelease != null && update.Version < AppUpdates.BuildVersion;
            var description = new TextBlock {
                Text = downgrade ? "Switch from " + AppUpdates.CurrentLabel + " to AppDex " + update.Version.ToString(3) +
                    "? AppDex will back up your current executable and library data files first." :
                    "AppDex " + update.Version.ToString(3) + " is ready to download. You’re running " + AppUpdates.CurrentLabel + ".",
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed,
                Margin = new Thickness(0, 0, 0, 12) };
            AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
            status.SetResourceReference(ForegroundProperty, "AppMuted");
            var later = SmallButton(back == null ? "Not now" : "Back to update history");
            later.Margin = new Thickness(0, 0, 7, 0);
            later.Click += delegate { if (back == null) ClosePanel(); else back(); };
            var install = SmallButton(downgrade ? "Downgrade and restart" : "Install and restart");
            install.SetResourceReference(BackgroundProperty, "AppAccent");
            install.SetResourceReference(ForegroundProperty, "AppAccentInk");
            install.SetResourceReference(BorderBrushProperty, "AppAccent");
            var actions = new WrapPanel { Children = { later, install } };
            var reportSummary = ToolsNote("");
            var classification = new TextBox { MaxLength = 160, Padding = new Thickness(7, 5, 7, 5),
                Margin = new Thickness(0, 4, 0, 7) };
            classification.SetResourceReference(Control.BackgroundProperty, "AppControl");
            classification.SetResourceReference(Control.ForegroundProperty, "AppText");
            classification.SetResourceReference(Control.BorderBrushProperty, "AppEdge");
            AutomationProperties.SetName(classification, "Detection name shown in Windows Security (optional)");
            var classificationLabel = ToolsNote("Detection name from Windows Security (optional)");
            var sendReport = SmallButton("Send error report");
            sendReport.HorizontalAlignment = HorizontalAlignment.Left;
            var reportStatus = ToolsNote("");
            AutomationProperties.SetLiveSetting(reportStatus, AutomationLiveSetting.Polite);
            var reportPanel = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 8, 0, 10),
                Children = { reportSummary, classificationLabel, classification,
                    ToolsNote("Send these details to the developer via Formspree."), sendReport, reportStatus } };
            string report = null;
            bool testReport = false, reportSending = false, reportSent = false;
            async Task SendReport()
            {
                if (report == null || reportSending || reportSent) return;
                if (feedbackSending) { reportStatus.Text = "Another report is sending. Try again shortly."; return; }
                reportSending = feedbackSending = true;
                sendReport.IsEnabled = classification.IsEnabled = false;
                reportStatus.SetResourceReference(ForegroundProperty, "AppMuted");
                reportStatus.Text = "Sending report…";
                try
                {
                    string detail = classification.Text.Trim();
                    string payload = report + (testReport || detail.Length == 0 ? "" :
                        "\nDetection name (user-entered): " + detail);
                    if (!testReport && detail.Length != 0) TryWriteUpdateFailureReport(payload);
                    var code = await updateFailureSender(payload, true);
                    reportSent = (int)code >= 200 && (int)code < 300;
                    if (reportSent)
                    {
                        reportStatus.SetResourceReference(ForegroundProperty, "AppAccentText");
                        reportStatus.Text = testReport ? "Test report accepted by Formspree." : "Report sent. Thank you!";
                    }
                    else AppError.Write(reportStatus, "Report could not be sent (HTTP " + (int)code + "). You can retry.");
                }
                catch (Exception error) when (error is HttpRequestException || error is OperationCanceledException || error is IOException)
                {
                    AppError.Write(reportStatus, "Couldn't reach Formspree. You can retry sending the report.");
                }
                finally
                {
                    reportSending = feedbackSending = false;
                    sendReport.IsEnabled = !reportSent;
                    classification.IsEnabled = !reportSent;
                }
            }
            sendReport.Click += async delegate { await SendReport(); };
            var panel = new DockPanel { Children = { description, actions, status } };
            DockPanel.SetDock(description, Dock.Top);
            DockPanel.SetDock(actions, Dock.Bottom);
            DockPanel.SetDock(status, Dock.Bottom);
            DockPanel.SetDock(reportPanel, Dock.Bottom);
            panel.Children.Add(reportPanel);
            if (selectedRelease != null)
            {
                var warnings = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
                foreach (string warning in UpdateFeatureWarnings(selectedRelease))
                    warnings.Children.Add(UpdateWarningTag(warning));
                if (warnings.Children.Count != 0)
                {
                    DockPanel.SetDock(warnings, Dock.Top);
                    panel.Children.Add(warnings);
                }
            }
            if (!string.IsNullOrWhiteSpace(update.ReleaseNotes))
            {
                var heading = new TextBlock { Text = "Release notes", FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, 0, 0, 6) };
                DockPanel.SetDock(heading, Dock.Top);
                panel.Children.Add(heading);
                var notes = new ScrollViewer {
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    Margin = new Thickness(0, 0, 0, 12),
                    Content = new TextBlock { Text = update.ReleaseNotes, TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 0, 8, 0) }
                };
                AutomationProperties.SetName(notes, "Release notes");
                panel.Children.Add(notes);
            }
            install.Click += async delegate
            {
                if (installingUpdate || QuitRequested == null) return;
                if (reportSending) return;
                bool simulate = simulateNextUpdateFailure;
                simulateNextUpdateFailure = false;
                reportPanel.Visibility = Visibility.Collapsed;
                report = null;
                reportSent = false;
                installingUpdate = true;
                RefreshUpdateActivity();
                UpdateAvailableButton.IsEnabled = later.IsEnabled = install.IsEnabled = false;
                status.SetResourceReference(ForegroundProperty, "AppMuted");
                status.Text = selectedRelease == null ? "Checking for the latest AppDex release…" : "Preparing the selected build…";
                status.Visibility = Visibility.Visible;
                bool restarting = false;
                string phase = "Checking release";
                try
                {
                    if (simulate)
                    {
                        phase = "Simulated download";
                        throw new InvalidOperationException("Simulated update blockage (developer test). No download was started.");
                    }
                    AppUpdate package = update;
                    if (selectedRelease == null)
                    {
                        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25)))
                            package = await AppUpdates.Check(timeout.Token);
                        if (updatesClosed) return;
                        SetAvailableUpdate(package);
                        if (package == null)
                        {
                            if (ReferenceEquals(DrawerContent.Content, panel)) ClosePanel();
                            Announce("No newer AppDex release is available.");
                            return;
                        }
                        if (package.Version != update.Version)
                        {
                            installingUpdate = false;
                            if (ReferenceEquals(DrawerContent.Content, panel)) OpenAvailableUpdate(null, null);
                            return;
                        }
                    }

                    status.Text = "Downloading and checking AppDex " + package.Version.ToString(3) + "…";
                    phase = "Downloading and preparing";
                    FlushPreferences();
                    using (var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2)))
                        await AppUpdateInstaller.Prepare(package, timeout.Token, UpdateTrayCoordinator, allowDowngrade: downgrade);
                    status.Text = "Restarting AppDex…";
                    QuitRequested?.Invoke();
                    restarting = true;
                }
                catch (Exception error)
                {
                    status.SetResourceReference(ForegroundProperty, "AppDanger");
                    bool accessDenied = AppUpdateInstaller.IsAccessDenied(error);
                    string message = accessDenied ? AppUpdateInstaller.AccessDeniedHelp :
                        error is OperationCanceledException ? "The update timed out. Try again." : "Couldn't install the update. " + error.Message;
                    AppError.Write(status, message);
                    if (accessDenied)
                    {
                        var link = AppUpdateInstaller.CreateRepositoryLink();
                        link.SetResourceReference(TextElement.ForegroundProperty, "AppAccentText");
                        status.Inlines.Add(new LineBreak());
                        status.Inlines.Add(link);
                    }
                    if (!ReferenceEquals(DrawerContent.Content, panel)) AnnounceError(message);
                    testReport = simulate;
                    report = FormatUpdateFailureReport(update.Version, phase, error, simulate);
                    reportSummary.Text = report;
                    classification.Text = "";
                    classification.Visibility = classificationLabel.Visibility = simulate ? Visibility.Collapsed : Visibility.Visible;
                    reportStatus.SetResourceReference(ForegroundProperty, "AppMuted");
                    reportStatus.Text = TryWriteUpdateFailureReport(report) ? "Report saved locally." : "Local report could not be saved.";
                    sendReport.IsEnabled = classification.IsEnabled = true;
                    reportPanel.Visibility = Visibility.Visible;
                    if (simulate) await SendReport();
                }
                finally
                {
                    if (!restarting)
                    {
                        installingUpdate = false;
                        UpdateAvailableButton.IsEnabled = later.IsEnabled = install.IsEnabled = true;
                        RefreshUpdateActivity();
                    }
                }
            };
            ShowPanel(selectedRelease == null ? "Update available" : "Install " + selectedRelease.Tag, panel, later);
        }

        private static string FormatUpdateFailureReport(Version target, string phase, Exception error, bool simulated)
        {
            string code = simulated ? "SIMULATED_UPDATE_BLOCK" : "0x" + unchecked((uint)error.HResult).ToString("X8");
            string native = !simulated && error is Win32Exception win32 ? "\nNative error: " + win32.NativeErrorCode : "";
            return (simulated ? "[DEVELOPER TEST] Simulated update failure" : "Update failure report") +
                "\nCurrent build: " + AppUpdates.CurrentLabel + "\nTarget build: " + target.ToString(3) +
                "\nStage: " + phase + "\nError code: " + code + native +
                "\nUTC: " + DateTime.UtcNow.ToString("O");
        }

        private bool TryWriteUpdateFailureReport(string report)
        {
            try
            {
                string directory = Path.GetDirectoryName(catalog.PreferencesFile);
                Directory.CreateDirectory(directory);
                File.WriteAllText(Path.Combine(directory, "last-update-failure.txt"), report);
                return true;
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            { return false; }
        }
    }
}
