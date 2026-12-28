using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GameShelf
{
    public partial class AppEditorPane : System.Windows.Controls.UserControl
    {
        private readonly GameCatalog catalog;
        private readonly Game editedApp;
        private readonly GameSettings draft;
        private BitmapSource newPicture;
        private BitmapSource newBackgroundPicture;
        private bool backgroundPictureChanged, backgroundLoading;
        private int backgroundPictureRequest;
        private readonly uint steamId;
        private readonly bool website;
        private int pictureRequest;
        private int artworkSearchRevision, artworkVariantRevision;
        private double previewAspect = 16d / 9;
        private bool refreshingArtwork;
        private Point? lastArtworkPointer;
        private ArtworkPlacement artworkAtDragStart;
        internal Game Result { get; private set; }
        internal bool Removed { get; private set; }
        internal GameCatalog.Removal RemovedApp { get; private set; }
        internal event Action Completed;
        internal event Action Closed;
        internal event Action ResetActivity;
        internal event Action<bool> SteamPlaytimeLinkChanged;
        internal event Action GlobalSteamPlaytimeRequested;
        private bool refreshingSteamPlaytime;
        internal Func<Game, int, int, string> ValidateShortcut;
        internal Func<Game, GameSettings, string> ValidateShortcuts;
        private bool recordingShortcut;
        private bool switchingProfile;
        private LaunchProfile selectedProfile;

        internal AppEditorPane(GameCatalog catalog, Game game, bool addWebsite = false)
        {
            this.catalog = catalog;
            editedApp = game;
            website = game?.IsWebsite ?? addWebsite;
            draft = game == null ? new GameSettings() : game.Settings.Copy();
            draft.Profiles = draft.Profiles ?? new List<LaunchProfile>();
            InitializeComponent();
            SaveButton.Content = game == null ? (website ? "Add website" : "Add app") : "Save changes";
            GameName.Text = draft.Name ?? "";
            SearchAliases.Text = draft.Aliases ?? "";
            Executable.Text = draft.Executable ?? "";
            TrackingExecutable.Text = draft.TrackingExecutable ?? "";
            WebsiteAddress.Text = draft.WebUrl ?? "";
            SelectProfile(0);
            WebsiteFields.Visibility = website ? Visibility.Visible : Visibility.Collapsed;
            ExecutableLaunchOptions.Visibility = website ? Visibility.Collapsed : Visibility.Visible;
            ExecutableFields.Visibility = !website && (game == null || game.Custom) ? Visibility.Visible : Visibility.Collapsed;
            OpenFolderButton.Visibility = game == null || website ? Visibility.Collapsed : Visibility.Visible;
            OpenProfileFolderButton.Visibility = OpenFolderButton.Visibility;
            if (game == null) SetPicture(Game.CustomBackdrop());
            else
            {
                // Follow the library loader until the user explicitly changes the image.
                foreach (var preview in new[] { PicturePreview, ArtworkPositionPreview })
                    preview.SetBinding(ArtworkBorder.ArtworkProperty,
                        new System.Windows.Data.Binding(nameof(Game.Artwork)) { Source = game, Mode = System.Windows.Data.BindingMode.OneWay });
            }
            ShowArtworkPlacement(draft.ArtworkPlacement ?? ArtworkPlacement.Default);
            ResetPicture.IsEnabled = draft.Picture != null;
            RemoveAppButton.Visibility = game == null ? Visibility.Collapsed : Visibility.Visible;
            PlayStatsFields.DataContext = game;
            PlayStatsFields.Visibility = game == null ? Visibility.Collapsed : Visibility.Visible;
            steamId = game == null ? 0 : game.SteamId;
            SetBackgroundPicture(game == null ? null : catalog.ReadBackgroundArtwork(game.Id));
            SteamPlaytimeFields.Visibility = steamId != 0 && !AppBuild.IsPreview ? Visibility.Visible : Visibility.Collapsed;
        }

        internal void SetSteamPlaytimeLinked(bool linked)
        {
            refreshingSteamPlaytime = true;
            SteamPlaytimeLink.IsChecked = linked;
            refreshingSteamPlaytime = false;
        }

        private void ChangeSteamPlaytimeLink(object sender, RoutedEventArgs e)
        {
            if (!refreshingSteamPlaytime && steamId != 0) SteamPlaytimeLinkChanged?.Invoke(SteamPlaytimeLink.IsChecked == true);
        }

        private void OpenGlobalSteamPlaytime(object sender, RoutedEventArgs e) => GlobalSteamPlaytimeRequested?.Invoke();

        private void Cancel(object sender, RoutedEventArgs e) { if (Closed != null) Closed(); }

        private void RequestRemove(object sender, RoutedEventArgs e)
        {
            if (ResetStatsPrompt.Visibility == Visibility.Visible) KeepStats(sender, e);
            RemoveQuestion.Text = LibraryWindow.RemovalQuestion(editedApp);
            RemovePrompt.Visibility = Visibility.Visible;
            RemoveAppButton.IsEnabled = false;
            SaveButton.IsDefault = false;
            KeepAppButton.Focus();
        }

        private void RequestStatsReset(object sender, RoutedEventArgs e)
        {
            if (RemovePrompt.Visibility == Visibility.Visible) KeepApp(sender, e);
            ResetStatsStatus.Text = "";
            ResetStatsPrompt.Visibility = Visibility.Visible;
            ResetStatsButton.IsEnabled = false;
            SaveButton.IsDefault = false;
            KeepStatsButton.Focus();
            ResetStatsPrompt.BringIntoView();
        }

        private void KeepStats(object sender, RoutedEventArgs e)
        {
            ResetStatsPrompt.Visibility = Visibility.Collapsed;
            ResetStatsButton.IsEnabled = true;
            SaveButton.IsDefault = true;
            ResetStatsButton.Focus();
        }

        private void ConfirmStatsReset(object sender, RoutedEventArgs e)
        {
            try
            {
                ResetActivity?.Invoke();
                KeepStats(sender, e);
                ErrorText.Visibility = Visibility.Collapsed;
                ResetStatsStatus.Text = "Play stats reset.";
            }
            catch (Exception error) { ShowError("Couldn't reset play stats. " + error.Message); }
        }

        private void KeepApp(object sender, RoutedEventArgs e)
        {
            RemovePrompt.Visibility = Visibility.Collapsed;
            RemoveAppButton.IsEnabled = true;
            SaveButton.IsDefault = true;
            RemoveAppButton.Focus();
        }

        private void ConfirmRemove(object sender, RoutedEventArgs e)
        {
            try
            {
                RemovedApp = catalog.RemoveForUndo(editedApp);
                Removed = true;
                if (Completed != null) Completed();
            }
            catch (Exception error) { ShowError(error.Message); }
        }

        private void BrowseGame(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog { Title = "Choose app executable", Filter = "Windows executables (*.exe)|*.exe" };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            Executable.Text = dialog.FileName;
            if (string.IsNullOrWhiteSpace(GameName.Text)) GameName.Text = Path.GetFileNameWithoutExtension(dialog.FileName);
        }

        private void BrowseTrackingExecutable(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog { Title = "Choose the executable to track", Filter = "Windows executables (*.exe)|*.exe" };
            if (dialog.ShowDialog(Window.GetWindow(this)) == true) TrackingExecutable.Text = dialog.FileName;
        }

        private void ClearTrackingStatus(object sender, RoutedEventArgs e)
        {
            if (TrackingStatus != null) TrackingStatus.Text = "";
        }

        private async void CheckTrackingExecutable(object sender, RoutedEventArgs e)
        {
            string input = TrackingExecutable.Text;
            CheckTrackingButton.IsEnabled = false;
            try
            {
                string path = GameProcesses.NormalizeTrackingPath(input);
                if (path == null) { AppError.Write(TrackingStatus, "Choose a tracking executable first."); return; }
                if (!File.Exists(path)) { AppError.Write(TrackingStatus, "That executable could not be found."); return; }
                int session;
                using (var process = Process.GetCurrentProcess()) session = process.SessionId;
                bool running = await Task.Run(() => GameProcesses.IsRunning(path, session));
                if (IsLoaded && string.Equals(input, TrackingExecutable.Text, StringComparison.Ordinal))
                    TrackingStatus.Text = running ? "Detected " + Path.GetFileName(path) + " running." :
                        Path.GetFileName(path) + " is not running.";
            }
            catch (Exception error) { AppError.Write(TrackingStatus, error.Message); }
            finally { CheckTrackingButton.IsEnabled = true; }
        }

        internal void SetArtworkPreviewFrame(Size size, Stretch fit)
        {
            if (size.Width > 0 && size.Height > 0) previewAspect = size.Width / size.Height;
            ArtworkPositionPreview.Fit = fit;
            ResizeArtworkPreview(null, null);
        }

        private void ResizeArtworkPreview(object sender, SizeChangedEventArgs e)
        {
            if (ArtworkPositionPane == null || ArtworkPositionPreview == null) return;
            double available = ArtworkPositionPane.ActualWidth > 0 ? ArtworkPositionPane.ActualWidth : 320;
            ArtworkPositionPreview.Width = Math.Min(available, 180 * previewAspect);
            ArtworkPositionPreview.Height = ArtworkPositionPreview.Width / previewAspect;
        }

        private void SetPicture(ImageSource image)
        {
            PicturePreview.Artwork = image;
            ArtworkPositionPreview.Artwork = image;
        }

        private void ShowArtworkPlacement(ArtworkPlacement placement)
        {
            placement = placement.Normalize();
            double previousZoom = (draft.ArtworkPlacement ?? ArtworkPlacement.Default).Zoom;
            draft.ArtworkPlacement = placement.IsDefault ? (ArtworkPlacement?)null : placement;
            PicturePreview.Placement = draft.ArtworkPlacement;
            ArtworkPositionPreview.Placement = placement;
            if (previousZoom == placement.Zoom && ArtworkZoom.Value == placement.Zoom) return;
            refreshingArtwork = true;
            ArtworkZoom.Value = placement.Zoom;
            ArtworkZoomValue.Text = placement.Zoom.ToString("P0");
            refreshingArtwork = false;
        }

        private void BeginArtworkPan(object sender, DragStartedEventArgs e)
        {
            artworkAtDragStart = draft.ArtworkPlacement ?? ArtworkPlacement.Default;
            lastArtworkPointer = Mouse.GetPosition(ArtworkPositionPreview);
        }

        private void PanArtwork(object sender, DragDeltaEventArgs e)
        {
            if (!lastArtworkPointer.HasValue) return;
            Point pointer = Mouse.GetPosition(ArtworkPositionPreview);
            Vector movement = pointer - lastArtworkPointer.Value;
            lastArtworkPointer = pointer;
            MoveArtwork(movement);
        }

        private void FinishArtworkPan(object sender, DragCompletedEventArgs e)
        {
            if (!lastArtworkPointer.HasValue) return;
            lastArtworkPointer = null;
            if (e.Canceled) ShowArtworkPlacement(artworkAtDragStart);
        }

        private void MoveArtwork(Vector movement)
        {
            var image = ArtworkPositionPreview.Artwork;
            if (image == null || movement.LengthSquared == 0) return;
            var placement = draft.ArtworkPlacement ?? ArtworkPlacement.Default;
            var moved = placement.Pan(movement, new Size(image.Width, image.Height), ArtworkPositionPreview.RenderSize,
                ArtworkPositionPreview.Fit);
            if (moved.X != placement.X || moved.Y != placement.Y) ShowArtworkPlacement(moved);
        }

        private void PositionArtworkWithKeys(object sender, KeyEventArgs e)
        {
            double step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 8 : 1;
            Vector movement;
            switch (e.Key)
            {
                case Key.Left: movement = new Vector(-step, 0); break;
                case Key.Right: movement = new Vector(step, 0); break;
                case Key.Up: movement = new Vector(0, -step); break;
                case Key.Down: movement = new Vector(0, step); break;
                default: return;
            }
            MoveArtwork(movement);
            e.Handled = true;
        }

        private void ChangeArtworkZoom(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (refreshingArtwork || ArtworkZoomValue == null) return;
            var placement = draft.ArtworkPlacement ?? ArtworkPlacement.Default;
            placement.Zoom = e.NewValue;
            ShowArtworkPlacement(placement);
        }

        private void ResetArtworkPosition(object sender, RoutedEventArgs e) => ShowArtworkPlacement(ArtworkPlacement.Default);

        private async void OpenInstallFolder(object sender, RoutedEventArgs e)
        {
            if (editedApp == null) return;
            var profile = ReferenceEquals(sender, OpenProfileFolderButton) ? selectedProfile : null;
            string profilePath = profile == null ? null : ProfileExecutable.Text;
            string executable = editedApp.Custom ? Executable.Text : editedApp.Settings.Executable;
            OpenFolderButton.IsEnabled = false;
            OpenProfileFolderButton.IsEnabled = false;
            try
            {
                string directory = await Task.Run(() => InstallFolders.Resolve(editedApp, executable, profilePath));
                if (!IsLoaded || (profile != null && selectedProfile != profile)) return;
                if (directory == null) { ShowError("Couldn't find the install folder for " + editedApp.Name + "."); return; }
                using (Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true })) { }
                ErrorText.Visibility = Visibility.Collapsed;
            }
            catch (Exception error)
            {
                if (IsLoaded && (profile == null || selectedProfile == profile)) ShowError("Couldn't open the install folder. " + error.Message);
            }
            finally
            {
                OpenFolderButton.IsEnabled = true;
                OpenProfileFolderButton.IsEnabled = true;
            }
        }

        private async void BrowsePicture(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog { Title = "Choose app picture",
                Filter = "Pictures (*.png, *.jpg, *.jpeg, *.bmp, *.gif)|*.png;*.jpg;*.jpeg;*.bmp;*.gif" };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            int request = ++pictureRequest;
            string path = dialog.FileName;
            SaveButton.IsEnabled = false;
            try
            {
                var decoded = await Task.Run(() => GameCatalog.ReadPicture(path));
                if (!IsLoaded || request != pictureRequest) return;
                newPicture = decoded;
                SetPicture(newPicture);
                ResetPicture.IsEnabled = true;
                ErrorText.Visibility = Visibility.Collapsed;
            }
            catch (Exception error)
            {
                if (IsLoaded && request == pictureRequest) ShowError("Couldn't open that picture. " + error.Message);
            }
            finally { if (request == pictureRequest) SaveButton.IsEnabled = true; }
        }

        private async void UseDefaultPicture(object sender, RoutedEventArgs e)
        {
            int request = ++pictureRequest;
            SaveButton.IsEnabled = false;
            try
            {
                var image = editedApp == null ? Game.CustomBackdrop() : await Task.Run(() => editedApp.DefaultArtwork);
                if (!IsLoaded || request != pictureRequest) return;
                newPicture = null;
                draft.Picture = null;
                SetPicture(image);
                ResetPicture.IsEnabled = false;
                ErrorText.Visibility = Visibility.Collapsed;
            }
            catch (Exception error)
            {
                if (IsLoaded && request == pictureRequest) ShowError("Couldn't restore the default picture. " + error.Message);
            }
            finally { if (request == pictureRequest) SaveButton.IsEnabled = true; }
        }

        private void SetBackgroundPicture(ImageSource artwork)
        {
            if (artwork == null)
                BackgroundPicturePreview.SetBinding(ArtworkBorder.ArtworkProperty, new System.Windows.Data.Binding(nameof(ArtworkBorder.Artwork)) { Source = PicturePreview });
            else BackgroundPicturePreview.Artwork = artwork;
            ResetBackgroundPicture.IsEnabled = artwork != null;
        }

        private async void BrowseBackgroundPicture(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog { Title = "Choose background artwork",
                Filter = "Pictures (*.png, *.jpg, *.jpeg, *.bmp, *.gif)|*.png;*.jpg;*.jpeg;*.bmp;*.gif" };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            int request = ++backgroundPictureRequest;
            backgroundLoading = true;
            try
            {
                var image = await Task.Run(() => GameCatalog.ReadSizedPicture(dialog.FileName, 1920));
                if (!IsLoaded || request != backgroundPictureRequest) return;
                newBackgroundPicture = image;
                backgroundPictureChanged = true;
                SetBackgroundPicture(image);
                ErrorText.Visibility = Visibility.Collapsed;
            }
            catch (Exception error)
            {
                if (IsLoaded && request == backgroundPictureRequest) ShowError("Couldn't open the background artwork. " + error.Message);
            }
            finally { if (request == backgroundPictureRequest) backgroundLoading = false; }
        }

        private void UseAppPictureBackground(object sender, RoutedEventArgs e)
        {
            ++backgroundPictureRequest;
            backgroundLoading = false;
            newBackgroundPicture = null;
            backgroundPictureChanged = true;
            SetBackgroundPicture(null);
        }

        private void OpenArtworkSearch(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(ArtworkSearchQuery.Text)) ArtworkSearchQuery.Text = GameName.Text;
        }

        private void ArtworkSearchKey(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            SearchCoverArtwork(sender, e);
        }

        private async void SearchCoverArtwork(object sender, RoutedEventArgs e)
        {
            if (!ArtworkSearchButton.IsEnabled) return;
            string query = ArtworkSearchQuery.Text.Trim();
            if (query.Length == 0) { ArtworkSearchStatus.Text = "Enter a game name."; return; }
            int revision = ++artworkSearchRevision;
            artworkVariantRevision++;
            ArtworkSearchTitles.ItemsSource = null;
            ArtworkSearchTitles.Visibility = Visibility.Collapsed;
            ArtworkSearchChoices.Children.Clear();
            ArtworkSearchButton.IsEnabled = false;
            ArtworkSearchStatus.Text = "Searching Steam…";
            try
            {
                var results = await SteamLibrary.SearchArtwork(query);
                if (!IsLoaded || revision != artworkSearchRevision) return;
                ArtworkSearchStatus.Text = results.Length == 0 ? "No matching games. Try another name or choose a local image." : "Select a matching game.";
                ArtworkSearchTitles.ItemsSource = results;
                ArtworkSearchTitles.Visibility = results.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                if (results.Length > 0) ArtworkSearchTitles.SelectedIndex = 0;
            }
            catch (Exception error) { if (IsLoaded && revision == artworkSearchRevision) ArtworkSearchStatus.Text = "Artwork search unavailable. " + error.Message; }
            finally { if (revision == artworkSearchRevision) ArtworkSearchButton.IsEnabled = true; }
        }

        private async void ChooseArtworkTitle(object sender, SelectionChangedEventArgs e)
        {
            int revision = ++artworkVariantRevision;
            ArtworkSearchChoices.Children.Clear();
            if (!(ArtworkSearchTitles.SelectedItem is SteamLibrary.ArtworkTitle title)) return;
            ArtworkSearchStatus.Text = "Loading artwork…";
            try
            {
                var choices = await SteamLibrary.ArtworkChoices(title.AppId);
                if (!IsLoaded || revision != artworkVariantRevision) return;
                foreach (var choice in choices)
                {
                    var preview = new Image { Source = choice.Artwork, Width = 104, Height = 65, Stretch = Stretch.Uniform };
                    var button = new Button { Content = new StackPanel { Children = { preview,
                        new TextBlock { Text = choice.Name, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 3, 0, 0) } } },
                        Style = (Style)FindResource("ActionButton"), Padding = new Thickness(5), Margin = new Thickness(0, 0, 6, 6),
                        ToolTip = "Use " + choice.Name.ToLowerInvariant() + " artwork" };
                    button.Click += delegate
                    {
                        pictureRequest++;
                        newPicture = choice.Artwork;
                        SetPicture(newPicture);
                        ResetPicture.IsEnabled = SaveButton.IsEnabled = true;
                        ErrorText.Visibility = Visibility.Collapsed;
                        ArtworkSearchStatus.Text = "Artwork selected. Save your changes to keep it.";
                    };
                    ArtworkSearchChoices.Children.Add(button);
                }
                ArtworkSearchStatus.Text = choices.Length == 0 ? "No available covers for this game." : "Choose a cover to use.";
            }
            catch (Exception error) { if (IsLoaded && revision == artworkVariantRevision) ArtworkSearchStatus.Text = "Couldn't load cover artwork. " + error.Message; }
        }

        private void UpdateShortcutLabel()
        {
            int key = selectedProfile?.ShortcutKey ?? draft.ShortcutKey;
            int modifiers = selectedProfile?.ShortcutModifiers ?? draft.ShortcutModifiers;
            RecordShortcut.Content = recordingShortcut ? "Press your shortcut…" :
                key == 0 ? "Record shortcut…" : LaunchHotkeys.Describe(modifiers, key);
            ClearShortcut.IsEnabled = key != 0;
            ShortcutHint.Visibility = recordingShortcut ? Visibility.Visible : Visibility.Collapsed;
        }

        private void BeginShortcutCapture(object sender, RoutedEventArgs e)
        {
            RecordShortcut.Focus();
            recordingShortcut = true;
            ShortcutHint.Text = "Press a key combination or a function key. Esc cancels.";
            UpdateShortcutLabel();
        }

        private void CancelShortcutCapture(object sender, KeyboardFocusChangedEventArgs e)
        {
            recordingShortcut = false;
            UpdateShortcutLabel();
        }

        private void RemoveShortcut(object sender, RoutedEventArgs e)
        {
            SetShortcut(0, 0);
            CancelShortcutCapture(null, null);
        }

        internal bool HandleShortcutKey(KeyEventArgs e)
        {
            if (!recordingShortcut || !RecordShortcut.IsKeyboardFocused) return false;
            e.Handled = true;
            if (e.IsRepeat) return true;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            int modifiers = (int)Keyboard.Modifiers;
            if (key == Key.Escape && modifiers == 0)
            {
                CancelShortcutCapture(null, null);
                return true;
            }
            if (key == Key.LeftAlt || key == Key.RightAlt || key == Key.LeftCtrl || key == Key.RightCtrl ||
                key == Key.LeftShift || key == Key.RightShift || key == Key.LWin || key == Key.RWin) return true;
            return RecordShortcutCombination(modifiers, KeyInterop.VirtualKeyFromKey(key));
        }

        internal bool CaptureRegisteredShortcut(int modifiers, int key)
        {
            return recordingShortcut && RecordShortcut.IsKeyboardFocused && RecordShortcutCombination(modifiers, key);
        }

        private bool RecordShortcutCombination(int modifiers, int key)
        {
            if (!LaunchHotkeys.IsAssignable(modifiers, key))
            {
                ShortcutHint.Text = key == 0x7b ? "Windows reserves F12. Choose another key." :
                    "Use a modifier with this key, or choose a function key.";
                return true;
            }
            SetShortcut(modifiers, key);
            CancelShortcutCapture(null, null);
            return true;
        }

        private void SetShortcut(int modifiers, int key)
        {
            if (selectedProfile == null)
            {
                draft.ShortcutModifiers = modifiers;
                draft.ShortcutKey = key;
            }
            else
            {
                selectedProfile.ShortcutModifiers = modifiers;
                selectedProfile.ShortcutKey = key;
            }
        }

        private void SaveProfileFields()
        {
            if (selectedProfile == null) draft.Arguments = Arguments.Text;
            else
            {
                selectedProfile.Name = ProfileName.Text.Trim();
                selectedProfile.Executable = ProfileExecutable.Text;
                selectedProfile.Arguments = Arguments.Text;
            }
        }

        private void SelectProfile(int index)
        {
            switchingProfile = true;
            ProfilePicker.ItemsSource = new[] { "Default" }.Concat(draft.Profiles.Select(profile =>
                string.IsNullOrWhiteSpace(profile.Name) ? "(Untitled profile)" : profile.Name)).ToArray();
            ProfilePicker.SelectedIndex = index;
            selectedProfile = index > 0 ? draft.Profiles[index - 1] : null;
            ProfileFields.Visibility = selectedProfile != null ? Visibility.Visible : Visibility.Collapsed;
            RemoveProfileButton.IsEnabled = selectedProfile != null;
            ProfileName.Text = selectedProfile?.Name ?? "";
            ProfileExecutable.Text = selectedProfile?.Executable ?? "";
            Arguments.Text = selectedProfile == null ? draft.Arguments ?? "" : selectedProfile.Arguments ?? "";
            CancelShortcutCapture(null, null);
            switchingProfile = false;
        }

        private void ChangeProfile(object sender, RoutedEventArgs e)
        {
            if (switchingProfile || ProfilePicker.SelectedIndex < 0) return;
            SaveProfileFields();
            SelectProfile(ProfilePicker.SelectedIndex);
        }

        private void AddProfile(object sender, RoutedEventArgs e) => AddInstance();

        internal void PrepareNewInstance()
        {
            ShowInstanceFields();
            SaveButton.Content = "Save instance";
            AddInstance();
        }

        private void AddInstance()
        {
            SaveProfileFields();
            int number = 1;
            while (draft.Profiles.Any(profile => string.Equals(profile.Name, "Instance " + number, StringComparison.OrdinalIgnoreCase))) number++;
            draft.Profiles.Add(new LaunchProfile { Name = "Instance " + number, Arguments = draft.Arguments });
            SelectProfile(draft.Profiles.Count);
            FocusInstanceName();
        }

        private void FocusInstanceName()
        {
            ProfileName.BringIntoView();
            ProfileName.Focus();
            ProfileName.SelectAll();
        }

        private void RemoveProfile(object sender, RoutedEventArgs e)
        {
            if (selectedProfile == null) return;
            draft.Profiles.Remove(selectedProfile);
            SelectProfile(0);
        }

        private void BrowseProfileExecutable(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog { Title = "Choose instance executable", Filter = "Windows executables (*.exe)|*.exe" };
            if (dialog.ShowDialog(Window.GetWindow(this)) == true) ProfileExecutable.Text = dialog.FileName;
        }

        private void SelectSavedProfile(LaunchProfile profile)
        {
            if (profile == null) return;
            int index = draft.Profiles.FindIndex(candidate => candidate.Name == profile.Name);
            if (index >= 0) SelectProfile(index + 1);
        }

        internal void FocusInstance(LaunchProfile profile)
        {
            ShowInstanceFields();
            SelectSavedProfile(profile);
            FocusInstanceName();
        }

        private void ShowInstanceFields()
        {
            AppDetailsFields.Visibility = PlayStatsFields.Visibility = RemoveAppButton.Visibility = Visibility.Collapsed;
        }

        internal void FocusShortcut(LaunchProfile profile)
        {
            SelectSavedProfile(profile);
            RecordShortcut.BringIntoView();
            RecordShortcut.Focus();
        }

        private void OnSave(object sender, RoutedEventArgs e)
        {
            if (backgroundLoading) { ShowError("Wait for the background artwork to finish loading."); return; }
            draft.Name = GameName.Text;
            draft.Aliases = SearchAliases.Text;
            draft.Executable = Executable.Text;
            draft.TrackingExecutable = TrackingExecutable.Text;
            draft.WebUrl = website ? WebsiteAddress.Text : null;
            SaveProfileFields();
            try
            {
                string shortcutError = ValidateShortcuts != null ? ValidateShortcuts(editedApp, draft) :
                    ValidateShortcut?.Invoke(editedApp, draft.ShortcutModifiers, draft.ShortcutKey);
                if (shortcutError != null) { ShowError(shortcutError); return; }
                Result = catalog.SaveWithBackgroundArtwork(draft, newPicture, newBackgroundPicture, backgroundPictureChanged);
                if (Completed != null) Completed();
            }
            catch (Exception error) { ShowError(error.Message); }
        }

        private void ShowError(string message)
        {
            AppError.Write(ErrorText, message);
            ErrorText.Visibility = Visibility.Visible;
        }
    }
}
