using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace GameShelf
{
    public partial class LibraryWindow
    {
        private static readonly string[] ActivityPeriods = { "This week", "This month", "This year", "All sessions" };
        private ActivityBook trackedActivity;
        private int selectedActivityPeriod;

        private IEnumerable<(Game Game, PlaySession Session)> PlaySessions()
        {
            if (trackedActivity == null) yield break;
            foreach (var game in Games)
                if (trackedActivity.Games.TryGetValue(game.Id, out var record) && record.Sessions != null)
                    foreach (var session in record.Sessions) yield return (game, session);
        }

        private void OpenActivity(object sender, RoutedEventArgs e)
        {
            var period = new ComboBox { ItemsSource = ActivityPeriods, SelectedIndex = selectedActivityPeriod, MinHeight = 32 };
            System.Windows.Automation.AutomationProperties.SetName(period, "Activity period");
            var export = ToolButton("Export all sessions (CSV)", ExportSessions);
            var recap = ToolButton("Year in review", OpenYearInReview);
            var rows = new StackPanel();
            void Refresh()
            {
                rows.Children.Clear();
                DateTime today = DateTime.Today;
                var start = selectedActivityPeriod == 0 ? today.AddDays(-(((int)today.DayOfWeek + 6) % 7)) :
                    selectedActivityPeriod == 1 ? new DateTime(today.Year, today.Month, 1) :
                    selectedActivityPeriod == 2 ? new DateTime(today.Year, 1, 1) : DateTime.MinValue;
                long cutoff = start == DateTime.MinValue ? 0 : start.ToUniversalTime().Ticks;
                var sessions = PlaySessions().Where(item => item.Session.End >= cutoff)
                    .OrderByDescending(item => item.Session.Start).ToArray();
                var metrics = new WrapPanel { Children = {
                    ActivityMetric(Game.FormatPlaytime(sessions.Sum(item => (decimal)item.Session.Duration)), "Time played"),
                    ActivityMetric(sessions.Length.ToString("N0"), "Sessions"),
                    ActivityMetric(sessions.Select(item => item.Game.Id).Distinct().Count().ToString("N0"), "Games played")
                } };
                rows.Children.Add(ActivityCard(metrics));
                rows.Children.Add(ActivityHeading("Recent sessions"));
                if (sessions.Length == 0) rows.Children.Add(ToolsNote("Completed sessions will appear here after you play."));
                AddSessionRows(rows, sessions.Length, index =>
                {
                    var item = sessions[index];
                    return ActivityCard(ToolButton(item.Game.Name, () => OpenGamePlayHistory(item.Game)),
                        ToolsNote(SessionDescription(item.Session)));
                });
            }
            period.SelectionChanged += delegate
            {
                if (period.SelectedIndex < 0) return;
                selectedActivityPeriod = period.SelectedIndex;
                Refresh();
            };
            Refresh();
            var toolbar = new StackPanel { Margin = new Thickness(0, 0, 0, 12), Children = {
                period, new WrapPanel { Children = { export, recap } }
            } };
            DockPanel.SetDock(toolbar, Dock.Top);
            ShowPanel("Activity", new DockPanel { Children = { toolbar, ToolsScroll(rows) } }, period);
        }

        private void OpenGamePlayHistory(Game game)
        {
            GameActivity record = null;
            trackedActivity?.Games.TryGetValue(game.Id, out record);
            var history = record?.Sessions?.OrderByDescending(session => session.Start).ToArray() ?? Array.Empty<PlaySession>();
            var summary = new StackPanel { Children = {
                ActivityHeading("Lifetime activity"),
                ToolsNote(game.Statistics)
            } };
            if (!string.IsNullOrEmpty(game.LiveSession)) summary.Children.Add(ToolsNote(game.LiveSession));
            if (record?.LastPlayed > 0)
                summary.Children.Add(ToolsNote("Last played " + FormatSessionDate(record.LastPlayed)));
            var body = new StackPanel { Children = { ActivityCard(summary) } };
            if (history.Length > 0)
            {
                var profiles = new StackPanel { Children = { ActivityHeading("Recorded time by profile") } };
                foreach (var profile in history.GroupBy(session => session.Profile ?? "Default", StringComparer.CurrentCultureIgnoreCase))
                    profiles.Children.Add(ToolsNote(profile.Key + " · " + Game.FormatPlaytime(profile.Sum(session => (decimal)session.Duration))));
                body.Children.Add(ActivityCard(profiles));
            }
            body.Children.Add(ActivityHeading("Sessions"));
            if (history.Length == 0) body.Children.Add(ToolsNote("Play this game to record a session."));
            AddSessionRows(body, history.Length, index =>
            {
                var session = history[index];
                var edit = ToolButton("Edit", () => EditPlaySession(game, session));
                DockPanel.SetDock(edit, Dock.Right);
                return ActivityCard(new DockPanel { Children = { edit, ToolsNote(SessionDescription(session)) } });
            });
            var back = ToolButton("All activity", () => OpenActivity(null, null));
            var content = new DockPanel { Children = { back, ToolsScroll(body) } };
            DockPanel.SetDock(back, Dock.Top);
            ShowPanel(game.Name + " · Play history", content, back);
        }

        private void EditPlaySession(Game game, PlaySession session)
        {
            var input = new TextBox { MinHeight = 32, Padding = new Thickness(7), Margin = new Thickness(0, 0, 0, 8),
                Text = Math.Round(TimeSpan.FromTicks(session.Duration).TotalMinutes).ToString(CultureInfo.CurrentCulture) };
            input.SetResourceReference(BackgroundProperty, "AppControl");
            input.SetResourceReference(ForegroundProperty, "AppText");
            System.Windows.Automation.AutomationProperties.SetName(input, "Minutes played");
            var message = ToolsNote("");
            var save = ToolButton("Save duration", () =>
            {
                if (!int.TryParse(input.Text, out int minutes))
                { AppError.Write(message, "Enter the session duration in whole minutes."); return; }
                try
                {
                    trackedActivity.AdjustSession(game.Id, session, minutes, Path.Combine(ProfileFolder, "activity.json"));
                    ShowActivity(trackedActivity);
                    OpenGamePlayHistory(game);
                }
                catch (Exception error) { AppError.Write(message, error.Message); }
            });
            ShowPanel("Edit play session", new StackPanel { Children = {
                ToolsNote(SessionDescription(session)),
                ToolsNote("Minutes played"), input, message,
                new WrapPanel { Children = { save, ToolButton("Cancel", () => OpenGamePlayHistory(game)) } }
            } }, input);
        }

        private async void ExportSessions()
        {
            var dialog = new SaveFileDialog { Filter = "CSV file (*.csv)|*.csv", FileName = "AppDex playtime.csv" };
            if (dialog.ShowDialog(this) != true) return;
            try
            {
                string destination = dialog.FileName;
                // Snapshot mutable history before sorting and writing on a worker.
                var rows = PlaySessions().Select(item => (item.Game.Name, item.Session.Profile,
                    item.Session.Start, item.Session.End, item.Session.Duration)).ToArray();
                await Task.Run(() => SaveActivityExport(destination, output =>
                {
                    using (var writer = new StreamWriter(output, new UTF8Encoding(true), 4096, leaveOpen: true))
                    {
                        writer.WriteLine("Game,Profile,Started UTC,Ended UTC,Minutes played");
                        foreach (var item in rows.OrderByDescending(row => row.Start))
                            writer.WriteLine(string.Join(",", CsvValue(item.Name), CsvValue(item.Profile ?? "Default"),
                                new DateTime(item.Start, DateTimeKind.Utc).ToString("o", CultureInfo.InvariantCulture),
                                new DateTime(item.End, DateTimeKind.Utc).ToString("o", CultureInfo.InvariantCulture),
                                TimeSpan.FromTicks(item.Duration).TotalMinutes.ToString("0.##", CultureInfo.InvariantCulture)));
                    }
                }));
                if (!libraryClosed) Announce("Playtime exported.");
            }
            catch (Exception error) { if (!libraryClosed) AnnounceError("Couldn't export playtime. " + error.Message); }
        }

        private void OpenYearInReview()
        {
            int year = DateTime.Today.Year;
            long start = new DateTime(year, 1, 1).ToUniversalTime().Ticks;
            var sessions = PlaySessions().Where(item => item.Session.End >= start).ToArray();
            string[] lines = new[] {
                Game.FormatPlaytime(sessions.Sum(item => (decimal)item.Session.Duration)) + " played across " + sessions.Length + " sessions",
                "Longest session · " + Game.FormatPlaytime(sessions.Select(item => item.Session.Duration).DefaultIfEmpty(0).Max())
            }.Concat(sessions.GroupBy(item => item.Game.Id).Select(group => new {
                Name = group.First().Game.Name, Duration = group.Sum(item => (decimal)item.Session.Duration)
            }).OrderByDescending(item => item.Duration).Take(5).Select(item => item.Name + " · " + Game.FormatPlaytime(item.Duration))).ToArray();
            var preview = new StackPanel { Children = { ActivityHeading(year + " in review") } };
            foreach (string line in lines) preview.Children.Add(ToolsNote(line));
            ShowPanel("Year in review", new StackPanel { Children = {
                ActivityCard(preview), new WrapPanel { Children = {
                    ToolButton("Save as image", () => ExportYearCard(year, lines)),
                    ToolButton("Back to activity", () => OpenActivity(null, null))
                } }
            } });
        }

        private async void ExportYearCard(int year, string[] lines)
        {
            var dialog = new SaveFileDialog { Filter = "PNG image (*.png)|*.png", FileName = "AppDex " + year + " in review.png" };
            if (dialog.ShowDialog(this) != true) return;
            try
            {
                var graphic = new DrawingVisual();
                using (var drawing = graphic.RenderOpen())
                {
                    drawing.DrawRectangle(new SolidColorBrush(Color.FromRgb(20, 28, 25)), null, new Rect(0, 0, 900, 560));
                    drawing.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(36, 47, 42)), null, new Rect(30, 30, 840, 500), 21, 21);
                    DrawYearText(drawing, "AppDex", 21, 65, 60, new SolidColorBrush(Color.FromRgb(199, 248, 118)));
                    DrawYearText(drawing, year + " in review", 55, 65, 96, Brushes.White);
                    for (int i = 0; i < lines.Length; i++) DrawYearText(drawing, lines[i], 26, 70, 190 + i * 43, Brushes.WhiteSmoke);
                }
                var bitmap = new RenderTargetBitmap(900, 560, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(graphic);
                bitmap.Freeze();
                string destination = dialog.FileName;
                await Task.Run(() =>
                {
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    SaveActivityExport(destination, encoder.Save);
                });
                if (!libraryClosed) Announce("Year in review saved.");
            }
            catch (Exception error) { if (!libraryClosed) AnnounceError("Couldn't save the year in review. " + error.Message); }
        }

        private static void SaveActivityExport(string destination, Action<Stream> write)
        {
            string temp = Path.Combine(Path.GetDirectoryName(destination), Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    write(stream);
                    stream.Flush(true);
                }
                if (File.Exists(destination)) File.Replace(temp, destination, null);
                else File.Move(temp, destination);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        private static void DrawYearText(DrawingContext drawing, string text, double size, double x, double y, Brush brush) =>
            drawing.DrawText(new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), size, brush, 1) { MaxTextWidth = 760, Trimming = TextTrimming.CharacterEllipsis }, new Point(x, y));

        private static string SessionDescription(PlaySession session) => FormatSessionDate(session.Start) + " · " +
            (session.Profile ?? "Default") + " · " + Game.FormatPlaytime(session.Duration);

        private static string FormatSessionDate(long ticks) => new DateTime(ticks, DateTimeKind.Utc).ToLocalTime().ToString("g");

        private static string CsvValue(string text)
        {
            if (text.Length > 0 && "=+-@\t\r\n".IndexOf(text[0]) >= 0) text = "'" + text;
            return "\"" + text.Replace("\"", "\"\"") + "\"";
        }

        private static TextBlock ActivityHeading(string text, double size = 17) => new TextBlock {
            Text = text, FontSize = size, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 4)
        };

        private static StackPanel ActivityMetric(string value, string label) => new StackPanel {
            MinWidth = 108, Margin = new Thickness(0, 0, 13, 0), Children = { ActivityHeading(value, 24), ToolsNote(label) }
        };

        private void AddSessionRows(Panel panel, int count, Func<int, UIElement> create)
        {
            const int pageSize = 50;
            int index = 0;
            var older = ToolButton("Show older sessions");
            void AddPage()
            {
                panel.Children.Remove(older);
                int end = Math.Min(index + pageSize, count);
                while (index < end) panel.Children.Add(create(index++));
                if (index < count) panel.Children.Add(older);
            }
            older.Click += delegate { AddPage(); };
            AddPage();
        }

        private Border ActivityCard(params UIElement[] elements)
        {
            var panel = new StackPanel();
            foreach (var element in elements) panel.Children.Add(element);
            var card = new Border { Child = panel, Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 9),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(preferences.Appearance.ControlCorner) };
            card.SetResourceReference(BackgroundProperty, "AppPanel");
            card.SetResourceReference(Border.BorderBrushProperty, "AppEdge");
            return card;
        }
    }
}
