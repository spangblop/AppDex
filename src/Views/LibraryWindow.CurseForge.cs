using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GameShelf
{
    public partial class LibraryWindow
    {
        private static bool IsMinecraftJava(Game game)
        {
            string name = ThunderstoreProfiles.NameKey(game.Name);
            string exe = Path.GetFileNameWithoutExtension(game.Settings.Executable) ?? "";
            if (game.IsWebsite || name.Contains("BEDROCK") || name.Contains("PREVIEW") || exe.Equals("Minecraft.Windows", StringComparison.OrdinalIgnoreCase)) return false;
            return name.Contains("MINECRAFT") && (name.Contains("JAVA") ||
                exe.Equals("minecraft", StringComparison.OrdinalIgnoreCase) ||
                exe.Equals("MinecraftLauncher", StringComparison.OrdinalIgnoreCase) ||
                exe.Equals("javaw", StringComparison.OrdinalIgnoreCase) ||
                game.Settings.LaunchProfiles.Any(IsMinecraftProviderProfile));
        }

        private static bool IsMinecraftProviderProfile(LaunchProfile profile) =>
            profile?.CurseForgeProfileDirectory != null || profile?.ModrinthProfileDirectory != null;

        private void OpenCurseForgeProfiles(Game target) => OpenMinecraftProfiles("CurseForge", target);
        private void OpenModrinthProfiles(Game target) => OpenMinecraftProfiles("Modrinth", target);

        private async void OpenMinecraftProfiles(string provider, Game target)
        {
            bool curse = provider == "CurseForge";
            var status = ToolsNote("Finding installed Minecraft modpacks…");
            var browse = ToolButton("Change data folder", () => ChooseMinecraftFolder(provider, target));
            var host = new ContentControl { Content = new StackPanel { Children = { status, browse } } };
            ShowPanel(provider + " profiles", host, browse, centered: true);
            try
            {
                string folder = curse ? preferences.CurseForgeDataFolder : preferences.ModrinthDataFolder;
                var profiles = await Task.Run(() => curse ? CurseForgeProfiles.Scan(folder) : ModrinthProfiles.Scan(folder));
                if (!panelOpen || !ReferenceEquals(DrawerContent.Content, host)) return;
                if (target != null && !Games.Contains(target)) { ClosePanel(); return; }
                ShowMinecraftProfiles(provider, target, profiles);
            }
            catch (Exception error)
            {
                if (panelOpen && ReferenceEquals(DrawerContent.Content, host)) AppError.Write(status, "Couldn't scan for profiles. " + error.Message);
            }
        }

        private void ShowMinecraftProfiles(string provider, Game target, MinecraftModProfile[] profiles, ModImportResult bulk = null)
        {
            bool curse = provider == "CurseForge";
            var game = target ?? Games.FirstOrDefault(IsMinecraftJava);
            var logo = ProviderArtwork(game?.Artwork, 76, provider);
            logo.Width = 126;
            logo.Margin = new Thickness(0, 0, 14, 0);
            DockPanel.SetDock(logo, Dock.Left);
            var heading = PickerHeading(game?.Name ?? "Minecraft Java Edition");
            var count = ToolsNote(profiles.Length + (profiles.Length == 1 ? " profile detected" : " profiles detected"));
            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 12), Children = { logo,
                new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { heading, count } } } };
            var notice = ToolsNote(bulk?.Message ?? (curse ? "Launch your installed modpacks directly from AppDex." :
                "Add your installed instances here. Modrinth handles starting the game and signing in."));
            var top = new StackPanel { Children = { header, notice } };
            AddImportDetails(top, bulk);
            if (curse)
                top.Children.Add(ToolsNote("One-time setup: CurseForge → Minecraft settings → Use CurseForge launcher → sign in. This lets it start the pack directly."));
            var rows = new StackPanel();
            AnimateThunderstoreList(rows);
            var cards = new List<(FrameworkElement Row, string Name)>();
            var choices = profiles.Select(profile =>
            {
                var linked = game?.Settings.LaunchProfiles.FirstOrDefault(item => SameMinecraftProfile(item, profile));
                if (curse && profile.DirectUri == null && profile.Shortcut == null && CurseForgeProfiles.IsShortcut(linked?.CurseForgeShortcut))
                    profile.Shortcut = linked.CurseForgeShortcut;
                return (Profile: profile, Saved: linked, Ready: ProfileReady(profile));
            }).OrderByDescending(choice => choice.Ready).ThenBy(choice => choice.Profile.Name, StringComparer.CurrentCultureIgnoreCase);
            bool anyReady = false;
            foreach (var choice in choices)
            {
                var profile = choice.Profile;
                bool ready = choice.Ready;
                anyReady |= ready;
                var saved = choice.Saved;
                bool added = saved != null;
                string state = ready ? "Ready to launch" : curse ? "Install or update CurseForge, or link a shortcut" :
                    profile.Launcher == null ? "Install or repair Modrinth" : profile.Id == null ? "Update Modrinth to launch directly" : "Finish installing in Modrinth";
                string details = string.Join(" · ", new[] { profile.Version == null ? null : "Minecraft " + profile.Version,
                    profile.Loader, profile.ModCount.HasValue ? profile.ModCount + " mods" : null, state }
                    .Where(value => !string.IsNullOrWhiteSpace(value)));
                var card = ModdedProfileCard(provider, profile.Name, details, added, ready, true, action =>
                {
                    if (!ImportMinecraftProfile(profile, target, profile.Shortcut)) return;
                    notice.Text = "Added " + profile.Name + ". Click Done, then use the game's Play button to choose an instance.";
                    action.Text = "✓ Added";
                }, LoadProfileIcon(profile.Icon, 80));
                var row = new DockPanel();
                if (curse && !ready && !CurseForgeProfiles.IsShortcut(saved?.CurseForgeShortcut))
                {
                    var link = ToolButton("Link shortcut", () =>
                    {
                        string shortcut = PickCurseForgeShortcut(profile.Name);
                        if (shortcut != null && ImportMinecraftProfile(profile, target, shortcut))
                            OpenMinecraftProfiles(provider, target);
                    });
                    link.VerticalAlignment = VerticalAlignment.Center;
                    link.ToolTip = "Choose a desktop shortcut created by CurseForge for this pack.";
                    DockPanel.SetDock(link, Dock.Right);
                    row.Children.Add(link);
                }
                row.Children.Add(card);
                rows.Children.Add(row);
                cards.Add((row, profile.Name));
            }
            if (cards.Count != 0)
                top.Children.Add(ProviderSearch("Search profiles", query =>
                {
                    foreach (var item in cards) item.Row.Visibility = item.Name.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0 ?
                        Visibility.Visible : Visibility.Collapsed;
                }));
            else rows.Children.Add(ToolsNote("No profiles found. Change the data folder or install a modpack in " + provider + "."));
            var done = ToolButton("Done", () => { if (target == null) ClosePanel(); else OpenInstanceChooser(target); });
            done.SetResourceReference(BackgroundProperty, "AppAccent");
            done.SetResourceReference(ForegroundProperty, "AppAccentInk");
            done.SetResourceReference(BorderBrushProperty, "AppAccent");
            var footerButtons = new WrapPanel { Children = {
                ToolButton("‹ Back", () => { if (target == null) OpenModdedProviderPicker(); else OpenMinecraftProviderPicker(target); }),
                ToolButton("Open " + provider, () => OpenModManager(provider)),
                ToolButton("Change data folder", () => ChooseMinecraftFolder(provider, target)),
                ToolButton("Rescan", () => OpenMinecraftProfiles(provider, target)) } };
            var addAll = ToolButton("Import ready instances", () =>
            {
                var result = RunBulkImport(batch => AddReadyMinecraftProfiles(profiles, target, batch));
                ShowMinecraftProfiles(provider, target, profiles, result);
            });
            addAll.ToolTip = "Adds only instances marked Ready to launch.";
            addAll.IsEnabled = anyReady;
            footerButtons.Children.Add(addAll);
            DockPanel.SetDock(done, Dock.Right);
            var footer = new DockPanel { Margin = new Thickness(0, 8, 0, 0), Children = { done, footerButtons } };
            DockPanel.SetDock(top, Dock.Top);
            DockPanel.SetDock(footer, Dock.Bottom);
            ShowPanel(provider + " · Choose profile", new DockPanel { Children = { top, footer, ToolsScroll(rows) } }, centered: true);
        }

        internal static ImageSource LoadProfileIcon(string path, int decodeWidth)
        {
            try
            {
                if (CurseForgeProfiles.IsCoverUrl(path))
                {
                    var cover = new BitmapImage();
                    cover.BeginInit();
                    cover.DecodePixelWidth = decodeWidth;
                    cover.UriSource = new Uri(path, UriKind.Absolute);
                    cover.EndInit();
                    if (cover.CanFreeze) cover.Freeze();
                    return cover;
                }
                if (!File.Exists(path) || new FileInfo(path).Length > 8 * 1024 * 1024) return null;
                using (var stream = File.OpenRead(path))
                {
                    var image = new BitmapImage();
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.DecodePixelWidth = decodeWidth;
                    image.StreamSource = stream;
                    image.EndInit();
                    image.Freeze();
                    return image;
                }
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is NotSupportedException || error is ArgumentException || error is InvalidOperationException || error is FormatException) { return null; }
        }
        private static bool ProfileReady(MinecraftModProfile profile) => profile.Installed && (profile.Provider == "CurseForge" ?
            profile.DirectUri != null || CurseForgeProfiles.IsShortcut(profile.Shortcut) : profile.Id != null && File.Exists(profile.Launcher));

        private static bool SameMinecraftProfile(LaunchProfile instance, MinecraftModProfile profile) =>
            profile.Provider == "CurseForge" ? string.Equals(instance.CurseForgeProfileDirectory, profile.Directory, StringComparison.OrdinalIgnoreCase) :
            string.Equals(instance.ModrinthProfileDirectory, profile.Directory, StringComparison.OrdinalIgnoreCase) ||
            (profile.Id != null && instance.ModrinthInstanceId == profile.Id);

        private void OpenMinecraftProviderPicker(Game target)
        {
            var choices = new StackPanel { Children = {
                ProviderOption("CurseForge", "Import installed Minecraft modpacks", () => OpenCurseForgeProfiles(target)),
                ProviderOption("Modrinth", "Import installed Minecraft instances", () => OpenModrinthProfiles(target)),
                ToolButton("Add manually", () => EditProfile(target, null, false, addInstance: true)),
                ToolButton("‹ Back to instances", () => OpenInstanceChooser(target)) } };
            ShowPanel("Add instance", choices, choices.Children[0] as UIElement, centered: true);
        }

        private static string FindModManager(string provider)
        {
            string launcher = provider == "Modrinth" ? ModrinthProfiles.FindLauncher() : ModrinthProfiles.RegisteredLauncher(provider.ToLowerInvariant());
            if (launcher != null) return launcher;
            string shortcutName = provider == "Thunderstore" ? "Thunderstore Mod Manager.lnk" : provider == "Modrinth" ? "Modrinth App.lnk" : "CurseForge.lnk";
            foreach (var folder in new[] { Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms) })
            {
                if (!Directory.Exists(folder)) continue;
                launcher = Directory.EnumerateFiles(folder, shortcutName, SearchOption.AllDirectories).FirstOrDefault();
                if (launcher != null) return launcher;
            }
            return null;
        }

        private bool findingModManager;

        private async void OpenModManager(string provider)
        {
            if (findingModManager) return;
            findingModManager = true;
            try
            {
                string launcher = await Task.Run(() => FindModManager(provider));
                if (libraryClosed) return;
                if (launcher == null) throw new InvalidOperationException("Install or repair " + provider + " first.");
                using (Process.Start(new ProcessStartInfo(launcher) { UseShellExecute = true })) { }
            }
            catch (Exception error) { if (!libraryClosed) AnnounceError(error.Message); }
            finally { findingModManager = false; }
        }

        private string PickCurseForgeShortcut(string name)
        {
            var picker = new OpenFileDialog { Filter = "Desktop shortcuts (*.lnk;*.url)|*.lnk;*.url", CheckFileExists = true,
                DereferenceLinks = false, InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Title = "Choose the CurseForge shortcut for " + name };
            return picker.ShowDialog(this) == true && CurseForgeProfiles.IsShortcut(picker.FileName) ? picker.FileName : null;
        }

        private void ChooseMinecraftFolder(string provider, Game target)
        {
            bool curse = provider == "CurseForge";
            using (var picker = new System.Windows.Forms.FolderBrowserDialog {
                Description = curse ? "Choose the CurseForge Minecraft folder containing Instances" : "Choose the Modrinth data folder containing app.db or profiles",
                ShowNewFolderButton = false, SelectedPath = curse ? preferences.CurseForgeDataFolder ?? CurseForgeProfiles.DefaultFolder :
                    preferences.ModrinthDataFolder ?? ModrinthProfiles.DefaultFolder })
            {
                if (picker.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                string path = picker.SelectedPath.TrimEnd('\\');
                if (Path.GetFileName(path).Equals(curse ? "Instances" : "profiles", StringComparison.OrdinalIgnoreCase)) path = Path.GetDirectoryName(path);
                if (curse) preferences.CurseForgeDataFolder = path; else preferences.ModrinthDataFolder = path;
                QueuePreferences();
            }
            OpenMinecraftProfiles(provider, target);
        }

        private bool ImportMinecraftProfile(MinecraftModProfile profile, Game target, string shortcut, ModImportResult batch = null)
        {
            try
            {
                var game = target ?? Games.FirstOrDefault(IsMinecraftJava);
                string trackingExecutable = profile.Java;
                if (trackingExecutable != null && Games.Any(other => other != game &&
                    GameProcesses.TrackingPaths(other).Contains(trackingExecutable, StringComparer.OrdinalIgnoreCase)))
                    trackingExecutable = null;
                bool curse = profile.Provider == "CurseForge";
                var instance = new LaunchProfile { Name = profile.Name.Equals("Default", StringComparison.OrdinalIgnoreCase)
                    ? "Default (" + profile.Provider + ")" : profile.Name, Executable = trackingExecutable, ModProvider = profile.Provider,
                    CurseForgeProfileDirectory = curse ? profile.Directory : null, CurseForgeShortcut = curse ? shortcut : null,
                    ModrinthProfileDirectory = curse ? null : profile.Directory, ModrinthInstanceId = curse ? null : profile.Id,
                    ModpackArtworkPath = profile.Icon };
                if (game == null)
                {
                    string vanilla = Path.Combine(CurseForgeProfiles.DefaultFolder, "Install", "minecraft.exe");
                    string launcher = curse ? profile.Launcher : File.Exists(vanilla) ? vanilla : profile.Launcher;
                    if (!File.Exists(launcher)) throw new FileNotFoundException("Install the Minecraft or " + profile.Provider + " launcher first.");
                    var draft = new GameSettings { Name = "Minecraft Java Edition", Executable = launcher,
                        Arguments = Path.GetFileName(launcher).Equals("minecraft.exe", StringComparison.OrdinalIgnoreCase) ?
                            "--workDir \"" + Path.GetDirectoryName(launcher) + "\"" : null,
                        Profiles = new List<LaunchProfile> { instance } };
                    game = catalog.Save(draft, null);
                }
                else
                {
                    var draft = game.Settings.Copy();
                    if (draft.Profiles == null) draft.Profiles = new List<LaunchProfile>();
                    var existing = draft.Profiles.FirstOrDefault(item => SameMinecraftProfile(item, profile));
                    if (existing == null)
                    {
                        string name = instance.Name;
                        for (int suffix = 2; draft.Profiles.Any(item => string.Equals(item.Name, instance.Name,
                            StringComparison.CurrentCultureIgnoreCase)); suffix++) instance.Name = name + " (" + suffix + ")";
                        draft.Profiles.Add(instance);
                    }
                    else
                    {
                        existing.Executable = trackingExecutable;
                        existing.ModProvider = profile.Provider;
                        existing.ModpackArtworkPath = profile.Icon;
                        if (curse && shortcut != null) existing.CurseForgeShortcut = shortcut;
                        if (!curse) { existing.ModrinthProfileDirectory = profile.Directory; existing.ModrinthInstanceId = profile.Id; }
                    }
                    game = catalog.Save(draft, null);
                }
                if (batch == null)
                {
                    CommitPreferences();
                    GameShortcutsChanged?.Invoke();
                    ShowImportedInstanceHint(game, profile.Name);
                }
                return true;
            }
            catch (Exception error)
            {
                if (batch == null) AnnounceError("Couldn't add the modpack. " + error.Message);
                else batch.Details.Add(profile.Provider + " · " + profile.Name + " — " + error.Message);
                return false;
            }
        }
    }
}
