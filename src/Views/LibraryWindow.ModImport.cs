using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace GameShelf
{
    public partial class LibraryWindow
    {
        private bool bulkModImportBusy;

        private void ShowImportedInstanceHint(Game game, string name)
        {
            string message = "Added " + name + ". " + (preferences.RememberInstanceWithoutPrompt.Contains(game.Id)
                ? "Use the game's Play button to choose an instance." : "Launch " + game.Name + " normally and you'll be asked which instance to play.");
            Announce(message);
            ShowInfoToast(message);
        }

        private sealed class ModImportResult
        {
            internal int Added, Existing, NotReady, Failed;
            internal string SaveError;
            internal bool HasErrors => Failed > 0 || ScanErrors.Count > 0 || SaveError != null;
            internal readonly List<string> Details = new List<string>();
            internal readonly List<string> ScanErrors = new List<string>();
            internal string Message => "Added " + Added + (Added == 1 ? " instance." : " instances.") +
                (Existing == 0 ? "" : " " + Existing + " already in your library.") +
                (NotReady == 0 ? "" : NotReady == 1 ? " 1 needs setup." : " " + NotReady + " need setup.") +
                (Failed == 0 ? "" : " " + Failed + " could not be added.") +
                (ScanErrors.Count == 0 ? "" : " Couldn't scan " + string.Join(", ", ScanErrors) + ".") +
                (SaveError == null ? "" : " " + SaveError);
        }

        private static void AddImportDetails(StackPanel panel, ModImportResult result)
        {
            if (result == null || result.Details.Count == 0) return;
            var list = ToolsScroll(ToolsNote(string.Join("\n", result.Details)));
            list.MaxHeight = 128;
            var details = new Expander { Header = "Skipped instances and errors (" + result.Details.Count + ")", Content = list };
            details.SetResourceReference(ForegroundProperty, "AppText");
            panel.Children.Add(details);
        }

        private ModImportResult RunBulkImport(Action<ModImportResult> add, ModImportResult result = null)
        {
            result = result ?? new ModImportResult();
            try { catalog.ImportProfiles(() => add(result)); }
            catch (Exception error)
            {
                result.Failed += result.Added;
                result.Added = 0;
                result.SaveError = "Import rolled back. " + error.Message;
                result.Details.Add(result.SaveError);
            }
            FinishBulkImport(result);
            return result;
        }

        private void AddReadyMinecraftProfiles(MinecraftModProfile[] profiles, Game target, ModImportResult result)
        {
            foreach (var profile in profiles)
            {
                var game = target ?? Games.FirstOrDefault(IsMinecraftJava);
                string label = profile.Provider + " · " + profile.Name + " — ";
                if (game?.Settings.LaunchProfiles.Any(item => SameMinecraftProfile(item, profile)) == true)
                { result.Existing++; result.Details.Add(label + "Already added."); continue; }
                if (!ProfileReady(profile))
                {
                    result.NotReady++;
                    result.Details.Add(label + (!profile.Installed ? "Installation incomplete." :
                        profile.Provider == "CurseForge" ? "Link a CurseForge shortcut or enable direct launch." :
                        profile.Id == null ? "Missing instance ID." : "Modrinth launcher not found."));
                    continue;
                }
                if (ImportMinecraftProfile(profile, target, profile.Shortcut, result)) result.Added++;
                else result.Failed++;
            }
        }

        private bool HasReadyThunderstoreProfiles(ThunderstoreGame[] groups, Game target) => groups.Any(group =>
        {
            string executable = group.Executable ?? (target ?? MatchThunderstoreGame(group))?.Settings.Executable;
            return group.Profiles.Any(profile => ThunderstoreProfiles.Ready(profile.Directory, executable));
        });

        private void AddReadyThunderstoreProfiles(ThunderstoreGame[] groups, string steamRoot, Game target, ModImportResult result)
        {
            foreach (var group in groups)
            foreach (var profile in group.Profiles)
            {
                var game = target ?? MatchThunderstoreGame(group);
                string label = group.Name + " · " + profile.Name + " — ";
                if (game?.Settings.LaunchProfiles.Any(item => string.Equals(item.ThunderstoreProfileDirectory, profile.Directory, StringComparison.OrdinalIgnoreCase)) == true)
                { result.Existing++; result.Details.Add(label + "Already added."); continue; }
                string executable = group.Executable ?? game?.Settings.Executable;
                if (!ThunderstoreProfiles.Ready(profile.Directory, executable))
                {
                    result.NotReady++;
                    result.Details.Add(label + (!System.IO.File.Exists(executable) ? "Game executable not found." :
                        !profile.Supported ? "No supported BepInEx installation." : "Start this profile in Thunderstore once to prepare its loader."));
                    continue;
                }
                if (ImportThunderstoreInstance(group, profile, executable, steamRoot, target, result)) result.Added++;
                else result.Failed++;
            }
        }

        private void FinishBulkImport(ModImportResult result)
        {
            if (result.Added > 0)
            {
                CommitPreferences();
                GameShortcutsChanged?.Invoke();
            }
            string message = result.Message;
            if (result.Added > 0) message += " Use the Play button on a game to choose an instance.";
            if (result.HasErrors) AnnounceError(message);
            else
            {
                Announce(message);
                if (result.Added > 0) ShowInfoToast(message);
            }
        }

        private void OfferModdedLibrarySync()
        {
            preferences.SeenModdedIntro = true;
            preferences.SeenBulkModdedIntro = true;
            QueuePreferences();
            OfferModdedBulkImport("Library sync is on. You can also do a one-time import of ready instances from Thunderstore, Modrinth and CurseForge.", ClosePanel);
        }

        private void ConfirmModdedBulkImport() => OfferModdedBulkImport(
            "This adds every ready-to-launch instance from Thunderstore, Modrinth and CurseForge to your library.", OpenModdedIntro);

        private void OfferModdedBulkImport(string explanation, System.Action skipAction)
        {
            var add = ToolButton("Import all ready instances", ImportAllModdedInstances);
            var skip = ToolButton("I'll add them myself later", skipAction);
            skip.SetResourceReference(BackgroundProperty, "AppAccent");
            skip.SetResourceReference(ForegroundProperty, "AppAccentInk");
            skip.SetResourceReference(BorderBrushProperty, "AppAccent");
            ShowPanel("Import modded instances?", new StackPanel { Children = {
                ToolsNote(explanation),
                ToolsNote("If you have lots of modded instances, importing all of them may clutter your library."),
                new WrapPanel { Children = { skip, add } } } }, skip, centered: true);
        }

        private async void ImportAllModdedInstances()
        {
            if (bulkModImportBusy || catalog.LoadError != null) return;
            bulkModImportBusy = true;
            var result = new ModImportResult();
            var status = ToolsNote("Finding ready-to-launch modded instances…");
            var progress = new ProgressBar { IsIndeterminate = true, Height = 4, Margin = new Thickness(0, 8, 0, 8) };
            var content = new StackPanel { Children = { status, progress } };
            ShowPanel("Import all ready instances", content, centered: true);
            try
            {
                string thunderFolder = preferences.ThunderstoreDataFolder ?? ThunderstoreProfiles.DefaultDirectory;
                string modrinthFolder = preferences.ModrinthDataFolder;
                string curseFolder = preferences.CurseForgeDataFolder;
                var installed = await Task.Run(() =>
                {
                    var thunder = ScanForBulkImport("Thunderstore", () => DiscoverThunderstore(thunderFolder), result);
                    var modrinth = ScanForBulkImport("Modrinth", () => ModrinthProfiles.Scan(modrinthFolder), result);
                    var curse = ScanForBulkImport("CurseForge", () => CurseForgeProfiles.Scan(curseFolder), result);
                    return (Thunder: thunder, Modrinth: modrinth, Curse: curse);
                });
                if (libraryClosed || !panelOpen || !ReferenceEquals(DrawerContent.Content, content)) return;
                status.Text = "Adding ready instances…";
                RunBulkImport(batch =>
                {
                    if (installed.Thunder.Games != null) AddReadyThunderstoreProfiles(installed.Thunder.Games, installed.Thunder.SteamRoot, null, batch);
                    if (installed.Modrinth != null) AddReadyMinecraftProfiles(installed.Modrinth, null, batch);
                    if (installed.Curse != null) AddReadyMinecraftProfiles(installed.Curse, null, batch);
                }, result);
                AddImportDetails(content, result);
                if (result.HasErrors) AppError.Write(status, result.Message);
                else status.Text = result.Message;
                progress.Visibility = Visibility.Collapsed;
                content.Children.Add(ToolButton("Done", ClosePanel));
            }
            catch (Exception error)
            {
                AnnounceError("Couldn't finish importing modded instances. " + error.Message);
                AppError.Write(status, result.Message + " " + error.Message);
                progress.Visibility = Visibility.Collapsed;
                content.Children.Add(ToolButton("Done", ClosePanel));
            }
            finally { bulkModImportBusy = false; }
        }

        private static T ScanForBulkImport<T>(string provider, Func<T> scan, ModImportResult result)
        {
            try { return scan(); }
            catch (Exception error)
            {
                result.ScanErrors.Add(provider);
                result.Details.Add(provider + " — " + error.Message);
                return default(T);
            }
        }
    }
}
