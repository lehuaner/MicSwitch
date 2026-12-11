using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace MicSwitch.Services
{
    /// <summary>
    ///     A compact microphone silhouette whose body fills with green from the bottom as the
    ///     input level rises. The volume percentage is drawn inside the microphone body.
    /// </summary>
    internal sealed class MicrophoneLevelVisual : FrameworkElement
    {
        private const double VisualSize = 48;
        private static readonly Rect BodyRect = new(15, 4, 18, 24);
        private static readonly Brush BodyBackground = new SolidColorBrush(Color.FromArgb(0xF5, 0xF8, 0xFA, 0xFC));
        private static readonly Brush BodyOutline = new SolidColorBrush(Color.FromRgb(0x33, 0x41, 0x55));
        private static readonly Brush MutedOutline = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));
        private static readonly Brush TextBrush = new SolidColorBrush(Color.FromRgb(0x0F, 0x17, 0x2A));
        private static readonly Brush FilledTextBrush = Brushes.White;
        private static readonly Brush GreenFill = new LinearGradientBrush(
            Color.FromRgb(0x86, 0xEF, 0xAC),
            Color.FromRgb(0x16, 0xA3, 0x4A),
            new Point(0, 0),
            new Point(0, 1));

        private double level;
        private bool isMuted;

        public MicrophoneLevelVisual()
        {
            Width = VisualSize;
            Height = VisualSize;
            SnapsToDevicePixels = true;
            UseLayoutRounding = true;
            IsHitTestVisible = false;
        }

        public double Level
        {
            get => level;
            set
            {
                var normalized = double.IsNaN(value) || double.IsInfinity(value) ? 0 : Math.Clamp(value, 0, 1);
                if (Math.Abs(level - normalized) < 0.005)
                {
                    return;
                }

                level = normalized;
                InvalidateVisual();
            }
        }

        public bool IsMuted
        {
            get => isMuted;
            set
            {
                if (isMuted == value)
                {
                    return;
                }

                isMuted = value;
                InvalidateVisual();
            }
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            base.OnRender(drawingContext);

            var centerX = VisualSize / 2;
            var outline = isMuted ? MutedOutline : BodyOutline;
            var outlinePen = new Pen(outline, 2.0);
            outlinePen.Freeze();

            // Body background.
            drawingContext.DrawRoundedRectangle(
                isMuted ? new SolidColorBrush(Color.FromArgb(0xF0, 0xE2, 0xE8, 0xF0)) : BodyBackground,
                null,
                BodyRect,
                BodyRect.Width / 2,
                BodyRect.Width / 2);

            // Green liquid, clipped to the rounded microphone body.
            if (!isMuted && level > 0)
            {
                var fillTop = BodyRect.Bottom - (BodyRect.Height * level);
                drawingContext.PushClip(new RectangleGeometry(BodyRect, BodyRect.Width / 2, BodyRect.Width / 2));
                drawingContext.DrawRectangle(GreenFill, null, new Rect(BodyRect.Left, fillTop, BodyRect.Width, BodyRect.Bottom - fillTop));
                drawingContext.Pop();
            }

            // Body outline.
            drawingContext.DrawRoundedRectangle(null, outlinePen, BodyRect, BodyRect.Width / 2, BodyRect.Width / 2);

            // Stand and base.
            var standPen = new Pen(outline, 2.2)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            standPen.Freeze();

            var stand = new StreamGeometry();
            using (var context = stand.Open())
            {
                context.BeginFigure(new Point(9, 17), false, false);
                context.LineTo(new Point(9, 21), true, false);
                context.BezierTo(new Point(9, 29), new Point(16, 34), new Point(centerX, 34), true, false);
                context.BezierTo(new Point(32, 34), new Point(39, 29), new Point(39, 21), true, false);
                context.LineTo(new Point(39, 17), true, false);
            }
            stand.Freeze();
            drawingContext.DrawGeometry(null, standPen, stand);

            drawingContext.DrawLine(standPen, new Point(centerX, 34), new Point(centerX, 40));
            drawingContext.DrawLine(standPen, new Point(17, 43), new Point(31, 43));

            // Volume number inside the microphone body, white where the green fill covers it.
            var volume = isMuted ? 0 : (int)Math.Round(level * 100);
            var text = volume.ToString(CultureInfo.InvariantCulture);
            var fontSize = text.Length >= 3 ? 8.0 : 9.5;
            var formattedText = new FormattedText(
                text,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
                fontSize,
                TextBrush,
                VisualTreeHelper.GetDpi(this).PixelsPerDip);

            var textX = BodyRect.Left + (BodyRect.Width - formattedText.Width) / 2;
            var textY = BodyRect.Top + (BodyRect.Height - formattedText.Height) / 2;
            drawingContext.DrawText(formattedText, new Point(textX, textY));

            if (!isMuted && level > 0)
            {
                var fillTop = BodyRect.Bottom - (BodyRect.Height * level);
                formattedText.SetForegroundBrush(FilledTextBrush);
                drawingContext.PushClip(new RectangleGeometry(new Rect(BodyRect.Left, fillTop, BodyRect.Width, BodyRect.Bottom - fillTop)));
                drawingContext.DrawText(formattedText, new Point(textX, textY));
                drawingContext.Pop();
            }
        }
    }
}
