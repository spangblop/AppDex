using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace GameShelf
{
    // Explorer exposes a drag image for a file drag. Checking this window is
    // sufficient to notice the drag before it reaches AppDex's drop target.
    internal static class DesktopShortcutDrag
    {
        private const int DesktopWindowType = 8;
        private const int NeedDispatch = 1;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string title);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr window, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr window, StringBuilder name, int length);

        internal static IntPtr VisibleImage()
        {
            IntPtr window = IntPtr.Zero;
            while ((window = FindWindowEx(IntPtr.Zero, window, "SysDragImage", null)) != IntPtr.Zero)
                if (IsWindowVisible(window)) return window;
            return IntPtr.Zero;
        }

        internal static bool IsDesktopForeground()
        {
            IntPtr window = GetAncestor(GetForegroundWindow(), 2); // GA_ROOT
            var name = new StringBuilder(64);
            if (GetClassName(window, name, name.Capacity) == 0) return false;
            return name.ToString() == "Progman" || name.ToString() == "WorkerW";
        }

        internal static bool HasSupportedSelection()
        {
            object shell = null, windows = null, desktop = null, view = null, selection = null;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true));
                windows = ((dynamic)shell).Windows();
                object location = Type.Missing, root = Type.Missing;
                int handle;
                desktop = ((dynamic)windows).FindWindowSW(ref location, ref root, DesktopWindowType,
                    out handle, NeedDispatch);
                if (desktop == null) return false;
                view = ((dynamic)desktop).Document;
                selection = ((dynamic)view).SelectedItems();
                int count = ((dynamic)selection).Count;
                for (int i = 0; i < count; i++)
                {
                    object item = null;
                    try
                    {
                        item = ((dynamic)selection).Item(i);
                        string path = ((dynamic)item).Path;
                        if (DesktopShortcut.Supports(path) && File.Exists(path)) return true;
                    }
                    finally { Release(item); }
                }
            }
            catch (Exception error) when (error is COMException || error is UnauthorizedAccessException ||
                error is ArgumentException || error is InvalidCastException ||
                error is Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
            finally
            {
                Release(selection);
                Release(view);
                Release(desktop);
                Release(windows);
                Release(shell);
            }
            return false;
        }

        private static void Release(object value)
        {
            if (value != null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
        }
    }
}
