using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;

namespace GameShelf
{
    internal enum QuickLaunchDensity { Comfortable, Compact, Spacious }
    internal enum QuickLaunchTheme { MatchAppDex, Slate, Light }
    internal enum QuickLaunchLayout { List, Tiles }

    [DataContract]
    internal sealed class QuickLaunchAppearance
    {
        internal const int DefaultWidth = 590, MinWidth = 400, MaxWidth = 640;
        internal const int DefaultRows = 4, MinRows = 4, MaxRows = 10;
        internal const int DefaultRadius = 9, MinRadius = 8, MaxRadius = 28;
        private const QuickLaunchDensity DefaultDensity = QuickLaunchDensity.Compact;
        private const QuickLaunchLayout DefaultLayout = QuickLaunchLayout.Tiles;

        [DataMember] public int Width = DefaultWidth;
        [DataMember] public int VisibleRows = DefaultRows;
        [DataMember] public int CornerRadius = DefaultRadius;
        [DataMember] public QuickLaunchDensity Density = DefaultDensity;
        [DataMember] public QuickLaunchTheme Theme;
        [DataMember(EmitDefaultValue = false)] public QuickLaunchLayout Layout = DefaultLayout;
        [DataMember(EmitDefaultValue = false)] public int TileColumns;
        [DataMember(EmitDefaultValue = false)] public bool ManualTileOrder;
        [DataMember(EmitDefaultValue = false)] public List<string> TileOrder = new List<string>();
        [DataMember(EmitDefaultValue = false)] public bool SelectedGamesOnly;
        [DataMember(EmitDefaultValue = false)] public bool PinnedGamesOnly;
        [DataMember(EmitDefaultValue = false)] public bool RecentlyPlayedOnly;
        [DataMember(EmitDefaultValue = false)] public List<string> SelectedGameIds = new List<string>();
        [DataMember] public bool HideArtwork;

        internal void Normalize()
        {
            Width = NormalizeValue(Width, DefaultWidth, MinWidth, MaxWidth);
            VisibleRows = NormalizeValue(VisibleRows, DefaultRows, MinRows, MaxRows);
            CornerRadius = NormalizeValue(CornerRadius, DefaultRadius, MinRadius, MaxRadius);
            if (!Enum.IsDefined(typeof(QuickLaunchDensity), Density)) Density = DefaultDensity;
            if (!Enum.IsDefined(typeof(QuickLaunchTheme), Theme)) Theme = QuickLaunchTheme.MatchAppDex;
            if (!Enum.IsDefined(typeof(QuickLaunchLayout), Layout)) Layout = DefaultLayout;
            if (TileColumns < 2 || TileColumns > 4) TileColumns = 0;
            TileOrder = NormalizeIds(TileOrder);
            SelectedGameIds = NormalizeIds(SelectedGameIds);
            if (PinnedGamesOnly) SelectedGamesOnly = false;
            if (RecentlyPlayedOnly) PinnedGamesOnly = SelectedGamesOnly = false;
        }

        private static int NormalizeValue(int value, int fallback, int minimum, int maximum) =>
            value == 0 ? fallback : Math.Min(maximum, Math.Max(minimum, value));

        private static List<string> NormalizeIds(List<string> ids) =>
            (ids ?? Enumerable.Empty<string>()).Where(id => !string.IsNullOrEmpty(id)).Distinct(StringComparer.Ordinal).ToList();

        internal bool UsesManualOrder => Layout == QuickLaunchLayout.Tiles && ManualTileOrder && !RecentlyPlayedOnly;

        internal IOrderedEnumerable<Game> OrderTiles(IEnumerable<Game> games)
        {
            var positions = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int index = 0; index < TileOrder.Count; index++) positions[TileOrder[index]] = index;
            return games.OrderBy(game => positions.TryGetValue(game.Id, out int position) ? position : int.MaxValue)
                .ThenBy(game => game.Name, StringComparer.CurrentCultureIgnoreCase);
        }

        internal IEnumerable<Game> VisibleGames(IEnumerable<Game> games, IEnumerable<string> pinnedIds, bool? pinnedOverride = null, bool? recentOverride = null)
        {
            if (recentOverride ?? RecentlyPlayedOnly)
                return games.Where(game => game.LastPlayedTicks > 0).OrderByDescending(game => game.LastPlayedTicks)
                    .ThenBy(game => game.Name, StringComparer.CurrentCultureIgnoreCase);
            bool pinnedOnly = pinnedOverride ?? PinnedGamesOnly;
            if (!pinnedOnly && !SelectedGamesOnly) return games;
            var ids = new HashSet<string>(pinnedOnly ? pinnedIds : SelectedGameIds, StringComparer.Ordinal);
            return games.Where(game => ids.Contains(game.Id));
        }

        internal QuickLaunchAppearance Copy()
        {
            var copy = (QuickLaunchAppearance)MemberwiseClone();
            copy.SelectedGameIds = new List<string>(SelectedGameIds);
            copy.TileOrder = new List<string>(TileOrder);
            return copy;
        }
    }
}
