using System;
using System.Globalization;
using System.Resources;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace GameShelf
{
    internal static class AppError
    {
        // Use these presenters whenever a new user-facing error is added.
        private const string ArtworkPath = "Assets/ModProviders/Thunderstore-setup-error.png";
        private static readonly Lazy<ImageSource> artwork = new Lazy<ImageSource>(() =>
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri("pack://application:,,,/AppDex;component/" + ArtworkPath);
            image.DecodePixelWidth = 256;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            image.Freeze();
            return image;
        });

        internal static ImageSource Artwork => artwork.Value;

        internal static Image Image(double size) => new Image { Source = Artwork, Width = size, Height = size,
            Stretch = Stretch.Uniform, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center };

        // Assigning a normal status to Text later replaces the error inline and its artwork.
        internal static void Write(TextBlock target, string message)
        {
            var icon = Image(23);
            icon.Margin = new Thickness(0, 0, 6, 0);
            target.Inlines.Clear();
            target.Inlines.Add(new InlineUIContainer(icon) { BaselineAlignment = BaselineAlignment.Center });
            target.Inlines.Add(new Run(message ?? ""));
        }

        internal static TextBlock Message(string message)
        {
            var text = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 420 };
            Write(text, message);
            return text;
        }

        internal static void ShowDialog(string message, string title)
        {
            var image = Image(80);
            image.Margin = new Thickness(0, 0, 14, 0);
            DockPanel.SetDock(image, Dock.Left);
            var text = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            var body = new DockPanel { Children = { image, text } };
            var close = new Button { Content = "OK", IsCancel = true, IsDefault = true, MinWidth = 75,
                HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            var window = new Window { Title = title, Width = 440, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Content = new StackPanel { Margin = new Thickness(20), Children = { body, close } } };
            close.Click += delegate { window.Close(); };
            window.ShowDialog();
        }

        private static Forms.Form trayNotice;

        private static Drawing.Bitmap DrawingArtwork(int size)
        {
            var resources = new ResourceManager("AppDex.g", typeof(AppError).Assembly);
            try
            {
                using (var stream = resources.GetStream(ArtworkPath.ToLowerInvariant(), CultureInfo.InvariantCulture))
                using (var original = Drawing.Image.FromStream(stream))
                    return new Drawing.Bitmap(original, size, size);
            }
            finally { resources.ReleaseAllResources(); }
        }

        // The WPF dispatcher may already be shutting down during the application's Exit event.
        internal static void ShowExitDialog(string message, string title)
        {
            using (var image = DrawingArtwork(80))
            using (var dialog = new Forms.Form { Text = title, AutoSize = true, AutoSizeMode = Forms.AutoSizeMode.GrowAndShrink,
                FormBorderStyle = Forms.FormBorderStyle.FixedDialog, StartPosition = Forms.FormStartPosition.CenterScreen,
                MinimizeBox = false, MaximizeBox = false, Padding = new Forms.Padding(16) })
            {
                var layout = new Forms.TableLayoutPanel { AutoSize = true, AutoSizeMode = Forms.AutoSizeMode.GrowAndShrink,
                    ColumnCount = 2, RowCount = 2, Dock = Forms.DockStyle.Fill };
                layout.Controls.Add(new Forms.PictureBox { Image = image, SizeMode = Forms.PictureBoxSizeMode.Zoom,
                    Width = 80, Height = 80, Margin = new Forms.Padding(0, 0, 14, 0) }, 0, 0);
                layout.Controls.Add(new Forms.Label { Text = message, AutoSize = true, MaximumSize = new Drawing.Size(320, 0),
                    Anchor = Forms.AnchorStyles.Left }, 1, 0);
                var ok = new Forms.Button { Text = "OK", DialogResult = Forms.DialogResult.OK, AutoSize = true,
                    Anchor = Forms.AnchorStyles.Right, Margin = new Forms.Padding(0, 12, 0, 0) };
                layout.Controls.Add(ok, 1, 1);
                dialog.AcceptButton = dialog.CancelButton = ok;
                dialog.Controls.Add(layout);
                dialog.ShowDialog();
            }
        }

        // Forms keeps error notices available even when the reduced-memory WPF window has exited.
        internal static void ShowTray(string message, Forms.NotifyIcon fallback)
        {
            try
            {
                trayNotice?.Close();
                var picture = DrawingArtwork(46);

                var notice = new TrayErrorNotice { AutoSize = true, AutoSizeMode = Forms.AutoSizeMode.GrowAndShrink,
                    FormBorderStyle = Forms.FormBorderStyle.None, ShowInTaskbar = false, TopMost = true,
                    StartPosition = Forms.FormStartPosition.Manual, BackColor = Drawing.Color.FromArgb(28, 36, 32),
                    Padding = new Forms.Padding(12), ForeColor = Drawing.Color.WhiteSmoke };
                var icon = new Forms.PictureBox { Image = picture, Width = 46, Height = 46, SizeMode = Forms.PictureBoxSizeMode.Zoom,
                    Margin = new Forms.Padding(0, 0, 10, 0) };
                var label = new Forms.Label { Text = message, AutoSize = true, MaximumSize = new Drawing.Size(320, 180),
                    ForeColor = notice.ForeColor, Margin = new Forms.Padding(0), Anchor = Forms.AnchorStyles.Left };
                var row = new Forms.TableLayoutPanel { AutoSize = true, AutoSizeMode = Forms.AutoSizeMode.GrowAndShrink,
                    ColumnCount = 2, RowCount = 1, Dock = Forms.DockStyle.Fill };
                row.Controls.Add(icon, 0, 0);
                row.Controls.Add(label, 1, 0);
                notice.Controls.Add(row);
                var timer = new Forms.Timer { Interval = 6500 };
                timer.Tick += delegate { notice.Close(); };
                notice.FormClosed += delegate
                {
                    timer.Dispose();
                    picture.Dispose();
                    if (ReferenceEquals(trayNotice, notice)) trayNotice = null;
                };
                notice.Click += delegate { notice.Close(); };
                label.Click += delegate { notice.Close(); };
                icon.Click += delegate { notice.Close(); };
                var area = Forms.Screen.FromPoint(Forms.Cursor.Position).WorkingArea;
                notice.Location = new Drawing.Point(area.Right - notice.PreferredSize.Width - 16, area.Bottom - notice.PreferredSize.Height - 16);
                trayNotice = notice;
                notice.Show();
                timer.Start();
            }
            catch (Exception)
            {
                fallback.ShowBalloonTip(4500, AppBuild.Name, message, Forms.ToolTipIcon.Warning);
            }
        }

        private sealed class TrayErrorNotice : Forms.Form
        {
            protected override bool ShowWithoutActivation => true;
        }
    }
}
