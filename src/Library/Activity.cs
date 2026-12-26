using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace GameShelf
{
    internal sealed class RunningGame
    {
        public int ProcessId;
        public string GameId;
        public string Instance;
        public long StartedUtcTicks;
        public string Executable;
        public string Profile;
        public bool? HasGameWindow;
    }

    [DataContract]
    internal sealed class PlaySession
    {
        [DataMember] public long Start;
        [DataMember] public long End;
        [DataMember] public long Duration;
        [DataMember] public string Profile;
    }

    [DataContract]
    internal sealed class GameActivity
    {
        [DataMember] public long Launches;
        [DataMember] public long PlayTicks;
        [DataMember] public string[] Active = new string[0];
        [DataMember(EmitDefaultValue = false)] public long LastPlayed;
        [DataMember(EmitDefaultValue = false)] public PlaySession Current;
        [DataMember(EmitDefaultValue = false)] public List<PlaySession> Sessions;
    }

    [DataContract]
    internal sealed class ActivityBook
    {
        [DataMember] public Dictionary<string, GameActivity> Games = new Dictionary<string, GameActivity>();
        private long? previousSample;
        private List<string> newLaunches;
        public bool Dirty { get; private set; }

        internal string[] TakeNewLaunches()
        {
            var result = newLaunches?.ToArray() ?? Array.Empty<string>();
            newLaunches = null;
            return result;
        }

        internal void ResumeSampling(long sample)
        {
            if (sample > 0 && sample <= GameProcesses.AwakeTicks()) previousSample = sample;
        }

        // Only the single background poller reuses this snapshot. Foreground checks and
        // shutdown always get a separate scan, even when a poll is still in flight.
        private ProcessScan backgroundScan;
        internal ProcessScan PreparePoll(IEnumerable<Game> games)
        {
            if (backgroundScan == null || !backgroundScan.IsCurrent(games) || backgroundScan.Expired)
                backgroundScan = new ProcessScan(games);
            return backgroundScan;
        }

        // Capture bindings on the UI thread. Only the OS queries run on a worker.
        internal sealed class ProcessScan
        {
            internal readonly Game[] Library;
            internal readonly Dictionary<string, Game> ById;
            private readonly GameSettings[] settings;
            private readonly Dictionary<string, string> custom;
            private readonly Dictionary<string, string> steam;
            private readonly MinecraftProcesses.Target[] minecraft;
            private readonly Dictionary<string, bool> names;
            private readonly int capturedAt = Environment.TickCount;
            // Periodically re-resolve paths that can change on disk without a catalog edit.
            internal bool Expired => unchecked((uint)(Environment.TickCount - capturedAt)) >= 30000;
            private RunningGame[] processes;
            private List<RunningGame> steamGames;

            internal ProcessScan(IEnumerable<Game> games)
            {
                Library = games.ToArray();
                settings = new GameSettings[Library.Length];
                ById = new Dictionary<string, Game>(Library.Length);
                minecraft = MinecraftProcesses.Capture(Library);
                custom = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                steam = new Dictionary<string, string>();
                for (int i = 0; i < Library.Length; i++)
                {
                    var game = Library[i];
                    var config = settings[i] = game.Settings;
                    ById.Add(game.Id, game);
                    if (config.SteamAppId != 0 && config.TrackingExecutable == null)
                        steam.Add(config.SteamAppId.ToString(System.Globalization.CultureInfo.InvariantCulture), game.Id);
                    if (config.Executable == null && config.TrackingExecutable == null && config.Profiles == null) continue;
                    // The first explicit tracking override wins, otherwise keep the first game for the path.
                    foreach (string path in GameProcesses.TrackingPaths(game))
                        if (!custom.TryGetValue(path, out string owner) ||
                            config.TrackingExecutable != null && ById[owner].Settings.TrackingExecutable == null)
                            custom[path] = game.Id;
                }
                names = GameProcesses.ProcessNames(custom, minecraft.Length != 0, steam.Count != 0, ById);
            }

            internal void Read(int session)
            {
                if (Library.Length == 0) return;
                processes = GameProcesses.Read(session, custom, minecraft, steam.Count != 0, out string steamClient, names);
                steamGames = SteamLibrary.Running(steam, steamClient);
            }

            internal bool IsCurrent(IEnumerable<Game> games)
            {
                int i = 0;
                foreach (var game in games)
                {
                    if (i >= Library.Length || Library[i] != game || settings[i] != game.Settings) return false;
                    i++;
                }
                return i == Library.Length;
            }

            internal RunningGame[] Matches() =>
                Library.Length == 0 || processes.Length == 0 && steamGames.Count == 0 ? Array.Empty<RunningGame>() :
                processes.Where(process => ById.TryGetValue(process.GameId, out var game) &&
                    GameProcesses.MatchesTrackingOverride(game, process) &&
                    (string.IsNullOrEmpty(process.Executable) || !custom.TryGetValue(process.Executable, out var owner) ||
                        owner == process.GameId || ById[owner].Settings.TrackingExecutable == null))
                    .Concat(steamGames).ToArray();
        }

        internal long ObserveLibrary(IEnumerable<Game> games, int session, out bool changed, ProcessScan scan = null)
        {
            if (scan == null)
            {
                scan = new ProcessScan(games);
                scan.Read(session);
            }
            var byId = scan.ById;
            var sample = WithReadyMinecraftWindows(scan.Library, scan.Matches());
            foreach (var running in sample)
            {
                var game = byId[running.GameId];
                running.Profile = game.RequestedSessionProfile ?? running.Profile ??
                    game.Settings.LaunchProfiles.FirstOrDefault(profile => !string.IsNullOrEmpty(profile.Executable) &&
                        string.Equals(profile.Executable, running.Executable, StringComparison.OrdinalIgnoreCase))?.Name;
            }
            long now = GameProcesses.AwakeTicks();
            changed = Observe(sample, now, DateTime.UtcNow.Ticks);
            foreach (var running in sample) byId[running.GameId].ClearExpectedSession();
            return now;
        }

        internal RunningGame[] WithReadyMinecraftWindows(Game[] library, RunningGame[] detected)
        {
            if (!Array.Exists(detected, process => process.HasGameWindow == false))
            {
                foreach (var game in library) game.SetManagedRuntimeLoading(false);
                return detected;
            }
            var starting = new HashSet<string>();
            var managed = new HashSet<string>(library.Where(game => game.HasManagedMinecraftProfiles).Select(game => game.Id));
            var ready = detected.Where(process =>
            {
                if (!managed.Contains(process.GameId) || process.HasGameWindow != false) return true;
                // Do not stop tracking an established game if its window is temporarily hidden.
                if (Games.TryGetValue(process.GameId, out var activity) && activity.Active.Contains(process.Instance)) return true;
                starting.Add(process.GameId);
                return false;
            }).ToArray();
            var active = new HashSet<string>(ready.Select(process => process.GameId));
            foreach (var game in library)
                game.SetManagedRuntimeLoading(game.Launching && starting.Contains(game.Id) && !active.Contains(game.Id));
            return ready;
        }

        // Keep process identities in the checkpoint so reopening AppDex during a session cannot add a launch.
        public bool Observe(RunningGame[] sample, long awakeTicks, long utcTicks)
        {
            newLaunches = null;
            long delta = previousSample.HasValue ? Math.Max(0, awakeTicks - previousSample.Value) : 0;
            previousSample = awakeTicks;
            if (sample.Length == 0 && !Games.Values.Any(game => game.Active.Length != 0 || game.Current != null))
                return false;
            var groups = sample.ToLookup(p => p.GameId);
            bool transition = false;
            foreach (var group in groups)
                if (!Games.ContainsKey(group.Key)) Games.Add(group.Key, new GameActivity());
            foreach (var entry in Games)
            {
                string id = entry.Key;
                var game = entry.Value;
                if (game.Active.Length == 0 && game.Current == null && !groups.Contains(id)) continue;
                var observed = groups[id].ToArray();
                string[] instances = observed.Select(p => p.Instance).Distinct().OrderBy(key => key).ToArray();
                bool previouslyActive = game.Active.Length != 0;
                bool newSession = instances.Length > 0 && !instances.Intersect(game.Active).Any();
                long started = newSession ? observed.Where(p => p.StartedUtcTicks > 0)
                    .Select(p => p.StartedUtcTicks).DefaultIfEmpty(utcTicks).Min() : utcTicks;
                // If a game restarts between polls, assign the time after its new start
                // to the new session, without counting the same interval twice.
                long newTime = newSession && observed.All(p => p.StartedUtcTicks > 0)
                    ? Math.Min(delta, Math.Max(0, utcTicks - started)) : 0;
                long previousTime = previouslyActive ? delta - newTime : 0;
                long played = previousTime + newTime;
                game.PlayTicks += played;
                if (game.Current != null && previouslyActive) game.Current.Duration += previousTime;
                if (game.Current != null && (newSession || instances.Length == 0))
                {
                    game.Current.End = Math.Max(utcTicks - newTime, game.Current.Start);
                    if (game.Sessions == null) game.Sessions = new List<PlaySession>();
                    game.Sessions.Add(game.Current);
                    game.Current = null;
                }
                if (newSession || instances.Length > 0 && game.Current == null)
                {
                    if (newSession)
                    {
                        game.Launches++;
                        if (newLaunches == null) newLaunches = new List<string>();
                        newLaunches.Add(id);
                    }
                    game.LastPlayed = newSession ? Math.Min(started, utcTicks) : Math.Max(1, utcTicks - played);
                    game.Current = new PlaySession { Start = game.LastPlayed, Duration = newSession ? newTime : previousTime,
                        Profile = observed.Select(p => p.Profile).FirstOrDefault(profile => profile != null) ?? "Default" };
                    Dirty = true;
                }
                transition |= !instances.SequenceEqual(game.Active);
                game.Active = instances;
                Dirty |= played > 0;
            }
            Dirty |= transition;
            return transition;
        }

        private static DataContractJsonSerializer Serializer()
        {
            return new DataContractJsonSerializer(typeof(ActivityBook),
                new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true });
        }

        public static ActivityBook Load(string file)
        {
            try
            {
                using (var input = File.OpenRead(file))
                {
                    var book = (ActivityBook)Serializer().ReadObject(input);
                    if (book == null || book.Games == null || book.Games.Values.Any(g =>
                        g == null || g.Launches < 0 || g.PlayTicks < 0 || g.Active == null ||
                        g.LastPlayed < 0 || g.LastPlayed > DateTime.MaxValue.Ticks ||
                        g.Current != null && !ValidSession(g.Current, active: true) ||
                        g.Sessions?.Any(session => !ValidSession(session, active: false)) == true))
                        throw new InvalidDataException("The activity file contains invalid statistics.");
                    return book;
                }
            }
            catch (FileNotFoundException) { return new ActivityBook(); }
            catch (DirectoryNotFoundException) { return new ActivityBook(); }
        }

        private static bool ValidSession(PlaySession session, bool active) => session != null &&
            session.Start > 0 && session.Start <= DateTime.MaxValue.Ticks && session.Duration >= 0 &&
            session.Duration <= DateTime.MaxValue.Ticks &&
            (active ? session.End == 0 : session.End >= session.Start && session.End <= DateTime.MaxValue.Ticks);

        public void Save(string file)
        {
            if (!Dirty) return;
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string temp = file + ".tmp";
            using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                Serializer().WriteObject(output, this);
                output.Flush(true);
            }
            if (File.Exists(file)) File.Replace(temp, file, null);
            else File.Move(temp, file);
            Dirty = false;
        }

        internal void ResetGame(string id, string file)
        {
            if (!Games.TryGetValue(id, out GameActivity previous) ||
                (previous.Launches == 0 && previous.PlayTicks == 0)) return;
            // Keep the running process identities so the existing session does not count as a new launch.
            Games[id] = new GameActivity { Active = previous.Active };
            bool wasDirty = Dirty;
            Dirty = true;
            try { Save(file); }
            catch
            {
                Games[id] = previous;
                Dirty = wasDirty;
                throw;
            }
        }

        internal void RecordWebsiteOpen(string id)
        {
            if (!Games.TryGetValue(id, out GameActivity activity)) Games[id] = activity = new GameActivity();
            activity.Launches++;
            activity.LastPlayed = DateTime.UtcNow.Ticks;
            Dirty = true;
        }

        internal void AdjustSession(string gameId, PlaySession session, int minutes, string file)
        {
            if (!Games.TryGetValue(gameId, out GameActivity game) || game.Sessions?.Contains(session) != true)
                throw new InvalidOperationException("Only completed play sessions can be edited.");
            if (minutes < 0 || minutes > 43200) throw new ArgumentException("Enter a duration from 0 to 43200 minutes.");
            long updated = TimeSpan.FromMinutes(minutes).Ticks;
            if (updated == session.Duration) return;
            long previousTotal = game.PlayTicks;
            long previousDuration = session.Duration;
            bool wasDirty = Dirty;
            game.PlayTicks = checked(previousTotal - previousDuration + updated);
            session.Duration = updated;
            Dirty = true;
            try { Save(file); }
            catch
            {
                game.PlayTicks = previousTotal;
                session.Duration = previousDuration;
                Dirty = wasDirty;
                throw;
            }
        }
    }
}
