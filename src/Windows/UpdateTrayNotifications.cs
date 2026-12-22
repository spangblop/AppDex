using System;
using System.Drawing;
using System.IO.MemoryMappedFiles;
using Forms = System.Windows.Forms;

namespace GameShelf
{
    internal sealed class UpdateTrayNotifications
    {
        internal const int SharedBytes = sizeof(long) + 3 * sizeof(int);
        private readonly Forms.NotifyIcon tray;
        private readonly MemoryMappedViewAccessor shared;
        private readonly Action openLibrary;
        private Forms.Form notice;
        private Version notifiedVersion = new Version(0, 0, 0);
        private long testDue;
        private bool enabled = true;

        internal UpdateTrayNotifications(Forms.NotifyIcon tray, Action openLibrary, MemoryMappedViewAccessor shared = null)
        {
            this.tray = tray;
            this.openLibrary = openLibrary;
            this.shared = shared;
        }

        private int Offset => ReducedMemoryTray.UpdateNotificationOffset;
        internal bool IsShowing => notice?.Visible == true;

        internal void SetEnabled(bool value)
        {
            enabled = value;
            if (!enabled) Close();
        }

        internal void Notify(AppUpdate update)
        {
            if (!enabled || update == null) return;
            Version version = update.Version;
            var last = shared == null ? notifiedVersion : new Version(shared.ReadInt32(Offset + sizeof(long)),
                shared.ReadInt32(Offset + sizeof(long) + sizeof(int)), shared.ReadInt32(Offset + sizeof(long) + 2 * sizeof(int)));
            if (version <= last) return;
            Show("Update available", AppBuild.Name + " " + version.ToString(3) + " is ready to install.");
            notifiedVersion = version;
            if (shared != null)
            {
                shared.Write(Offset + sizeof(long), version.Major);
                shared.Write(Offset + sizeof(long) + sizeof(int), version.Minor);
                shared.Write(Offset + sizeof(long) + 2 * sizeof(int), version.Build);
            }
        }

        internal void ScheduleTest(bool enabled)
        {
            testDue = enabled ? DateTime.UtcNow.AddSeconds(10).Ticks : 0;
            if (shared != null) shared.Write(Offset, testDue);
        }

        internal void Tick()
        {
            long due = shared == null ? testDue : shared.ReadInt64(Offset);
            if (due == 0 || DateTime.UtcNow.Ticks < due) return;
            ScheduleTest(false);
            Show("Update available (test)", "This is a test update notification.");
        }

        internal void Close() => notice?.Close();

        private void Show(string title, string message)
        {
            Close();
            // Use the same lightweight, non-activating desktop presentation as tray errors.
            // Windows can silently suppress legacy notification-area balloon tips.
            var popup = new UpdateNotice { AutoSize = true, AutoSizeMode = Forms.AutoSizeMode.GrowAndShrink,
                FormBorderStyle = Forms.FormBorderStyle.None, ShowInTaskbar = false, TopMost = true,
                StartPosition = Forms.FormStartPosition.Manual, BackColor = Color.FromArgb(28, 36, 32),
                ForeColor = Color.WhiteSmoke, Padding = new Forms.Padding(14), Cursor = Forms.Cursors.Hand };
            Bitmap artwork = null;
            Forms.Timer timeout = null;
            try
            {
                artwork = tray.Icon?.ToBitmap();
                var icon = new Forms.PictureBox { Image = artwork, Width = 42, Height = 42,
                    SizeMode = Forms.PictureBoxSizeMode.Zoom, Margin = new Forms.Padding(0, 0, 12, 0) };
                var heading = new Forms.Label { Text = title, Font = new Font(popup.Font, FontStyle.Bold),
                    AutoSize = true, ForeColor = Color.FromArgb(198, 248, 132), Margin = new Forms.Padding(0, 0, 0, 5) };
                var body = new Forms.Label { Text = message, AutoSize = true, MaximumSize = new Size(300, 0),
                    Margin = new Forms.Padding(0) };
                var labels = new Forms.FlowLayoutPanel { FlowDirection = Forms.FlowDirection.TopDown,
                    AutoSize = true, AutoSizeMode = Forms.AutoSizeMode.GrowAndShrink, WrapContents = false,
                    Margin = new Forms.Padding(0), Padding = new Forms.Padding(0) };
                labels.Controls.Add(heading);
                labels.Controls.Add(body);
                var row = new Forms.TableLayoutPanel { AutoSize = true, AutoSizeMode = Forms.AutoSizeMode.GrowAndShrink,
                    ColumnCount = 2, RowCount = 1, Dock = Forms.DockStyle.Fill };
                row.Controls.Add(icon, 0, 0);
                row.Controls.Add(labels, 1, 0);
                popup.Controls.Add(row);
                timeout = new Forms.Timer { Interval = 6500 };
                timeout.Tick += delegate { popup.Close(); };
                popup.FormClosed += delegate
                {
                    timeout.Dispose();
                    artwork?.Dispose();
                    heading.Font.Dispose();
                    if (ReferenceEquals(notice, popup)) notice = null;
                };
                EventHandler clicked = delegate { popup.Close(); openLibrary(); };
                popup.Click += clicked;
                row.Click += clicked;
                labels.Click += clicked;
                icon.Click += clicked;
                heading.Click += clicked;
                body.Click += clicked;
                var area = Forms.Screen.FromPoint(Forms.Cursor.Position).WorkingArea;
                var size = popup.GetPreferredSize(Size.Empty);
                popup.Location = new Point(area.Right - size.Width - 16, area.Bottom - size.Height - 16);
                notice = popup;
                popup.Show();
                timeout.Start();
            }
            catch (Exception error) when (error is InvalidOperationException || error is System.ComponentModel.Win32Exception || error is ArgumentException)
            {
                if (ReferenceEquals(notice, popup)) notice = null;
                popup.Dispose();
                artwork?.Dispose();
                timeout?.Dispose();
                tray.ShowBalloonTip(4500, title, message, Forms.ToolTipIcon.Info);
            }
        }

        private sealed class UpdateNotice : Forms.Form
        {
            protected override bool ShowWithoutActivation => true;
        }
    }
}
