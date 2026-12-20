using System;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace GameShelf
{
    public sealed class LibraryScrollViewer : ScrollViewer
    {
        private bool scrolling;
        private bool horizontal;
        private double target;

        protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
        {
            base.OnPreviewMouseWheel(e);
            bool across = ScrollableHeight <= 0 && ScrollableWidth > 0;
            if (ScrollableHeight <= 0 && !across) return;
            StartScroll(-e.Delta * 0.73, across);
            e.Handled = true;
        }

        internal void ScrollByHorizontal(double distance) => StartScroll(distance, true);

        private void StartScroll(double distance, bool across)
        {
            if (scrolling && horizontal != across) Stop();
            horizontal = across;
            double extent = across ? ScrollableWidth : ScrollableHeight;
            double offset = across ? HorizontalOffset : VerticalOffset;
            target = Math.Max(0, Math.Min(extent, (scrolling ? target : offset) + distance));
            if (!scrolling)
            {
                scrolling = true;
                CompositionTarget.Rendering += Animate;
                Unloaded += StopOnUnload;
            }
        }

        protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
        {
            Stop();
            base.OnPreviewMouseDown(e);
        }

        private void Animate(object sender, EventArgs e)
        {
            target = Math.Min(target, horizontal ? ScrollableWidth : ScrollableHeight);
            double offset = horizontal ? HorizontalOffset : VerticalOffset;
            double difference = target - offset;
            if (Math.Abs(difference) < 1)
            {
                ScrollToOffset(target);
                Stop();
            }
            else ScrollToOffset(offset + difference * 0.24);
        }

        private void ScrollToOffset(double offset)
        {
            if (horizontal) ScrollToHorizontalOffset(offset);
            else ScrollToVerticalOffset(offset);
        }

        private void StopOnUnload(object sender, System.Windows.RoutedEventArgs e) { Stop(); }

        private void Stop()
        {
            if (!scrolling) return;
            scrolling = false;
            CompositionTarget.Rendering -= Animate;
            Unloaded -= StopOnUnload;
        }
    }
}
