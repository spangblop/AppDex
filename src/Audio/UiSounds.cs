using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Media;

namespace GameShelf
{
    internal enum UiCue { Hover, Drop, Launch, Notice, Vanish, Laser, LaserClash, MorphoFlash }

    internal sealed class UiSounds : IDisposable
    {
        private const long MinimumGapMilliseconds = 110;
        private readonly HoverAudio hover = new HoverAudio();
        private HoverAudio clash;
        private HoverAudio Clash => clash ?? (clash = new HoverAudio("laserclash.wav", "laserclash-loop.wav"));
        private readonly Dictionary<UiCue, SoundPlayer> players = new Dictionary<UiCue, SoundPlayer>();
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private long lastPlayed = -MinimumGapMilliseconds;
        private SoundPlayer current;

        internal void Play(UiCue cue)
        {
            if (cue == UiCue.Hover)
            {
                hover.Play();
                return;
            }
            if (cue == UiCue.LaserClash)
            {
                Clash.Play();
                return;
            }
            if (cue != UiCue.Vanish && cue != UiCue.Laser && cue != UiCue.MorphoFlash &&
                clock.ElapsedMilliseconds - lastPlayed < MinimumGapMilliseconds) return;

            try
            {
                var player = GetPlayer(cue);
                if (player == null) return;
                player.Play();
                current = player;
                lastPlayed = clock.ElapsedMilliseconds;
            }
            catch (Exception error) when (error is IOException || error is InvalidDataException || error is InvalidOperationException || error is TimeoutException)
            {
                // Audio feedback is optional when the playback service is unavailable.
            }
        }

        private SoundPlayer GetPlayer(UiCue cue)
        {
            if (players.TryGetValue(cue, out SoundPlayer player)) return player;
            string name = cue.ToString().ToLowerInvariant() + ".wav";
            Stream stream = OpenEffect(name);
            if (stream == null) return null;
            player = new SoundPlayer(stream);
            players.Add(cue, player);
            return player;
        }

        private static Stream OpenEffect(string name)
        {
            using (var source = typeof(UiSounds).Assembly.GetManifestResourceStream("AppDex.Sounds.Effects.zip"))
            {
                if (source == null) return null;
                using (var archive = new ZipArchive(source, ZipArchiveMode.Read))
                {
                    var entry = archive.GetEntry(name);
                    if (entry == null) return null;
                    using (var reader = new BinaryReader(entry.Open()))
                        return new MemoryStream(reader.ReadBytes(checked((int)entry.Length)), writable: false);
                }
            }
        }

        internal void Prepare(UiCue cue)
        {
            if (cue == UiCue.LaserClash) { Clash.Prepare(); return; }
            try { GetPlayer(cue)?.Load(); }
            catch (Exception error) when (error is IOException || error is InvalidDataException || error is InvalidOperationException || error is TimeoutException) { }
        }

        internal void Stop(UiCue cue)
        {
            if (cue == UiCue.LaserClash) { clash?.Stop(); return; }
            if (!players.TryGetValue(cue, out var player) || !ReferenceEquals(current, player)) return;
            player.Stop();
            current = null;
            lastPlayed = -MinimumGapMilliseconds;
        }

        internal void Stop()
        {
            current?.Stop();
            current = null;
            lastPlayed = -MinimumGapMilliseconds;
            hover.Stop();
            clash?.Stop();
        }

        public void Dispose()
        {
            Stop();
            hover.Dispose();
            clash?.Dispose();
            foreach (var player in players.Values)
            {
                player.Stream.Dispose();
                player.Dispose();
            }
            players.Clear();
        }
    }
}
