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
        public bool Dirty { get; private set; }

        internal void ResumeSampling(long sample)
        {
            if (sample > 0 && sample <= GameProcesses.AwakeTicks()) previousSample = sample;
        }

        internal long ObserveLibrary(IEnumerable<Game> games, int session, out bool changed)
        {
            var library = games.ToArray();
            var byId = library.ToDictionary(game => game.Id);
            var custom = library.SelectMany(game => GameProcesses.TrackingPaths(game)
                .Select(path => new { Path = path, Game = game }))
                .GroupBy(entry => entry.Path, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.OrderByDescending(entry => entry.Game.Settings.TrackingExecutable != null)
                    .First().Game.Id, StringComparer.OrdinalIgnoreCase);
            var sample = GameProcesses.Read(session, custom).Where(process => byId.TryGetValue(process.GameId, out var game) &&
                    GameProcesses.MatchesTrackingOverride(game, process) &&
                    (string.IsNullOrEmpty(process.Executable) || !custom.TryGetValue(process.Executable, out var owner) ||
                        owner == process.GameId || byId[owner].Settings.TrackingExecutable == null))
                .Concat(SteamLibrary.Running(library.Where(game => game.Settings.TrackingExecutable == null), session)).ToArray();
            foreach (var running in sample)
            {
                var game = byId[running.GameId];
                running.Profile = game.RequestedSessionProfile ??
                    game.Settings.LaunchProfiles.FirstOrDefault(profile => !string.IsNullOrEmpty(profile.Executable) &&
                        string.Equals(profile.Executable, running.Executable, StringComparison.OrdinalIgnoreCase))?.Name;
            }
            long now = GameProcesses.AwakeTicks();
            changed = Observe(sample, now, DateTime.UtcNow.Ticks);
            foreach (var running in sample) byId[running.GameId].ClearExpectedSession();
            return now;
        }

        // Keep process identities in the checkpoint so reopening AppDex during a session cannot add a launch.
        public bool Observe(RunningGame[] sample, long awakeTicks, long utcTicks)
        {
            var groups = sample.ToLookup(p => p.GameId);
            long delta = previousSample.HasValue ? Math.Max(0, awakeTicks - previousSample.Value) : 0;
            previousSample = awakeTicks;
            bool transition = false;
            foreach (string id in Games.Keys.Union(groups.Select(group => group.Key)).ToArray())
            {
                GameActivity game;
                if (!Games.TryGetValue(id, out game)) Games[id] = game = new GameActivity();
                var observed = groups[id].ToArray();
                string[] instances = observed.Select(p => p.Instance).Distinct().OrderBy(key => key).ToArray();
                bool previouslyActive = game.Active.Length != 0;
                bool newSession = instances.Length > 0 && !instances.Intersect(game.Active).Any();
                long played = previouslyActive ? delta : 0;
                if (!previouslyActive && observed.Length > 0 && observed.All(p => p.StartedUtcTicks > 0))
                    played = Math.Min(delta, Math.Max(0, utcTicks - observed.Min(p => p.StartedUtcTicks)));
                game.PlayTicks += played;
                if (game.Current != null && previouslyActive) game.Current.Duration += played;
                if (game.Current != null && (newSession || instances.Length == 0))
                {
                    game.Current.End = Math.Max(utcTicks, game.Current.Start);
                    if (game.Sessions == null) game.Sessions = new List<PlaySession>();
                    game.Sessions.Add(game.Current);
                    game.Current = null;
                }
                if (newSession || instances.Length > 0 && game.Current == null)
                {
                    if (newSession) game.Launches++;
                    long started = observed.Where(p => p.StartedUtcTicks > 0).Select(p => p.StartedUtcTicks)
                        .DefaultIfEmpty(utcTicks).Min();
                    game.LastPlayed = Math.Min(started, utcTicks);
                    game.Current = new PlaySession { Start = game.LastPlayed, Duration = previouslyActive ? 0 : played,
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
