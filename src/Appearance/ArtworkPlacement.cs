using System;
using System.Runtime.Serialization;
using System.Windows;
using System.Windows.Media;

namespace GameShelf
{
    [DataContract]
    public struct ArtworkPlacement
    {
        [DataMember] internal double Zoom;
        [DataMember] internal double X;
        [DataMember] internal double Y;

        internal static ArtworkPlacement Default => new ArtworkPlacement { Zoom = 1, X = .5, Y = .5 };
        internal bool IsDefault => Zoom == 1 && X == .5 && Y == .5;

        internal ArtworkPlacement Normalize() => new ArtworkPlacement {
            Zoom = Clamp(Zoom, 1, 3, 1), X = Clamp(X, 0, 1, .5), Y = Clamp(Y, 0, 1, .5)
        };

        internal Rect Frame(Size source, Size viewport, Stretch fit)
        {
            var frame = Normalize();
            double width = 1, height = 1;
            if (fit == Stretch.UniformToFill && source.Width > 0 && source.Height > 0 &&
                viewport.Width > 0 && viewport.Height > 0)
            {
                double ratio = (viewport.Width / viewport.Height) / (source.Width / source.Height);
                width = Math.Min(1, ratio);
                height = Math.Min(1, 1 / ratio);
            }
            width /= frame.Zoom;
            height /= frame.Zoom;
            return new Rect((1 - width) * frame.X, (1 - height) * frame.Y, width, height);
        }

        internal ArtworkPlacement Pan(Vector movement, Size source, Size viewport, Stretch fit)
        {
            if (source.Width <= 0 || source.Height <= 0 || viewport.Width <= 0 || viewport.Height <= 0) return this;

            var frame = Frame(source, viewport, fit);
            double width = viewport.Width, height = viewport.Height;
            if (fit == Stretch.Uniform)
            {
                double croppedWidth = source.Width * frame.Width;
                double croppedHeight = source.Height * frame.Height;
                double scale = Math.Min(width / croppedWidth, height / croppedHeight);
                width = croppedWidth * scale;
                height = croppedHeight * scale;
            }

            var placement = this;
            if (frame.Width < 1) placement.X -= movement.X * frame.Width / (width * (1 - frame.Width));
            if (frame.Height < 1) placement.Y -= movement.Y * frame.Height / (height * (1 - frame.Height));
            return placement.Normalize();
        }

        private static double Clamp(double value, double min, double max, double fallback) =>
            double.IsNaN(value) || double.IsInfinity(value) ? fallback : Math.Max(min, Math.Min(max, value));
    }
}
