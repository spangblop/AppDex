using System;
using System.IO.MemoryMappedFiles;
using System.Threading;

namespace GameShelf
{
    internal enum PollSource
    {
        ReleaseSignal, ReleaseMetadata, SteamLibrary, EpicLibrary, Playtime, Controller, LaunchTimeout, MemoryDisplay,
        TrayPlaytime, TraySteamLibrary, TrayEpicLibrary, TrayWindowStatus, TrayReleaseSignal, TrayReleaseMetadata, Count
    }

    internal static class PollingDiagnostics
    {
        private const int TrayStart = (int)PollSource.TrayPlaytime;
        private const int SampleSize = 2 * sizeof(long);
        internal const int TrayBytes = ((int)PollSource.Count - TrayStart) * SampleSize;
        private static readonly long[] lastPoll = new long[TrayStart];
        private static readonly long[] pollCount = new long[TrayStart];

        internal static void Record(PollSource source, MemoryMappedViewAccessor tray = null)
        {
            int index = (int)source;
            if (index < TrayStart)
            {
                Interlocked.Exchange(ref lastPoll[index], DateTime.UtcNow.Ticks);
                Interlocked.Increment(ref pollCount[index]);
            }
            else if (tray != null)
            {
                int offset = ReducedMemoryTray.TrayPollsOffset + (index - TrayStart) * SampleSize;
                tray.Write(offset, DateTime.UtcNow.Ticks);
                tray.Write(offset + sizeof(long), tray.ReadInt64(offset + sizeof(long)) + 1);
            }
        }

        internal static (long Ticks, long Count) Read(PollSource source, MemoryMappedViewAccessor tray)
        {
            int index = (int)source;
            if (index < TrayStart) return (Interlocked.Read(ref lastPoll[index]), Interlocked.Read(ref pollCount[index]));
            if (tray == null) return (0, 0);
            int offset = ReducedMemoryTray.TrayPollsOffset + (index - TrayStart) * SampleSize;
            return (tray.ReadInt64(offset), tray.ReadInt64(offset + sizeof(long)));
        }
    }
}
