using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace GameShelf
{
    public partial class LibraryWindow
    {
        private const double GroupZoneInset = .23;
        private enum DropKind { Reorder, Group, Pin, Unpin }

        private sealed class DropPosition
        {
            internal string Target, Label;
            internal DropKind Kind;
            internal bool Before;
            internal int Slot;
        }

        private sealed class TileDrag
        {
            internal string Id;
            internal Button Source;
            internal bool Ready, FromPins, SingleColumn;
            internal Point Anchor, Pointer, LastPosition;
            internal Size Size;
            internal double LastScroll = double.NaN;
            internal double LastPinScroll = double.NaN;
            internal PinDragLayout Pins;
            internal string[] Original, Projected;
            internal Dictionary<string, int> BaseIndices;
            internal Rect[] Slots;
            internal DropPosition Destination;
            internal DropPosition Insertion;
            internal DragAdorner Preview;
            internal AdornerLayer Layer;
            internal TimeSpan FrameTime;
            internal DragFrameMeter Timing;
        }

        private string pressedTileId;
        private Button pressedTile;
        private Point pressPoint;
        private TileDrag tileDrag;
        private bool shortcutDropBusy;
        private readonly DispatcherTimer shortcutDragWatch = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(100)
        };
        private IntPtr desktopDragImage;
        private bool desktopShortcutDrag, shortcutOverWindow;
        private int desktopDragRevision, shortcutOverRevision;

        private bool CanDropShortcuts => !panelOpen && !massEditMode && !backupBusy &&
            !bulkModImportBusy && !shortcutDropBusy && tileDrag == null && catalog.LoadError == null &&
            QuitLayer.Visibility != Visibility.Visible;

        private void InitializeShortcutDragHint()
        {
            shortcutDragWatch.Tick += delegate { WatchDesktopShortcutDrag(); };
            IsVisibleChanged += delegate { UpdateShortcutDragWatch(); };
            StateChanged += delegate { UpdateShortcutDragWatch(); };
            Activated += delegate { UpdateShortcutDragWatch(); };
            Deactivated += delegate { UpdateShortcutDragWatch(); };
            Closed += delegate { shortcutDragWatch.Stop(); desktopDragRevision++; };
            UpdateShortcutDragWatch();
        }

        private void UpdateShortcutDragWatch()
        {
            if (IsVisible && WindowState != WindowState.Minimized && !IsActive)
            {
                shortcutDragWatch.Start();
                return;
            }
            shortcutDragWatch.Stop();
            desktopDragImage = IntPtr.Zero;
            desktopShortcutDrag = false;
            desktopDragRevision++;
            if (!IsVisible || WindowState == WindowState.Minimized)
            {
                shortcutOverWindow = false;
                shortcutOverRevision++;
            }
            RefreshShortcutDropOverlay();
        }

        private async void WatchDesktopShortcutDrag()
        {
            if (!CanDropShortcuts)
            {
                desktopDragImage = IntPtr.Zero;
                desktopShortcutDrag = false;
                desktopDragRevision++;
                RefreshShortcutDropOverlay();
                return;
            }
            // No shell selection query until Explorer actually shows a desktop drag.
            bool desktop = DesktopShortcutDrag.IsDesktopForeground();
            IntPtr image = desktop || desktopDragImage != IntPtr.Zero ?
                DesktopShortcutDrag.VisibleImage() : IntPtr.Zero;
            if (image == desktopDragImage) return;
            desktopDragImage = image;
            desktopShortcutDrag = false;
            int revision = ++desktopDragRevision;
            RefreshShortcutDropOverlay();
            if (image == IntPtr.Zero || !desktop) return;
            bool supported;
            try { supported = await Task.Run(DesktopShortcutDrag.HasSupportedSelection); }
            catch (Exception) { return; }
            if (libraryClosed || revision != desktopDragRevision || !shortcutDragWatch.IsEnabled ||
                desktopDragImage != image || DesktopShortcutDrag.VisibleImage() != image) return;
            desktopShortcutDrag = supported;
            RefreshShortcutDropOverlay();
        }

        private void RefreshShortcutDropOverlay()
        {
            ShortcutDropOverlay.Visibility = IsVisible && WindowState != WindowState.Minimized &&
                CanDropShortcuts && (desktopShortcutDrag || shortcutOverWindow) ? Visibility.Visible : Visibility.Collapsed;
        }

        private void PreviewShortcutDrag(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            shortcutOverRevision++;
            shortcutOverWindow = CanDropShortcuts && paths != null && paths.Any(DesktopShortcut.Supports);
            RefreshShortcutDropOverlay();
            e.Effects = shortcutOverWindow ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void LeaveShortcutDrag(object sender, DragEventArgs e)
        {
            if (!shortcutOverWindow) return;
            int revision = ++shortcutOverRevision;
            // WPF also leaves individual child controls while crossing the window.
            // Let any following drag-enter event arrive before clearing the hint.
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (revision != shortcutOverRevision) return;
                shortcutOverWindow = false;
                RefreshShortcutDropOverlay();
            }));
        }

        private async void DropShortcuts(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            e.Handled = true;
            shortcutOverWindow = desktopShortcutDrag = false;
            shortcutOverRevision++;
            desktopDragRevision++;
            RefreshShortcutDropOverlay();
            if (!CanDropShortcuts || !(e.Data.GetData(DataFormats.FileDrop) is string[] paths)) return;
            shortcutDropBusy = true;
            e.Effects = DragDropEffects.Copy;
            var errors = new List<string>();
            int added = 0;
            try
            {
                var shortcuts = new List<DesktopShortcut>();
                foreach (string path in paths)
                {
                    try { shortcuts.Add(DesktopShortcut.Read(path)); }
                    catch (Exception error) { errors.Add(Path.GetFileName(path) + ": " + error.Message); }
                }

                // Store scans may touch several disks. Let them finish off the UI thread.
                var steam = shortcuts.Any(shortcut => shortcut.IsSteam)
                    ? await Task.Run(SteamLocation.ScanInstalled) : default;
                var epic = shortcuts.Any(shortcut => shortcut.IsEpic)
                    ? await Task.Run(AppDiscovery.ScanInstalledEpic) : default;
                if (libraryClosed) return;
                foreach (var shortcut in shortcuts)
                {
                    try
                    {
                        if (shortcut.App != null)
                            added += catalog.ImportApps(new[] { shortcut.App }).Count;
                        else if (shortcut.IsSteam)
                        {
                            uint id = shortcut.SteamId();
                            var title = steam.Scan?.Titles.FirstOrDefault(item => item.AppId == id);
                            if (title == null) throw new InvalidOperationException("The Steam game isn't installed.");
                            added += catalog.ImportSteam(new[] { title }, steam.Client).Count;
                        }
                        else if (shortcut.IsEpic)
                        {
                            var app = shortcut.FindEpic(epic.Apps ?? new List<ImportCandidate>());
                            if (app == null) throw new InvalidOperationException("The Epic game isn't installed or couldn't be identified.");
                            added += catalog.ImportApps(new[] { app }).Count;
                        }
                        else
                        {
                            string url = Game.WebsiteUrl(shortcut.Url);
                            if (!Games.Any(game => game.IsWebsite && string.Equals(game.Settings.WebUrl, url, StringComparison.Ordinal)))
                            {
                                catalog.Save(new GameSettings { Name = shortcut.Name, WebUrl = url }, null);
                                added++;
                            }
                        }
                    }
                    catch (Exception error) { errors.Add(shortcut.Name + ": " + error.Message); }
                }
                if (added > 0)
                {
                    if (activeGroupId != null) RestoreLibraryScope();
                    SearchBox.Clear();
                    SourcePicker.SelectedIndex = 0;
                    CommitPreferences();
                    GameShortcutsChanged?.Invoke();
                    Announce("Added " + AppCount(added) + " from shortcuts." +
                        (errors.Count > 0 ? " " + errors.Count + " couldn't be added." : ""));
                }
                else if (errors.Count > 0) AnnounceError(errors[0]);
                else Announce("Those apps are already in your library.");
            }
            catch (Exception error)
            {
                if (!libraryClosed) AnnounceError("Couldn't import shortcuts. " + error.Message);
            }
            finally { shortcutDropBusy = false; }
        }

        private void RegisterDragTarget(Button tile, string id)
        {
            tile.PreviewMouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e)
            {
                if (massEditMode) return;
                var origin = e.OriginalSource as DependencyObject;
                while (origin is Visual && origin != tile && !(origin is ButtonBase))
                    origin = VisualTreeHelper.GetParent(origin);
                if (origin is ButtonBase && origin != tile) return;
                pressedTile = tile;
                pressedTileId = id;
                pressPoint = e.GetPosition(Page);
            };
        }

        private void MoveTilePointer(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed) return;
            Point pointer = e.GetPosition(Page);
            if (tileDrag == null)
            {
                if (pressedTile == null || !pressedTile.IsVisible) return;
                Vector delta = (pointer - pressPoint) * interfaceScale;
                if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                    Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                if (!BeginTileDrag(pressedTile, pressedTileId, pressPoint)) return;
            }
            if (tileDrag != null) tileDrag.Pointer = pointer;
            e.Handled = true;
        }

        private bool BeginTileDrag(Button tile, string id, Point start)
        {
            if (tileDrag != null) return false;
            pressedTile = null;
            var layer = AdornerLayer.GetAdornerLayer(Page);
            if (layer == null || tile.ActualWidth <= 0 || tile.ActualHeight <= 0) return false;
            CloseTilePlayMenu();
            TileHover.SetDragging(tile, true);
            TileLaunchCue.Clear(tile);
            bool fromPins = ReferenceEquals(tile.Parent, Pinned);
            if (!fromPins) Covers.RenderTransform = Transform.Identity;
            string[] order = visibleIds.ToArray();
            var slots = visible.Select(card => new Rect(LayoutInformation.GetLayoutSlot(card).TopLeft, card.RenderSize)).ToArray();
            var size = tile.RenderSize;
            double dpi = VisualTreeHelper.GetDpi(tile).PixelsPerInchX * interfaceScale;
            var image = new RenderTargetBitmap((int)Math.Ceiling(size.Width * dpi / 96),
                (int)Math.Ceiling(size.Height * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
            var snapshot = new DrawingVisual();
            using (DrawingContext dc = snapshot.RenderOpen())
                dc.DrawRectangle(new VisualBrush(tile) { Stretch = Stretch.Fill }, null, new Rect(size));
            image.Render(snapshot);
            image.Freeze();

            var drag = new TileDrag {
                Id = id, Source = tile, Anchor = Page.TranslatePoint(start, tile), Pointer = start, Size = size,
                Original = order, Projected = order, Slots = slots, Layer = layer, FromPins = fromPins,
                SingleColumn = !slots.Skip(1).Select((slot, index) => Math.Abs(slot.Top - slots[index].Top) < .5).Any(sameRow => sameRow),
                Pins = new PinDragLayout(Pinned.Children.OfType<Button>().ToArray(), id, IsCinematic),
                Timing = preferences.ShowDragFrameTiming ? new DragFrameMeter() : null,
                BaseIndices = order.Select((key, index) => new { key, index }).ToDictionary(pair => pair.key, pair => pair.index),
                Preview = new DragAdorner(Page, image, (Brush)FindResource("AppAccentText"),
                    (Brush)FindResource("AppDanger"), preferences.Appearance.TileCorner)
            };
            // Taking mouse capture can dispatch input before it returns. Reserve the preview first.
            tileDrag = drag;
            EndArtworkHover();
            try
            {
                layer.Add(drag.Preview);
                if (!Mouse.Capture(this) || Mouse.Captured != this || tileDrag != drag) return false;
                drag.Ready = true;
                tile.Opacity = .36;
                if (drag.Timing != null) drag.Preview.ShowTiming("Measuring drag frames…");
                CompositionTarget.Rendering += RenderDragFrame;
                return true;
            }
            finally
            {
                if (!drag.Ready && tileDrag == drag) EndTileDrag(false);
            }
        }

        private Rect DragViewport()
        {
            return new Rect(LibraryScroll.TranslatePoint(new Point(), Page),
                new Size(Math.Max(0, LibraryScroll.ViewportWidth), Math.Max(0, LibraryScroll.ViewportHeight)));
        }

        private Rect PinViewport()
        {
            if (!PinnedScroll.IsVisible || PinnedScroll.ViewportWidth <= 0 || PinnedScroll.ViewportHeight <= 0) return Rect.Empty;
            return new Rect(PinnedScroll.TranslatePoint(new Point(), Page),
                new Size(PinnedScroll.ViewportWidth, PinnedScroll.ViewportHeight));
        }

        private static int FindSlot(Rect[] slots, Point point)
        {
            int found = 0;
            double smallest = double.MaxValue;
            for (int i = 0; i < slots.Length; i++)
            {
                Rect rect = slots[i];
                if (rect.Contains(point)) return i;
                double dx = Math.Max(0, Math.Max(rect.Left - point.X, point.X - rect.Right));
                double dy = Math.Max(0, Math.Max(rect.Top - point.Y, point.Y - rect.Bottom));
                double distance = dx * dx + dy * dy * 3;
                if (distance >= smallest) continue;
                found = i;
                smallest = distance;
            }
            return found;
        }

        private DropPosition FindDestination(TileDrag drag, Point pointer, Rect viewport)
        {
            if (drag.Source.DataContext is Game && PinViewport().Contains(pointer))
            {
                Point within = Page.TranslatePoint(pointer, Pinned);
                return FindPinDestination(drag.Pins, drag.Pins.Horizontal ? within.X : within.Y);
            }
            if (drag.FromPins)
            {
                var area = IsCinematic ? (FrameworkElement)PinnedArea : PinnedRail;
                var bounds = area.IsVisible ? new Rect(area.TranslatePoint(new Point(), Page), area.RenderSize) : Rect.Empty;
                return bounds.Contains(pointer) ? null : new DropPosition { Kind = DropKind.Unpin, Label = "Remove from pinned" };
            }
            if (!CanReorder(drag) || !viewport.Contains(pointer)) return null;
            Point point = Page.TranslatePoint(pointer, Covers);
            int index = FindSlot(drag.Slots, point);
            string target = drag.Projected[index];
            if (target == drag.Id) return drag.Insertion;
            Rect card = drag.Slots[index];
            double x = (point.X - card.Left) / Math.Max(1, card.Width);
            double y = (point.Y - card.Top) / Math.Max(1, card.Height);
            bool side = x < GroupZoneInset || x > 1 - GroupZoneInset;
            bool end = y < GroupZoneInset || y > 1 - GroupZoneInset;
            string name = TileName(tiles[target]);
            if (!side && !end && CanGroup(drag))
            {
                return new DropPosition { Kind = DropKind.Group, Target = target, Slot = index,
                    Label = tiles[target].DataContext is AppGroup ? "Add to " + name : "Group with " + name };
            }
            bool before = drag.SingleColumn || end && !side ? y < .5 : x < .5;
            return new DropPosition { Kind = DropKind.Reorder, Target = target, Before = before,
                Label = (before ? "Before " : "After ") + name };
        }

        private bool CanReorder(TileDrag drag) => !drag.FromPins && preferences.Sort == 2 && drag.Slots.Length >= 2;

        private bool CanGroup(TileDrag drag) => activeGroupId == null && drag.Source.DataContext is Game;

        private static string TileName(Button tile)
        {
            var app = tile.DataContext as Game;
            return app == null ? ((AppGroup)tile.DataContext).Name : app.Name;
        }

        private void UpdateTileDrag(Point pointer)
        {
            TileDrag drag = tileDrag;
            if (drag == null || !drag.Ready) return;
            double libraryOffset = IsCinematic ? LibraryScroll.HorizontalOffset : LibraryScroll.VerticalOffset;
            double pinOffset = IsCinematic ? PinnedScroll.HorizontalOffset : PinnedScroll.VerticalOffset;
            if (drag.LastPosition == pointer && Math.Abs(drag.LastScroll - libraryOffset) < .1 &&
                Math.Abs(drag.LastPinScroll - pinOffset) < .1) return;
            drag.LastPosition = pointer;
            drag.LastScroll = libraryOffset;
            drag.LastPinScroll = pinOffset;
            Rect viewport = DragViewport();
            DropPosition target = FindDestination(drag, pointer, viewport);
            if (target != null && target.Kind == DropKind.Reorder && drag.Insertion != null &&
                target.Target == drag.Insertion.Target && target.Before == drag.Insertion.Before)
                target = drag.Insertion;
            drag.Destination = target;
            if (target != null && target.Kind == DropKind.Reorder && !ReferenceEquals(drag.Insertion, target))
            {
                var order = drag.Original.Where(id => id != drag.Id).ToList();
                int index = order.IndexOf(target.Target) + (target.Before ? 0 : 1);
                order.Insert(index, drag.Id);
                target.Slot = index;
                drag.Insertion = target;
                ProjectOrder(drag, order.ToArray(), SameCoordinateViewport(viewport));
            }
            else if ((target == null || target.Kind == DropKind.Pin) && drag.Insertion != null)
            {
                drag.Insertion = null;
                ProjectOrder(drag, drag.Original, SameCoordinateViewport(viewport));
            }

            Rect guide = Rect.Empty;
            Rect clip = viewport;
            bool emphasize = false;
            bool pinTarget = target?.Kind == DropKind.Pin;
            bool removePin = target?.Kind == DropKind.Unpin;
            ProjectPins(drag.Pins, pinTarget ? target.Slot : (int?)null, true);
            drag.Source.Opacity = drag.Insertion != null || (pinTarget && drag.FromPins) ? 0 : .36;
            if (target != null)
            {
                if (target.Kind == DropKind.Pin)
                {
                    clip = PinViewport();
                    guide = PinGuide(drag.Pins, target.Slot, clip);
                }
                else if (!removePin)
                {
                    Rect slot = drag.Slots[target.Slot];
                    guide = new Rect(Covers.TranslatePoint(slot.TopLeft, Page), slot.Size);
                    if (target.Kind == DropKind.Group) { emphasize = true; guide.Inflate(3, 3); }
                }
            }
            Size avatarSize = removePin ? new Size(160, 37) : drag.Size;
            Point origin = pointer - (removePin ? new Vector(avatarSize.Width / 2, avatarSize.Height / 2) : (Vector)drag.Anchor);
            origin.X = Math.Max(1, Math.Min(origin.X, Page.ActualWidth - avatarSize.Width - 1));
            origin.Y = Math.Max(1, Math.Min(origin.Y, Page.ActualHeight - avatarSize.Height - 1));
            var overlay = preferences.ShowDragTargets ? DrawDragTargets(drag, viewport) : null;
            drag.Preview.Update(new Rect(origin, avatarSize), clip, guide, emphasize, target == null ? null : target.Label, overlay, removePin);
        }

        private DrawingGroup DrawDragTargets(TileDrag drag, Rect viewport)
        {
            var drawing = new DrawingGroup();
            using (var dc = drawing.Open())
            {
                if (CanReorder(drag))
                {
                    var reorder = new Pen(Brushes.Cyan, 1.5) { DashStyle = DashStyles.Dash };
                    var group = new Pen(Brushes.LimeGreen, 2);
                    bool groupAllowed = CanGroup(drag);
                    Vector offset = (Vector)Covers.TranslatePoint(new Point(), Page);
                    dc.PushClip(new RectangleGeometry(viewport));
                    for (int i = 0; i < drag.Slots.Length; i++)
                    {
                        Rect slot = drag.Slots[i];
                        slot.Offset(offset);
                        if (!viewport.IntersectsWith(slot) || drag.Projected[i] == drag.Id) continue;
                        dc.DrawRectangle(null, reorder, slot);
                        if (groupAllowed)
                        {
                            slot.Inflate(-slot.Width * GroupZoneInset, -slot.Height * GroupZoneInset);
                            dc.DrawRectangle(null, group, slot);
                        }
                    }
                    dc.Pop();
                }

                if (drag.Source.DataContext is Game)
                {
                    Rect pins = PinViewport();
                    if (!pins.IsEmpty)
                    {
                        var pin = new Pen(Brushes.Orange, 1.5);
                        dc.PushClip(new RectangleGeometry(pins));
                        dc.DrawRectangle(null, pin, pins);
                        for (int i = 0, remaining = 0; i < drag.Pins.Slots.Length; i++)
                        {
                            if (i == drag.Pins.SourceIndex) continue;
                            double boundary = drag.Pins.Boundary(i, remaining++);
                            if (drag.Pins.Horizontal)
                            {
                                double x = Pinned.TranslatePoint(new Point(boundary, 0), Page).X;
                                if (x >= pins.Left && x <= pins.Right) dc.DrawLine(pin, new Point(x, pins.Top), new Point(x, pins.Bottom));
                            }
                            else
                            {
                                double y = Pinned.TranslatePoint(new Point(0, boundary), Page).Y;
                                if (y >= pins.Top && y <= pins.Bottom) dc.DrawLine(pin, new Point(pins.Left, y), new Point(pins.Right, y));
                            }
                        }
                        dc.Pop();
                    }
                }
            }
            drawing.Freeze();
            return drawing;
        }

        private Rect SameCoordinateViewport(Rect viewport)
        {
            return new Rect(Page.TranslatePoint(viewport.TopLeft, Covers), viewport.Size);
        }

        private void ProjectOrder(TileDrag drag, string[] order, Rect viewport)
        {
            if (drag.Projected.SequenceEqual(order)) return;
            for (int i = 0; i < order.Length; i++)
            {
                string id = order[i];
                if (drag.Projected[i] == id || id == drag.Id) continue;
                int original = drag.BaseIndices[id];
                var tile = tiles[id];
                var translate = (TranslateTransform)tile.RenderTransform;
                Vector offset = drag.Slots[i].TopLeft - drag.Slots[original].TopLeft;
                var from = drag.Slots[original];
                from.Offset(translate.X, translate.Y);
                int milliseconds = viewport.IntersectsWith(from) || viewport.IntersectsWith(drag.Slots[i]) ? 150 : 0;
                MoveTile(translate, offset, milliseconds);
            }
            drag.Projected = order;
        }

        private void MoveTile(TranslateTransform transform, Vector offset, int milliseconds)
        {
            if (milliseconds <= 0)
            {
                transform.BeginAnimation(TranslateTransform.XProperty, null);
                transform.BeginAnimation(TranslateTransform.YProperty, null);
                transform.X = offset.X;
                transform.Y = offset.Y;
                return;
            }
            AnimateOffset(transform, TranslateTransform.XProperty, transform.X, offset.X, milliseconds);
            AnimateOffset(transform, TranslateTransform.YProperty, transform.Y, offset.Y, milliseconds);
        }

        private void RenderDragFrame(object sender, EventArgs e)
        {
            TileDrag drag = tileDrag;
            if (drag == null || !drag.Ready) return;
            if (Mouse.Captured != this || Mouse.LeftButton != MouseButtonState.Pressed)
            {
                EndTileDrag(false);
                return;
            }
            TimeSpan time = ((RenderingEventArgs)e).RenderingTime;
            long started = drag.Timing != null && drag.FrameTime != time ? Stopwatch.GetTimestamp() : 0;
            double elapsed = drag.FrameTime == TimeSpan.Zero ? 16 : Math.Min(40, (time - drag.FrameTime).TotalMilliseconds);
            drag.FrameTime = time;
            Point pointer = drag.Pointer;
            Rect viewport = DragViewport();
            Rect pinViewport = PinViewport();
            if (pinViewport.Contains(pointer) && drag.Source.DataContext is Game)
                ScrollDuringDrag(PinnedScroll, pinViewport, pointer, elapsed);
            else if (!drag.FromPins && viewport.Contains(pointer))
                ScrollDuringDrag(LibraryScroll, viewport, pointer, elapsed);
            UpdateTileDrag(pointer);
            if (started != 0 && drag.Timing.Record(started, Stopwatch.GetTimestamp()) is string summary)
                drag.Preview.ShowTiming(summary);
        }

        private sealed class DragFrameMeter
        {
            private const double SampleMilliseconds = 250;
            private long previousFrame, totalFrameTicks, worstFrameTicks, totalUpdateTicks;
            private int samples;

            internal string Record(long started, long finished)
            {
                long interval = started - previousFrame;
                bool first = previousFrame == 0;
                previousFrame = started;
                if (first || interval <= 0) return null;

                totalFrameTicks += interval;
                worstFrameTicks = Math.Max(worstFrameTicks, interval);
                totalUpdateTicks += finished - started;
                samples++;
                double millisecondsPerTick = 1000d / Stopwatch.Frequency;
                double window = totalFrameTicks * millisecondsPerTick;
                if (window < SampleMilliseconds) return null;

                double average = window / samples;
                string summary = string.Format(CultureInfo.CurrentCulture,
                    "Frame {0:0.0} ms  ·  ~{1:0} FPS\nWorst {2:0.0} ms  ·  Drag update {3:0.0} ms",
                    average, 1000 / average, worstFrameTicks * millisecondsPerTick, totalUpdateTicks * millisecondsPerTick / samples);
                totalFrameTicks = worstFrameTicks = totalUpdateTicks = 0;
                samples = 0;
                return summary;
            }
        }

        private static void ScrollDuringDrag(ScrollViewer scroll, Rect viewport, Point pointer, double elapsed)
        {
            if (scroll.ScrollableWidth > 0 && scroll.ScrollableHeight <= 0)
            {
                double side = Math.Min(35, viewport.Width / 2);
                double left = pointer.X - viewport.Left, right = viewport.Right - pointer.X;
                if (left < side) scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset - (side - left) * elapsed * .021);
                else if (right < side) scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset + (side - right) * elapsed * .021);
                return;
            }
            if (scroll.ScrollableHeight <= 0) return;
            double edge = Math.Min(35, viewport.Height / 2);
            double top = pointer.Y - viewport.Top, bottom = viewport.Bottom - pointer.Y;
            if (top < edge)
            {
                scroll.ScrollToVerticalOffset(scroll.VerticalOffset - (edge - top) * elapsed * .021);
            }
            else if (bottom < edge)
                scroll.ScrollToVerticalOffset(scroll.VerticalOffset + (edge - bottom) * elapsed * .021);
        }

        private void ReleaseTilePointer(object sender, MouseButtonEventArgs e)
        {
            pressedTile = null;
            if (tileDrag == null) return;
            e.Handled = true;
            if (tileDrag.Ready) UpdateTileDrag(e.GetPosition(Page));
            EndTileDrag(tileDrag != null && tileDrag.Ready);
        }

        private void TileCaptureLost(object sender, MouseEventArgs e)
        {
            if (e.OriginalSource == this && Mouse.Captured != this) EndTileDrag(false);
        }

        private void EndTileDrag(bool drop)
        {
            pressedTile = null;
            TileDrag drag = tileDrag;
            if (drag == null) return;
            tileDrag = null;
            RefreshIdleArtwork();
            CompositionTarget.Rendering -= RenderDragFrame;
            drag.Layer.Remove(drag.Preview);
            if (Mouse.Captured == this) ReleaseMouseCapture();
            drag.Source.Opacity = 1;
            TileHover.SetDragging(drag.Source, false);
            firstTile = -1;
            UpdateTileViewport();

            DropPosition target = drop ? drag.Destination : null;
            ProjectPins(drag.Pins, null, target?.Kind != DropKind.Pin);
            if (target == null)
            {
                ProjectOrder(drag, drag.Original, SameCoordinateViewport(DragViewport()));
                return;
            }
            if (target.Kind == DropKind.Pin)
            {
                PinFromDrag(drag.Id, target.Slot);
                return;
            }
            if (target.Kind == DropKind.Unpin)
            {
                if (drag.Source.DataContext is Game app)
                {
                    UnpinWithUndo(app);
                    PlayUiSound(UiCue.Drop);
                }
                return;
            }

            if (target.Kind == DropKind.Reorder)
            {
                int original = drag.BaseIndices[drag.Id];
                if (target.Slot == original) return;
                preferences.Move(drag.Id, target.Target, false, target.Before);
                PlaceReorderedTile(drag, original, target.Slot);
            }
            else
            {
                preferences.Move(drag.Id, target.Target, true, target.Before);
                RenderLibrary();
            }
            QueuePreferences();
            PlayUiSound(UiCue.Drop);
        }

        private void PlaceReorderedTile(TileDrag drag, int from, int to)
        {
            // The preview already moved the neighbors. Keep their visuals and place the dragged card in the gap.
            Rect viewport = SameCoordinateViewport(DragViewport());
            for (int i = Math.Min(from, to); i <= Math.Max(from, to); i++)
            {
                string id = drag.Projected[i];
                var translate = (TranslateTransform)tiles[id].RenderTransform;
                int previous = drag.BaseIndices[id];
                Vector offset = drag.Slots[previous].TopLeft + new Vector(translate.X, translate.Y) - drag.Slots[i].TopLeft;
                MoveTile(translate, new Vector(), 0);
                if (id == drag.Id || !viewport.IntersectsWith(drag.Slots[i]) || offset.Length < 1) continue;
                AnimateOffset(translate, TranslateTransform.XProperty, offset.X, 0, 85);
                AnimateOffset(translate, TranslateTransform.YProperty, offset.Y, 0, 85);
            }
            int firstGameIndex = Covers.Children.IndexOf(visible[0]);
            Covers.Children.Remove(drag.Source);
            Covers.Children.Insert(firstGameIndex + to, drag.Source);
            visible.RemoveAt(from);
            visible.Insert(to, drag.Source);
            visibleIds.RemoveAt(from);
            visibleIds.Insert(to, drag.Id);
            firstTile = -1;
            UpdateTileViewport();
            RefreshIdleArtwork();
        }

        private sealed class DragAdorner : Adorner
        {
            private readonly ImageSource image;
            private readonly Pen outline;
            private readonly Pen removalOutline;
            private readonly Brush accent;
            private readonly double radius;
            private Rect clip, guide;
            private bool grouping, removing;
            private string label;
            private DrawingGroup overlay;
            private FormattedText timing;
            internal Rect Avatar { get; private set; }

            internal DragAdorner(UIElement element, ImageSource image, Brush accent, Brush danger, double radius) : base(element)
            {
                this.image = image;
                this.accent = accent;
                this.radius = radius;
                outline = new Pen(accent, 2);
                removalOutline = new Pen(danger, 1.5);
                IsHitTestVisible = false;
            }

            internal void Update(Rect avatar, Rect viewport, Rect marker, bool group, string text, DrawingGroup targets, bool removePin)
            {
                if (Avatar == avatar && clip == viewport && guide == marker && grouping == group && label == text && overlay == targets && removing == removePin) return;
                Avatar = avatar;
                clip = viewport;
                guide = marker;
                grouping = group;
                removing = removePin;
                label = text;
                overlay = targets;
                InvalidateVisual();
            }

            internal void ShowTiming(string summary)
            {
                timing = new FormattedText(summary, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    new Typeface("Consolas"), 12, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip)
                { MaxTextWidth = Math.Max(80, AdornedElement.RenderSize.Width - 36) };
                InvalidateVisual();
            }

            protected override void OnRender(DrawingContext dc)
            {
                if (Avatar.Width <= 0 || Avatar.Height <= 0) return;
                if (overlay != null) dc.DrawDrawing(overlay);
                if (!guide.IsEmpty && !clip.IsEmpty)
                {
                    dc.PushClip(new RectangleGeometry(clip));
                    if (grouping)
                    {
                        dc.PushOpacity(0.23);
                        dc.DrawRoundedRectangle(accent, null, guide, radius, radius);
                        dc.Pop();
                    }
                    dc.DrawRoundedRectangle(null, outline, guide, radius, radius);
                    dc.Pop();
                }
                var shadow = Avatar;
                shadow.Offset(0, 4);
                dc.PushOpacity(0.65);
                dc.DrawRoundedRectangle(Brushes.Black, null, shadow, radius, radius);
                dc.Pop();
                if (removing)
                {
                    var removeText = new FormattedText(label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                        new Typeface("Segoe UI Semibold"), 13, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
                    dc.DrawRoundedRectangle(Brushes.Black, removalOutline, Avatar, 7, 7);
                    dc.DrawText(removeText, new Point(Avatar.X + (Avatar.Width - removeText.Width) / 2,
                        Avatar.Y + (Avatar.Height - removeText.Height) / 2));
                }
                else
                {
                    dc.PushOpacity(0.93);
                    dc.DrawImage(image, Avatar);
                    dc.Pop();
                    dc.DrawRoundedRectangle(null, outline, Avatar, radius, radius);
                }
                if (timing != null)
                {
                    double leftEdge = Math.Max(8, RenderSize.Width - timing.Width - 26);
                    var meter = new Rect(leftEdge, 8, timing.Width + 16, timing.Height + 12);
                    dc.DrawRoundedRectangle(Brushes.Black, outline, meter, 6, 6);
                    dc.DrawText(timing, new Point(meter.Left + 8, meter.Top + 6));
                }
                if (label == null || removing) return;
                var text = new FormattedText(label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI Semibold"), 13, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip)
                    { MaxTextWidth = Math.Max(70, Math.Min(240, RenderSize.Width - 24)), Trimming = TextTrimming.CharacterEllipsis };
                double width = text.Width + 18;
                double left = Math.Max(0, Math.Min(Avatar.X, RenderSize.Width - width));
                double top = Avatar.Top > text.Height + 12 ? Avatar.Top - text.Height - 13 : Avatar.Bottom + 5;
                var badge = new Rect(left, top, width, text.Height + 8);
                dc.DrawRoundedRectangle(Brushes.Black, outline, badge, 5, 5);
                dc.DrawText(text, new Point(left + 9, top + 4));
            }
        }
    }
}
