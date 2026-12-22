using System;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace GameShelf
{
    public partial class LibraryWindow
    {
        private static readonly TimeSpan FreddyScareDuration = TimeSpan.FromMilliseconds(500);
        private bool freddyScarePlaying;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

        private void TriggerFreddyScare(object sender, RoutedEventArgs e)
        {
            if (freddyScarePlaying || !(sender is Button tile) || !(tile.DataContext is Game game) || game.Id != preferences.FreddyScareTarget) return;
            e.Handled = true;
            tile.IsEnabled = false;
            freddyScarePlaying = true;
            ShowFreddyScare(game.Id);
        }

        private void SaveFreddyScareState()
        {
            QueuePreferences();
            try { preferenceWriter.Flush(); }
            catch (Exception error) { AnnounceError("Couldn't save Easter egg settings. " + error.Message); }
        }

        private void ShowFreddyScare(string targetId)
        {
            var image = new Image { Source = new BitmapImage(new Uri("pack://application:,,,/AppDex;component/Assets/EasterEgg2Scare.jpg")),
                Stretch = Stretch.Fill };
            var monitor = Forms.Screen.FromHandle(new WindowInteropHelper(this).Handle).Bounds;
            var transform = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
            Point location = transform.Transform(new Point(monitor.Left, monitor.Top));
            var size = transform.Transform(new Vector(monitor.Width, monitor.Height));
            var scare = new Window { Owner = this, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = location.X, Top = location.Y,
                Width = size.X, Height = size.Y, Topmost = true, ShowInTaskbar = false,
                ShowActivated = false, Background = Brushes.Black, Content = image };

            SoundPlayer sound = null;
            Stream clip = typeof(LibraryWindow).Assembly.GetManifestResourceStream("AppDex.Sounds.freddy-scare.wav");
            if (clip != null)
            {
                try { sound = new SoundPlayer(clip); sound.Load(); }
                catch (Exception error) when (error is IOException || error is InvalidOperationException || error is TimeoutException)
                { sound?.Dispose(); sound = null; clip.Dispose(); clip = null; }
            }

            void CoverMonitor()
            {
                // Use physical monitor bounds, including the taskbar, on the display where the user clicked.
                SetWindowPos(new WindowInteropHelper(scare).Handle, new IntPtr(-1), monitor.Left, monitor.Top,
                    monitor.Width, monitor.Height, 0x0010);
            }

            var duration = new DispatcherTimer(DispatcherPriority.Send) { Interval = FreddyScareDuration };
            bool completed = false;
            duration.Tick += delegate { duration.Stop(); completed = true; scare.Close(); };
            // Avoid leaving a topmost overlay open if Windows cannot render its first frame.
            var fallback = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromSeconds(1) };
            fallback.Tick += delegate { fallback.Stop(); scare.Close(); };
            scare.SourceInitialized += delegate { CoverMonitor(); };
            scare.ContentRendered += delegate
            {
                if (duration.IsEnabled) return;
                fallback.Stop();
                CoverMonitor();
                duration.Start();
                try { sound?.Play(); }
                catch (Exception error) when (error is IOException || error is InvalidOperationException || error is TimeoutException) { }
            };
            scare.Closed += delegate
            {
                duration.Stop();
                fallback.Stop();
                sound?.Stop();
                sound?.Dispose();
                clip?.Dispose();
                image.Source = null;
                freddyScarePlaying = false;
                if (completed)
                {
                    FreddyEasterEgg.Complete(preferences, targetId);
                    SaveFreddyScareState();
                }
                if (!libraryClosed) RenderLibrary();
            };
            try
            {
                fallback.Start();
                scare.Show();
            }
            catch (InvalidOperationException error)
            {
                fallback.Stop();
                duration.Stop();
                sound?.Dispose();
                clip?.Dispose();
                freddyScarePlaying = false;
                RenderLibrary();
                AnnounceError("Couldn't show the Easter egg. " + error.Message);
            }
        }
    }
}
