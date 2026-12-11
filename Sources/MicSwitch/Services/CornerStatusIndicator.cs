using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using MicSwitch.MainWindow.Models;
using MicSwitch.Modularity;
using PoeShared.Scaffolding;

namespace MicSwitch.Services
{
    /// <summary>
    ///     Compact always-on-top status icon pinned to the top-left corner of the desktop.
    ///     It is a single microphone silhouette: the volume percentage is shown inside the body
    ///     and green fill rises from the bottom as the input level grows. When unlocked it can
    ///     be dragged with the left mouse button; when locked it is click-through.
    /// </summary>
    internal sealed class CornerStatusIndicator : IDisposable
    {
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;

        private const double DefaultSize = 52;
        private const double MinSize = 36;
        private const double MaxSize = 96;
        private const double VisualSize = 48;

        private static readonly IFluentLog Log = typeof(CornerStatusIndicator).PrepareLogger();

        private readonly IImageProvider imageProvider;
        private readonly IConfigProvider<MicSwitchConfig> configProvider;
        private readonly MicrophoneUsageMonitor usageMonitor = new();
        private readonly MicrophoneLevelMonitor levelMonitor;
        private readonly MicrophoneLevelVisual levelVisual;
        private readonly Viewbox visualHost;
        private readonly Grid content;
        private readonly Window window;
        private readonly IntPtr handle;
        private readonly DispatcherTimer timer;
        private readonly DispatcherTimer positionSaveTimer;

        private double currentSize;
        private bool locked;
        private bool isDragging;
        private Point dragStartScreen;
        private double dragStartLeft;
        private double dragStartTop;

        public CornerStatusIndicator(IImageProvider imageProvider, IConfigProvider<MicSwitchConfig> configProvider)
        {
            this.imageProvider = imageProvider;
            this.configProvider = configProvider;

            var config = configProvider.ActualConfig;
            currentSize = NormalizeSize(config.CornerIndicatorSize);
            locked = config.CornerIndicatorLocked;

            levelVisual = new MicrophoneLevelVisual
            {
                Width = VisualSize,
                Height = VisualSize,
                IsHitTestVisible = false,
                Effect = new DropShadowEffect
                {
                    BlurRadius = 9,
                    ShadowDepth = 0,
                    Opacity = 0.45,
                    Color = Colors.Black
                }
            };

            visualHost = new Viewbox
            {
                Child = levelVisual,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Width = currentSize,
                Height = currentSize,
                IsHitTestVisible = false
            };

            content = new Grid
            {
                Width = currentSize,
                Height = currentSize,
                Background = Brushes.Transparent,
                IsHitTestVisible = !locked,
                Cursor = locked ? Cursors.Arrow : Cursors.SizeAll
            };
            content.Children.Add(visualHost);
            content.MouseLeftButtonDown += Content_MouseLeftButtonDown;
            content.MouseMove += Content_MouseMove;
            content.MouseLeftButtonUp += Content_MouseLeftButtonUp;
            content.LostMouseCapture += Content_LostMouseCapture;

            var position = ResolvePosition(config);
            window = new Window
            {
                Content = content,
                Width = currentSize,
                Height = currentSize,
                Left = position.X,
                Top = position.Y,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                Topmost = true,
                ShowInTaskbar = false,
                ShowActivated = false,
                ResizeMode = ResizeMode.NoResize,
                Focusable = false,
                IsHitTestVisible = !locked,
                Visibility = Visibility.Hidden,
                Title = "MicSwitch status"
            };
            window.PreviewMouseLeftButtonUp += Content_MouseLeftButtonUp;
            window.LostMouseCapture += Content_LostMouseCapture;

            // Create the native window up-front so click-through/no-activate styles can be applied
            // without ever flashing it on screen.
            handle = new WindowInteropHelper(window).EnsureHandle();
            ApplyOverlayStyles(handle, locked);

            timer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(200)
            };
            timer.Tick += (_, _) => Refresh();
            timer.Start();

            positionSaveTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(250)
            };
            positionSaveTimer.Tick += (_, _) => SavePosition();

            levelMonitor = new MicrophoneLevelMonitor(() => configProvider.ActualConfig.MicrophoneLineId.LineId);
            levelMonitor.LevelUpdated += (_, sample) => UpdateLevel(sample);
            levelMonitor.Start();

            Refresh();
            Log.Debug(() => $"Corner microphone status initialized, size: {currentSize}, position: {position}, locked: {locked}");
        }

        public void Dispose()
        {
            timer.Stop();
            positionSaveTimer.Stop();
            usageMonitor.Dispose();
            levelMonitor.Dispose();

            if (window.Dispatcher.CheckAccess())
            {
                window.Close();
            }
            else
            {
                window.Dispatcher.Invoke(window.Close);
            }
        }

        private void UpdateLevel(MicrophoneLevelSample sample)
        {
            levelVisual.Level = sample.Level;
        }

        private void Refresh()
        {
            try
            {
                var config = configProvider.ActualConfig;
                var icon = imageProvider.MicrophoneImage;

                var size = NormalizeSize(config.CornerIndicatorSize);
                if (Math.Abs(size - currentSize) > 0.1)
                {
                    ApplySize(size);
                }

                if (config.CornerIndicatorLocked != locked)
                {
                    ApplyLocked(config.CornerIndicatorLocked);
                }

                bool muted;
                try
                {
                    muted = imageProvider.MicrophoneDeviceController?.Mute == true;
                }
                catch
                {
                    // Device controller can be reconnecting; keep the last visual state.
                    muted = levelVisual.IsMuted;
                }

                if (levelVisual.IsMuted != muted)
                {
                    levelVisual.IsMuted = muted;
                }

                // When unlocked, keep the icon visible even without a capturing application so
                // that the user can find and move it. Locking it restores the normal visibility rule.
                var shouldShow = config.CornerIndicatorEnabled
                                 && icon != null
                                 && (!config.CornerIndicatorLocked
                                     || !config.CornerIndicatorOnlyWhenInUse
                                     || usageMonitor.IsMicrophoneInUse);

                levelMonitor.SetPaused(!shouldShow);

                var opacity = NormalizeOpacity(config.CornerIndicatorOpacity);
                if (Math.Abs(window.Opacity - opacity) > 0.01)
                {
                    window.Opacity = opacity;
                }

                var targetVisibility = shouldShow ? Visibility.Visible : Visibility.Hidden;
                if (window.Visibility != targetVisibility)
                {
                    window.Visibility = targetVisibility;
                }
            }
            catch (Exception e)
            {
                Log.Warn("Failed to refresh corner microphone status", e);
            }
        }

        private void ApplySize(double size)
        {
            currentSize = size;
            visualHost.Width = size;
            visualHost.Height = size;
            content.Width = size;
            content.Height = size;
            window.Width = size;
            window.Height = size;

            if (!isDragging)
            {
                var position = ResolvePosition(configProvider.ActualConfig);
                window.Left = position.X;
                window.Top = position.Y;
            }
        }

        private void ApplyLocked(bool value)
        {
            if (locked == value)
            {
                return;
            }

            locked = value;
            if (locked && isDragging)
            {
                EndDrag(savePosition: true);
            }

            content.IsHitTestVisible = !locked;
            content.Cursor = locked ? Cursors.Arrow : Cursors.SizeAll;
            window.IsHitTestVisible = !locked;
            ApplyOverlayStyles(handle, locked);
        }

        private Point ResolvePosition(MicSwitchConfig config)
        {
            var fallback = NormalizeMargin(config.CornerIndicatorMargin);
            var x = NormalizeCoordinate(config.CornerIndicatorX, fallback);
            var y = NormalizeCoordinate(config.CornerIndicatorY, fallback);
            return ClampPosition(x, y);
        }

        private Point ClampPosition(double x, double y)
        {
            var left = SystemParameters.VirtualScreenLeft;
            var top = SystemParameters.VirtualScreenTop;
            var right = left + SystemParameters.VirtualScreenWidth;
            var bottom = top + SystemParameters.VirtualScreenHeight;

            return new Point(
                Math.Clamp(x, left, Math.Max(left, right - currentSize)),
                Math.Clamp(y, top, Math.Max(top, bottom - currentSize)));
        }

        private void Content_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (locked || e.ChangedButton != MouseButton.Left)
            {
                return;
            }

            isDragging = true;
            dragStartScreen = content.PointToScreen(e.GetPosition(content));
            dragStartLeft = window.Left;
            dragStartTop = window.Top;
            content.CaptureMouse();
            e.Handled = true;
        }

        private void Content_MouseMove(object sender, MouseEventArgs e)
        {
            if (!isDragging)
            {
                return;
            }

            var screen = content.PointToScreen(e.GetPosition(content));
            var dpi = VisualTreeHelper.GetDpi(window);
            var position = ClampPosition(
                dragStartLeft + (screen.X - dragStartScreen.X) / dpi.DpiScaleX,
                dragStartTop + (screen.Y - dragStartScreen.Y) / dpi.DpiScaleY);

            window.Left = position.X;
            window.Top = position.Y;
            e.Handled = true;
        }

        private void SchedulePositionSave()
        {
            positionSaveTimer.Stop();
            positionSaveTimer.Start();
        }

        private void SavePosition()
        {
            positionSaveTimer.Stop();
            try
            {
                var config = configProvider.ActualConfig.CloneJson();
                config.CornerIndicatorX = window.Left;
                config.CornerIndicatorY = window.Top;
                configProvider.Save(config);
            }
            catch (Exception ex)
            {
                Log.Warn("Failed to save corner microphone status position", ex);
            }
        }

        private void Content_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!isDragging)
            {
                return;
            }

            EndDrag(savePosition: true);
            e.Handled = true;
        }

        private void Content_LostMouseCapture(object sender, MouseEventArgs e)
        {
            if (isDragging)
            {
                EndDrag(savePosition: true);
            }
        }

        private void EndDrag(bool savePosition)
        {
            if (!isDragging)
            {
                return;
            }

            isDragging = false;
            if (content.IsMouseCaptured)
            {
                content.ReleaseMouseCapture();
            }

            if (!savePosition)
            {
                return;
            }

            SavePosition();
        }

        private static double NormalizeSize(double size)
        {
            if (double.IsNaN(size) || double.IsInfinity(size))
            {
                return DefaultSize;
            }

            return Math.Clamp(size, MinSize, MaxSize);
        }

        private static double NormalizeMargin(double margin)
        {
            if (double.IsNaN(margin) || double.IsInfinity(margin) || margin < 0)
            {
                return 12;
            }

            return Math.Min(margin, 200);
        }

        private static double NormalizeCoordinate(double? coordinate, double fallback)
        {
            if (coordinate.HasValue && !double.IsNaN(coordinate.Value) && !double.IsInfinity(coordinate.Value))
            {
                return coordinate.Value;
            }

            return fallback;
        }

        private static double NormalizeOpacity(double opacity)
        {
            if (double.IsNaN(opacity) || double.IsInfinity(opacity))
            {
                return 1.0;
            }

            return Math.Clamp(opacity, 0.2, 1.0);
        }

        private static void ApplyOverlayStyles(IntPtr handle, bool locked)
        {
            var extendedStyle = GetWindowLong(handle, GWL_EXSTYLE);
            extendedStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            if (locked)
            {
                extendedStyle |= WS_EX_TRANSPARENT;
            }
            else
            {
                extendedStyle &= ~WS_EX_TRANSPARENT;
            }

            SetWindowLong(handle, GWL_EXSTYLE, extendedStyle);
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
    }
}
