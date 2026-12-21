using System;
using System.Collections.Generic;
using System.Linq;

namespace GameShelf
{
    internal static class FreddyEasterEgg
    {
        private static readonly Random ChanceRandom = new Random();

        internal static bool IsFreddyGame(Game game)
        {
            if (game.IsWebsite) return false;
            string[] words = GameSearch.Tokens(game.Name);
            if (words.Contains("FREDDY") || words.Contains("FREDDYS")) return true;
            if (words.Any(word => word == "FNAF" || word.StartsWith("FNAF", StringComparison.Ordinal) &&
                word.Length > 4 && word.Substring(4).All(char.IsDigit))) return true;
            string name = string.Join(" ", words);
            return name.Contains("ULTIMATE CUSTOM NIGHT");
        }

        internal static bool TryArm(LibraryPreferences preferences, ActivityBook activity, IEnumerable<Game> games, string[] launches, Random random = null)
        {
            if (launches.Length == 0 || preferences.LoadError != null || preferences.FreddyScareTarget != null ||
                preferences.DisableFreddyScare && !preferences.FreddyScarePrimed)
                return false;

            var library = games.ToArray();
            foreach (var game in library.Where(game => launches.Contains(game.Id) && IsFreddyGame(game)))
            {
                if (!preferences.FreddyScarePrimed && (random ?? ChanceRandom).Next(100) != 0) continue;
                var target = MostPlayed(library, activity);
                if (target == null) return false;
                preferences.FreddyScarePrimed = false;
                preferences.FreddyScareTarget = target.Id;
                return true;
            }
            return false;
        }

        internal static void Complete(LibraryPreferences preferences, string targetId)
        {
            if (preferences.FreddyScareTarget == targetId) preferences.FreddyScareTarget = null;
            preferences.FreddyScareSeen = true;
        }

        internal static Game MostPlayed(IEnumerable<Game> games, ActivityBook activity)
        {
            return games.Where(game => !game.IsWebsite)
                .OrderByDescending(game => activity != null && activity.Games.TryGetValue(game.Id, out GameActivity stats) ? stats.PlayTicks : game.PlayTicks)
                .ThenByDescending(game => activity != null && activity.Games.TryGetValue(game.Id, out GameActivity stats) ? stats.Launches : game.Launches)
                .ThenBy(game => game.Name, StringComparer.CurrentCultureIgnoreCase).FirstOrDefault();
        }
    }
}
