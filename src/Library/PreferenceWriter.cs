using System;
using System.Threading.Tasks;

namespace GameShelf
{
    internal sealed class PreferenceWriter
    {
        private readonly string path;
        private readonly Action<Exception> report;
        private readonly object gate = new object();
        private LibraryPreferences next, unsaved;
        private Task worker = Task.CompletedTask;
        private bool writing;

        internal PreferenceWriter(string path, Action<Exception> report)
        {
            this.path = path;
            this.report = report;
        }

        internal void Queue(LibraryPreferences prefs)
        {
            var snapshot = prefs.Copy();
            lock (gate)
            {
                next = snapshot;
                if (writing) return;
                writing = true;
                worker = Task.Run((Action)WritePending);
            }
        }

        private void WritePending()
        {
            while (true)
            {
                LibraryPreferences snapshot;
                lock (gate)
                {
                    snapshot = next;
                    next = null;
                    if (snapshot == null) { writing = false; return; }
                }
                try
                {
                    snapshot.Save(path);
                    lock (gate) unsaved = null;
                }
                catch (Exception error)
                {
                    lock (gate) unsaved = snapshot;
                    report(error);
                }
            }
        }

        internal void Flush()
        {
            while (true)
            {
                Task current;
                lock (gate)
                {
                    if (!writing)
                    {
                        // A flush is a durability boundary for backup, update and exit.
                        // A failed retry must remain pending and reach the caller.
                        if (unsaved != null) unsaved.Save(path);
                        unsaved = null;
                        return;
                    }
                    current = worker;
                }
                current.GetAwaiter().GetResult();
            }
        }
    }
}
