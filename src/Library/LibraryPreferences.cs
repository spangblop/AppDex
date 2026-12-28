using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace GameShelf
{
    internal enum StartupMode { LaunchApp, LaunchInTray, None }
    internal enum EasterEggState { Hidden, Unlocked, Armed, Triggered }
    internal enum LibraryLayout { Standard, Editorial, Workshop, Playground, Cinematic }
    internal enum BackgroundArtworkLayout { Corners, Single, Full }
    internal enum BackgroundArtworkPosition { TopRight, TopLeft, BottomRight, BottomLeft, Center }
    internal enum BackgroundArtworkAnimation { Slide, Fade, Zoom, Instant }

    [DataContract]
    internal sealed class AppGroup
    {
        [DataMember] public string Id { get; set; }
        [DataMember] public string Name { get; set; }
        [DataMember] public bool Open { get; set; } = true;
        [DataMember] public List<string> Apps { get; set; } = new List<string>();
    }

    [DataContract]
    internal sealed class LibraryPreferences
    {
        [DataMember] public int Sort = 1;
        [DataMember(EmitDefaultValue = false)] public bool AlphabeticalSortDescending;
        [DataMember] public int Source;
        [DataMember(EmitDefaultValue = false)] public int Style;
        [DataMember] public AppearanceOptions Appearance = AppAppearance.Defaults();
        [DataMember(EmitDefaultValue = false)] public List<AppearancePreset> Presets = new List<AppearancePreset>();
        [DataMember] public double Scale = AppAppearance.DefaultScale;
        [DataMember(EmitDefaultValue = false)] public bool DisableResponsiveScaling;
        [DataMember] public string Accent = AppAppearance.DefaultAccent;
        // Read the marker written by Beta 0.6.2 and remove it the next time preferences are saved.
        [DataMember(EmitDefaultValue = false)] private bool blueAccentMigrated;
        [DataMember(EmitDefaultValue = false)] public bool ConfirmLaunch;
        [DataMember(EmitDefaultValue = false)] public bool QuitAfterLaunch;
        [DataMember(EmitDefaultValue = false)] public bool MinimizeAfterLaunch;
        [DataMember(EmitDefaultValue = false)] public bool QuitOnWindowClose;
        [DataMember(EmitDefaultValue = false)] public bool SkipQuitConfirmation;
        [DataMember(EmitDefaultValue = false)] public bool StartupInTray;
        [DataMember(EmitDefaultValue = false)] public StartupMode? StartupChoice;
        [DataMember(EmitDefaultValue = false)] public bool StartupWarningAcknowledged;
        [DataMember(Name = "ReducedTrayMemory", EmitDefaultValue = false)] private bool? reducedTrayMemory;
        [DataMember(EmitDefaultValue = false)] public bool ShowDragTargets;
        [DataMember(EmitDefaultValue = false)] public bool ShowDragFrameTiming;
        [DataMember(EmitDefaultValue = false)] public bool ShowTrayMemory;
        [DataMember(EmitDefaultValue = false)] public LibraryLayout CurrentLibraryLayout;
        [DataMember(EmitDefaultValue = false)] public LibraryLayout LastExperimentalLayout;
        [DataMember(EmitDefaultValue = false)] public Dictionary<string, AppearancePreset> LayoutLooks;
        [DataMember(EmitDefaultValue = false)] public Dictionary<string, bool> LayoutPinnedRails;
        [DataMember(EmitDefaultValue = false)] public bool UiSoundsEnabled;
        [DataMember(EmitDefaultValue = false)] public bool DisableUpdateNotifications;
        [DataMember(EmitDefaultValue = false)] public bool DisableHoverArtwork;
        [DataMember(EmitDefaultValue = false)] public bool DisableAutomaticBackups;
        [DataMember(EmitDefaultValue = false)] public bool DisableLibraryPagination;
        [DataMember(EmitDefaultValue = false)] public int? LibraryPageLimit;
        [DataMember(EmitDefaultValue = false)] public BackgroundArtworkLayout ArtworkBackgroundLayout;
        [DataMember(EmitDefaultValue = false)] public BackgroundArtworkPosition ArtworkBackgroundPosition;
        [DataMember(EmitDefaultValue = false)] public BackgroundArtworkAnimation ArtworkBackgroundAnimation;
        [DataMember(EmitDefaultValue = false)] public EasterEggState EasterEgg;
        [DataMember(EmitDefaultValue = false)] public bool FreddyScareSeen;
        [DataMember(EmitDefaultValue = false)] public bool DisableFreddyScare;
        [DataMember(EmitDefaultValue = false)] public bool FreddyScarePrimed;
        [DataMember(EmitDefaultValue = false)] public string FreddyScareTarget;
        [DataMember(EmitDefaultValue = false)] private bool profileUpdatedFor073 = true;
        [DataMember(EmitDefaultValue = false)] public int? QuickLaunchModifiers;
        [DataMember(EmitDefaultValue = false)] public int? QuickLaunchKey;
        [DataMember(EmitDefaultValue = false)] public QuickLaunchAppearance QuickLaunchLook = new QuickLaunchAppearance();
        [DataMember(EmitDefaultValue = false)] public Dictionary<string, string> SelectedInstances = new Dictionary<string, string>(StringComparer.Ordinal);
        [DataMember(EmitDefaultValue = false)] public Dictionary<string, string> DefaultInstances = new Dictionary<string, string>(StringComparer.Ordinal);
        [DataMember(EmitDefaultValue = false)] public List<string> RememberInstanceWithoutPrompt = new List<string>();
        [DataMember(EmitDefaultValue = false)] public List<string> RememberQuickLaunchInstanceWithoutPrompt = new List<string>();
        // Keep the earlier acknowledgement when a profile is opened by an older build.
        [DataMember(EmitDefaultValue = false)] public bool SawVersionOneIntro = false;
        [DataMember(EmitDefaultValue = false)] public string LastSeenWhatsNewVersion;
        [DataMember(EmitDefaultValue = false)] public bool SeenModdedIntro;
        [DataMember(EmitDefaultValue = false)] public bool SeenBulkModdedIntro;
        [DataMember(EmitDefaultValue = false)] public string ThunderstoreDataFolder;
        [DataMember(EmitDefaultValue = false)] public string CurseForgeDataFolder;
        [DataMember(EmitDefaultValue = false)] public string ModrinthDataFolder;
        [DataMember(EmitDefaultValue = false)] public bool SyncSteam;
        [DataMember(EmitDefaultValue = false)] public bool SyncSteamPlaytime;
        [DataMember(EmitDefaultValue = false)] public Dictionary<string, bool> SteamPlaytimeOverrides = new Dictionary<string, bool>(StringComparer.Ordinal);
        [DataMember(EmitDefaultValue = false)] public bool SyncEpic;
        [DataMember] public List<string> Order = new List<string>();
        [DataMember] public List<string> Pins = new List<string>();
        [DataMember(EmitDefaultValue = false)] public bool PinnedSidebarCollapsed;
        [DataMember] public List<AppGroup> Groups = new List<AppGroup>();
        [DataMember(EmitDefaultValue = false)] public List<string> DiceBlacklist = new List<string>();

        internal bool ReducedTrayMemory
        {
            get => reducedTrayMemory ?? false;
            set => reducedTrayMemory = value;
        }

        internal int LibraryPageSize => LibraryPageLimit.GetValueOrDefault() > 0 ? LibraryPageLimit.Value : 50;

        internal bool GlobalSteamPlaytime => SyncSteamPlaytime;

        internal bool SteamPlaytimeLinked(string gameId) => SteamPlaytimeOverrides.TryGetValue(gameId, out bool linked)
            ? linked : GlobalSteamPlaytime;

        internal void SetSteamPlaytimeLink(string gameId, bool linked)
        {
            if (linked == GlobalSteamPlaytime) SteamPlaytimeOverrides.Remove(gameId);
            else SteamPlaytimeOverrides[gameId] = linked;
        }

        internal void SetGlobalSteamPlaytime(bool enabled)
        {
            if (SyncSteamPlaytime == enabled) return;
            SyncSteamPlaytime = enabled;
            if (enabled)
                foreach (string id in SteamPlaytimeOverrides.Where(entry => !entry.Value).Select(entry => entry.Key).ToArray())
                    SteamPlaytimeOverrides.Remove(id);
        }

        private static DataContractJsonSerializer Serializer() { return new DataContractJsonSerializer(typeof(LibraryPreferences)); }

        internal string LoadError { get; private set; }

        internal static void PreserveBeforeDowngrade(string folder)
        {
            string file = Path.Combine(folder, "preferences.json");
            if (File.Exists(file)) Load(file, strict: true).Save(Path.Combine(folder, "preferences-before-downgrade.json"));
        }

        // Only merge fields that 1.2.x cannot represent. All settings it can edit remain authoritative.
        internal static void RecoverAfterDowngrade(string folder)
        {
            string saved = Path.Combine(folder, "preferences-before-downgrade.json");
            string file = Path.Combine(folder, "preferences.json");
            if (!File.Exists(saved) || !File.Exists(file)) return;
            var previous = Load(saved, strict: true);
            var current = Load(file, strict: true);
            current.DisableAutomaticBackups = previous.DisableAutomaticBackups;
            current.DisableLibraryPagination = previous.DisableLibraryPagination;
            current.LibraryPageLimit = previous.LibraryPageLimit;
            current.AlphabeticalSortDescending = previous.AlphabeticalSortDescending;
            current.ArtworkBackgroundLayout = previous.ArtworkBackgroundLayout;
            current.ArtworkBackgroundPosition = previous.ArtworkBackgroundPosition;
            current.ArtworkBackgroundAnimation = previous.ArtworkBackgroundAnimation;
            if (!current.QuickLaunchLook.SelectedGamesOnly)
            {
                current.QuickLaunchLook.PinnedGamesOnly = previous.QuickLaunchLook.PinnedGamesOnly;
                current.QuickLaunchLook.RecentlyPlayedOnly = previous.QuickLaunchLook.RecentlyPlayedOnly;
                current.QuickLaunchLook.Normalize();
            }
            current.Save(file);
            File.Delete(saved);
        }

        internal static LibraryPreferences Load(string file, bool strict = false)
        {
            try
            {
                using (var input = File.OpenRead(file))
                {
                    var prefs = (LibraryPreferences)Serializer().ReadObject(input);
                    if (prefs != null && prefs.Order != null && prefs.Pins != null && prefs.Groups != null)
                    {
                        var groupIds = new HashSet<string>(StringComparer.Ordinal);
                        if (prefs.Groups.Any(group => group == null || string.IsNullOrEmpty(group.Id) ||
                            !groupIds.Add(group.Id) || group.Name == null || group.Apps == null))
                            throw new InvalidDataException("Invalid or duplicate app group.");
                        prefs.Sort = Math.Max(0, Math.Min(4, prefs.Sort));
                        prefs.Source = Math.Max(0, Math.Min(4, prefs.Source));
                        if (prefs.StartupChoice.HasValue && !Enum.IsDefined(typeof(StartupMode), prefs.StartupChoice.Value))
                            prefs.StartupChoice = null;
                        if (prefs.Appearance == null) prefs.Appearance = AppAppearance.FromLegacyStyle(prefs.Style);
                        prefs.Appearance.Normalize();
                        if (!Enum.IsDefined(typeof(BackgroundArtworkLayout), prefs.ArtworkBackgroundLayout)) prefs.ArtworkBackgroundLayout = BackgroundArtworkLayout.Corners;
                        if (!Enum.IsDefined(typeof(BackgroundArtworkPosition), prefs.ArtworkBackgroundPosition)) prefs.ArtworkBackgroundPosition = BackgroundArtworkPosition.TopRight;
                        if (!Enum.IsDefined(typeof(BackgroundArtworkAnimation), prefs.ArtworkBackgroundAnimation)) prefs.ArtworkBackgroundAnimation = BackgroundArtworkAnimation.Slide;
                        if (!Enum.IsDefined(typeof(LibraryLayout), prefs.CurrentLibraryLayout)) prefs.CurrentLibraryLayout = LibraryLayout.Standard;
                        if (!Enum.IsDefined(typeof(LibraryLayout), prefs.LastExperimentalLayout)) prefs.LastExperimentalLayout = LibraryLayout.Standard;
                        if (prefs.LayoutLooks != null)
                        {
                            foreach (string key in prefs.LayoutLooks.Keys.ToArray())
                            {
                                var look = prefs.LayoutLooks[key];
                                if (look?.Appearance == null || !Enum.TryParse(key, out LibraryLayout layout) || !Enum.IsDefined(typeof(LibraryLayout), layout))
                                    prefs.LayoutLooks.Remove(key);
                                else { look.Name = key; look.Normalize(); }
                            }
                        }
                        if (prefs.QuickLaunchLook == null) prefs.QuickLaunchLook = new QuickLaunchAppearance();
                        prefs.QuickLaunchLook.Normalize();
                        prefs.SelectedInstances = new Dictionary<string, string>(prefs.SelectedInstances ??
                            new Dictionary<string, string>(), StringComparer.Ordinal);
                        prefs.DefaultInstances = new Dictionary<string, string>(prefs.DefaultInstances ??
                            new Dictionary<string, string>(), StringComparer.Ordinal);
                        prefs.SteamPlaytimeOverrides = new Dictionary<string, bool>(prefs.SteamPlaytimeOverrides ??
                            new Dictionary<string, bool>(), StringComparer.Ordinal);
                        prefs.RememberInstanceWithoutPrompt = (prefs.RememberInstanceWithoutPrompt ?? new List<string>())
                            .Where(id => !string.IsNullOrEmpty(id)).Distinct(StringComparer.Ordinal).ToList();
                        prefs.RememberQuickLaunchInstanceWithoutPrompt = (prefs.RememberQuickLaunchInstanceWithoutPrompt ?? new List<string>())
                            .Where(id => !string.IsNullOrEmpty(id)).Distinct(StringComparer.Ordinal).ToList();
                        prefs.Style = 0;
                        if (!prefs.profileUpdatedFor073)
                        {
                            prefs.EasterEgg = EasterEggState.Hidden;
                            prefs.profileUpdatedFor073 = true;
                        }
                        prefs.DiceBlacklist = (prefs.DiceBlacklist ?? new List<string>())
                            .Where(id => !string.IsNullOrEmpty(id)).Distinct(StringComparer.Ordinal).ToList();
                        if (!(prefs.Scale >= 0.75 && prefs.Scale <= 1.5)) prefs.Scale = 1;
                        prefs.Accent = AppAppearance.Hex(AppAppearance.ReadColor(prefs.Accent));
                        if (prefs.blueAccentMigrated && prefs.Accent == "#5094FF")
                            prefs.Accent = AppAppearance.DefaultAccent;
                        prefs.blueAccentMigrated = false;
                        prefs.NormalizePresets();
                        return prefs;
                    }
                    throw new InvalidDataException("Missing library order, pins or groups.");
                }
            }
            catch (FileNotFoundException) when (!strict) { return new LibraryPreferences(); }
            catch (DirectoryNotFoundException) when (!strict) { return new LibraryPreferences(); }
            catch (Exception e) when (e is IOException || e is InvalidDataException || e is SerializationException ||
                e is UnauthorizedAccessException || e is ArgumentException || e is System.Xml.XmlException || e is FormatException)
            {
                const string message = "Couldn't read preferences.json. ";
                if (strict) throw new InvalidDataException(message + e.Message, e);
                return new LibraryPreferences { LoadError = message + "Settings won't be saved. Reopen AppDex or restore a backup from Tools." };
            }
        }

        internal void Save(string file)
        {
            if (LoadError != null) throw new InvalidOperationException(LoadError);
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string temp = file + ".tmp";
            using (var output = File.Create(temp))
            {
                Serializer().WriteObject(output, this);
                output.Flush(true);
            }
            if (File.Exists(file)) File.Replace(temp, file, null);
            else File.Move(temp, file);
        }

        private void NormalizePresets()
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Presets = (Presets ?? new List<AppearancePreset>()).Where(preset =>
                preset != null && preset.Appearance != null && !string.IsNullOrWhiteSpace(preset.Name) &&
                preset.Name.Trim().Length <= AppearancePreset.NameLimit && names.Add(preset.Name.Trim())).ToList();
            foreach (var preset in Presets) preset.Normalize();
        }

        internal void Sync(IEnumerable<string> ids)
        {
            var remaining = new HashSet<string>(ids);
            var claimed = new HashSet<string>();
            if (Groups.Count > 0)
            {
                var ordered = new HashSet<string>(Order);
                Groups = Groups.Where(g => g != null && g.Id != null && g.Apps != null && ordered.Contains(g.Id)).ToList();
            }
            foreach (var g in Groups)
                g.Apps = g.Apps.Where(id => remaining.Contains(id) && claimed.Add(id)).ToList();
            DropEmptyGroups();
            var roots = new HashSet<string>(remaining.Except(claimed).Concat(Groups.Select(g => g.Id)));
            Order = Order.Where(roots.Remove).Concat(ids.Where(roots.Remove)).ToList();
            Pins = Pins.Where(remaining.Contains).Distinct().ToList();
            foreach (string id in SelectedInstances.Keys.Where(id => !remaining.Contains(id)).ToArray())
                SelectedInstances.Remove(id);
            foreach (string id in DefaultInstances.Keys.Where(id => !remaining.Contains(id)).ToArray())
                DefaultInstances.Remove(id);
            foreach (string id in SteamPlaytimeOverrides.Keys.Where(id => !remaining.Contains(id)).ToArray())
                SteamPlaytimeOverrides.Remove(id);
            RememberInstanceWithoutPrompt.RemoveAll(id => !remaining.Contains(id));
            RememberQuickLaunchInstanceWithoutPrompt.RemoveAll(id => !remaining.Contains(id));
        }

        internal AppGroup GroupOf(string id) { return Groups.FirstOrDefault(g => g.Apps.Contains(id)); }

        internal LibraryPreferences Copy()
        {
            var preview = (LibraryPreferences)MemberwiseClone();
            preview.Appearance = Appearance.Copy();
            preview.QuickLaunchLook = QuickLaunchLook.Copy();
            preview.SelectedInstances = new Dictionary<string, string>(SelectedInstances, StringComparer.Ordinal);
            preview.DefaultInstances = new Dictionary<string, string>(DefaultInstances, StringComparer.Ordinal);
            preview.SteamPlaytimeOverrides = new Dictionary<string, bool>(SteamPlaytimeOverrides, StringComparer.Ordinal);
            preview.RememberInstanceWithoutPrompt = new List<string>(RememberInstanceWithoutPrompt);
            preview.RememberQuickLaunchInstanceWithoutPrompt = new List<string>(RememberQuickLaunchInstanceWithoutPrompt);
            preview.Presets = Presets.Select(preset => preset.Copy()).ToList();
            preview.LayoutLooks = LayoutLooks?.ToDictionary(pair => pair.Key, pair => pair.Value.Copy());
            preview.LayoutPinnedRails = LayoutPinnedRails == null ? null : new Dictionary<string, bool>(LayoutPinnedRails);
            preview.Order = new List<string>(Order);
            preview.Pins = new List<string>(Pins);
            preview.DiceBlacklist = new List<string>(DiceBlacklist);
            preview.Groups = Groups.Select(g => new AppGroup {
                Id = g.Id, Name = g.Name, Open = g.Open, Apps = new List<string>(g.Apps) }).ToList();
            return preview;
        }

        internal void SelectLibraryLayout(LibraryLayout layout)
        {
            if (CurrentLibraryLayout == layout) return;
            if (LayoutLooks == null) LayoutLooks = new Dictionary<string, AppearancePreset>();
            if (LayoutPinnedRails == null) LayoutPinnedRails = new Dictionary<string, bool>();
            LayoutLooks[CurrentLibraryLayout.ToString()] = AppearancePreset.Capture(this, CurrentLibraryLayout.ToString());
            LayoutPinnedRails[CurrentLibraryLayout.ToString()] = PinnedSidebarCollapsed;
            if (!LayoutLooks.TryGetValue(layout.ToString(), out AppearancePreset look))
                look = AppAppearance.ExperimentalLayoutPreset(layout, Scale);
            look.ApplyTo(this);
            PinnedSidebarCollapsed = LayoutPinnedRails.TryGetValue(layout.ToString(), out bool collapsed) ? collapsed : layout == LibraryLayout.Playground;
            CurrentLibraryLayout = layout;
            if (layout != LibraryLayout.Standard) LastExperimentalLayout = layout;
        }

        private void DropEmptyGroups()
        {
            foreach (var g in Groups.Where(g => g.Apps.Count == 0).ToArray())
            {
                Groups.Remove(g);
                Order.Remove(g.Id);
            }
        }

        internal void Move(string id, string target, bool into, bool before)
        {
            if (id == target) return;
            var sourceGroup = GroupOf(id);
            var destination = Groups.FirstOrDefault(g => g.Id == target) ?? GroupOf(target);
            var movingGroup = Groups.FirstOrDefault(g => g.Id == id);
            if (movingGroup != null)
            {
                if (destination == movingGroup) return;
                Insert(Order, id, destination == null ? target : destination.Id, before);
                return;
            }

            if (sourceGroup != null) sourceGroup.Apps.Remove(id);
            else Order.Remove(id);
            if (destination != null && (target != destination.Id || into))
            {
                if (target == destination.Id) destination.Apps.Add(id);
                else Insert(destination.Apps, id, target, before);
                destination.Open = true;
            }
            else if (destination == null && into && target != null && Order.Contains(target))
            {
                var group = new AppGroup { Id = "group-" + Guid.NewGuid().ToString("N"), Name = "New group" };
                group.Apps.Add(target);
                group.Apps.Add(id);
                Order[Order.IndexOf(target)] = group.Id;
                Groups.Add(group);
            }
            else Insert(Order, id, target, before);
            DropEmptyGroups();
        }

        internal void Ungroup(string id)
        {
            var group = GroupOf(id);
            if (group == null) return;
            group.Apps.Remove(id);
            Insert(Order, id, group.Id, false);
            DropEmptyGroups();
        }

        internal void Dissolve(AppGroup group)
        {
            int index = Order.IndexOf(group.Id);
            if (index >= 0) { Order.RemoveAt(index); Order.InsertRange(index, group.Apps); }
            Groups.Remove(group);
        }

        private static void Insert(List<string> list, string id, string target, bool before)
        {
            list.Remove(id);
            int index = target == null ? -1 : list.IndexOf(target);
            list.Insert(index < 0 ? list.Count : index + (before ? 0 : 1), id);
        }
    }
}
