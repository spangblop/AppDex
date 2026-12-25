using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace GameShelf
{
    internal enum TilePreviewPart { Shape, Artwork, Details, Text }

    internal sealed class TileAppearancePreview : Border
    {
        private readonly Canvas stage = new Canvas { ClipToBounds = true };
        private readonly Button tile = new Button { IsHitTestVisible = false, Focusable = false };
        private readonly Border hitArea = new Border { Background = Brushes.Transparent, Cursor = Cursors.Hand };
        private readonly Thumb grip = new Thumb { Width = 25, Height = 25, Focusable = true, Cursor = Cursors.SizeNWSE };
        private readonly TextBlock dimensions = new TextBlock { FontWeight = FontWeights.SemiBold };
        private readonly ScaleTransform scale = new ScaleTransform(1, 1);
        private readonly AppearanceHighlight highlight = new AppearanceHighlight();
        private AppearanceOptions options;
        private AppearanceTarget highlighted;
        private int layout = -1;
        private Point dragPoint, dragTileOrigin;
        private Size dragSize, previewSize;
        private Point? pendingPointer;
        private double dragScale;

        internal event Action<TilePreviewPart> PartSelected;
        internal event Action<double, double> Resized;
        internal event Action ResizePreviewChanged;
        internal event Action ResizeFinished;
        internal double EditableWidth => dragScale > 0 ? previewSize.Width : options.TileShapeWidth;
        internal double EditableHeight => dragScale > 0 ? previewSize.Height : options.Height;
        internal string WidthLabel => options.Columns == 0 ? "Width" : "Width limit";

        internal TileAppearancePreview()
        {
            SetResourceReference(StyleProperty, "SettingsCard");
            Margin = new Thickness(0, 0, 0, 10);
            AutomationProperties.SetName(stage, "Interactive tile preview");
            AutomationProperties.SetName(grip, "Resize preview tile");
            AutomationProperties.SetHelpText(grip, "Drag to resize. Arrow keys change width or height. Hold Shift for a larger step.");
            grip.ToolTip = "Resize the tile";
            grip.SetResourceReference(StyleProperty, "AppearanceResizeGrip");
            dimensions.SetResourceReference(TextBlock.ForegroundProperty, "AppAccentText");
            var label = new TextBlock { Text = "Tile preview", FontWeight = FontWeights.SemiBold };
            DockPanel.SetDock(dimensions, Dock.Right);
            var header = new DockPanel { Children = { dimensions, label } };

            var example = Game.Library().First(game => game.Id == "bedrock");
            example.UpdateStatistics(8, TimeSpan.FromMinutes(385).Ticks, false);
            tile.DataContext = example;
            tile.RenderTransform = scale;
            KeyboardNavigation.SetTabNavigation(tile, KeyboardNavigationMode.None);
            KeyboardNavigation.SetDirectionalNavigation(tile, KeyboardNavigationMode.None);
            stage.SetResourceReference(BackgroundProperty, "AppPanel");
            stage.Children.Add(tile);
            stage.Children.Add(hitArea);
            stage.Children.Add(grip);
            stage.Children.Add(highlight);

            var viewport = new Border { Child = stage, ClipToBounds = true, Margin = new Thickness(0, 7, 0, 6) };
            viewport.SetResourceReference(CornerRadiusProperty, "AppControlCorner");
            var hint = new TextBlock { Text = "Drag the corner to resize. Click artwork or text to edit it.", TextWrapping = TextWrapping.Wrap };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "AppMuted");
            Child = new StackPanel { Children = { header, viewport, hint } };
            stage.Height = 166;
            stage.SizeChanged += delegate { LayoutTile(); };
            hitArea.MouseLeftButtonDown += SelectPart;
            grip.DragStarted += BeginResize;
            grip.DragDelta += ResizeFromPointer;
            grip.DragCompleted += FinishResize;
            grip.PreviewKeyDown += ResizeFromKeyboard;
            Unloaded += delegate { EndResize(canceled: true); };
        }

        internal void SetAvailableHeight(double editorHeight)
        {
            stage.Height = Math.Max(76, Math.Min(158, editorHeight * .28));
        }

        internal void Reflect(AppearanceOptions appearance)
        {
            options = appearance;
            if (layout != options.Layout)
            {
                layout = options.Layout;
                tile.Tag = AppAppearance.LayoutTag(layout);
                tile.SetResourceReference(StyleProperty, AppAppearance.Card(layout));
            }
            UpdateDimensions();
        }

        private void UpdateDimensions()
        {
            dimensions.Text = EditableWidth.ToString("0") + " × " + EditableHeight.ToString("0");
            LayoutTile();
        }

        private void LayoutTile()
        {
            if (options == null || stage.ActualWidth <= 32 || stage.ActualHeight <= 32) return;
            double width = EditableWidth;
            double height = EditableHeight;
            double fit = Math.Min(1.14, Math.Min((stage.ActualWidth - 32) / width, (stage.ActualHeight - 25) / height));
            double zoom = dragScale > 0 ? Math.Min(dragScale, fit) : fit;
            double renderedWidth = width * zoom, renderedHeight = height * zoom;
            var center = new Point((stage.ActualWidth - renderedWidth) / 2, (stage.ActualHeight - renderedHeight) / 2);
            if (dragScale > 0)
            {
                center.X = Math.Min(dragTileOrigin.X, stage.ActualWidth - renderedWidth - 13);
                center.Y = Math.Min(dragTileOrigin.Y, stage.ActualHeight - renderedHeight - 13);
            }
            tile.Width = width;
            tile.Height = height;
            scale.ScaleX = scale.ScaleY = zoom;
            Canvas.SetLeft(tile, center.X);
            Canvas.SetTop(tile, center.Y);
            hitArea.Width = renderedWidth;
            hitArea.Height = renderedHeight;
            Canvas.SetLeft(hitArea, center.X);
            Canvas.SetTop(hitArea, center.Y);
            Canvas.SetLeft(grip, center.X + renderedWidth - grip.Width / 2);
            Canvas.SetTop(grip, center.Y + renderedHeight - grip.Height / 2 - 1);
            highlight.Width = stage.ActualWidth;
            highlight.Height = stage.ActualHeight;
            ShowHighlight(highlighted);
        }

        private void SelectPart(object sender, MouseButtonEventArgs e)
        {
            Point pointer = e.GetPosition(stage);
            Point local = e.GetPosition(hitArea);
            TilePreviewPart part = TilePreviewPart.Artwork;
            if (local.X <= 10 && (local.Y <= 12 || local.Y >= hitArea.ActualHeight - 12))
                part = TilePreviewPart.Shape;
            else if (Contains("TileTitle", pointer) || Contains("TileDetails", pointer))
                part = TilePreviewPart.Text;
            else if (Contains("TileSource", pointer) || Contains("PlayButton", pointer) || Contains("EditButton", pointer))
                part = TilePreviewPart.Details;
            PartSelected?.Invoke(part);
            e.Handled = true;
        }

        private FrameworkElement TilePart(string name) => tile.Template?.FindName(name, tile) as FrameworkElement;

        private bool Contains(string name, Point pointer)
        {
            var part = TilePart(name);
            return part != null && part.IsVisible &&
                part.TransformToAncestor(stage).TransformBounds(new Rect(part.RenderSize)).Contains(pointer);
        }

        private void BeginResize(object sender, DragStartedEventArgs e)
        {
            dragPoint = Mouse.GetPosition(stage);
            dragTileOrigin = new Point(Canvas.GetLeft(tile), Canvas.GetTop(tile));
            dragSize = previewSize = new Size(options.TileShapeWidth, options.Height);
            dragScale = scale.ScaleX;
        }

        private void ResizeFromPointer(object sender, DragDeltaEventArgs e)
        {
            if (dragScale <= 0) return;
            bool needsRender = !pendingPointer.HasValue;
            pendingPointer = Mouse.GetPosition(stage);
            if (needsRender) CompositionTarget.Rendering += RenderResize;
        }

        private Size DragSizeAt(Point pointer)
        {
            Vector distance = pointer - dragPoint;
            return options.SnapTileSize(dragSize.Width + distance.X / dragScale, dragSize.Height + distance.Y / dragScale);
        }

        private void RenderResize(object sender, EventArgs e)
        {
            CompositionTarget.Rendering -= RenderResize;
            if (!pendingPointer.HasValue) return;
            var size = DragSizeAt(pendingPointer.Value);
            pendingPointer = null;
            if (size == previewSize) return;
            previewSize = size;
            UpdateDimensions();
            ResizePreviewChanged?.Invoke();
        }

        private void FinishResize(object sender, DragCompletedEventArgs e) => EndResize(e.Canceled);

        private void EndResize(bool canceled)
        {
            if (dragScale <= 0) return;
            CompositionTarget.Rendering -= RenderResize;
            var size = pendingPointer.HasValue && !canceled ? DragSizeAt(pendingPointer.Value) : previewSize;
            pendingPointer = null;
            dragScale = 0;
            if (!canceled && size != dragSize) Resized?.Invoke(size.Width, size.Height);
            UpdateDimensions();
            ResizePreviewChanged?.Invoke();
            ResizeFinished?.Invoke();
        }

        private void ResizeFromKeyboard(object sender, KeyEventArgs e)
        {
            if (dragScale > 0) return;
            double step = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift ? 8 : 1;
            double width = EditableWidth, height = options.Height;
            switch (e.Key)
            {
                case Key.Left: width -= step; break;
                case Key.Right: width += step; break;
                case Key.Up: height -= step; break;
                case Key.Down: height += step; break;
                default: return;
            }
            Resized?.Invoke(width, height);
            e.Handled = true;
        }

        internal bool ShowHighlight(AppearanceTarget target)
        {
            highlighted = target;
            FrameworkElement part = tile;
            var shape = HighlightPart.Frame;
            double radius = options?.TileCorner ?? 0;
            switch (target)
            {
                case AppearanceTarget.TileWidth: shape = HighlightPart.Width; break;
                case AppearanceTarget.TileHeight: shape = HighlightPart.Height; break;
                case AppearanceTarget.TileCorners: shape = HighlightPart.Corners; break;
                case AppearanceTarget.TileOutline: break;
                case AppearanceTarget.HoverGlow: shape = HighlightPart.Halo; break;
                case AppearanceTarget.Transitions:
                case AppearanceTarget.HoverShift: break;
                case AppearanceTarget.TileTitles:
                case AppearanceTarget.ArtworkText: part = TilePart("TileTitle"); radius = 3; break;
                case AppearanceTarget.TileDetails: part = TilePart("TileDetails"); radius = 3; break;
                case AppearanceTarget.Caption: part = TilePart("Caption"); shape = HighlightPart.Area; radius = 3; break;
                case AppearanceTarget.Artwork:
                    part = TilePart("ArtworkSurface"); shape = HighlightPart.Area; break;
                case AppearanceTarget.ArtworkCorners:
                    part = TilePart("ArtworkSurface"); shape = HighlightPart.Corners; radius = options?.ArtworkCorner ?? 0; break;
                case AppearanceTarget.SideArtwork:
                    part = TilePart("ArtworkSurface"); shape = HighlightPart.Width; break;
                default: part = null; break;
            }
            if (part == null || !part.IsVisible || part.ActualWidth <= 0 || part.ActualHeight <= 0 || options == null)
            {
                highlight.Show(Array.Empty<HighlightBox>(), false);
                return false;
            }
            Rect bounds = part.TransformToAncestor(stage).TransformBounds(new Rect(part.RenderSize));
            highlight.Show(new[] { new HighlightBox(bounds, shape, radius * scale.ScaleX, Rect.Empty) }, options.Motion > 0);
            return true;
        }

        internal void PreviewLaunch() => TileLaunchCue.Play(tile, options);
    }
}
