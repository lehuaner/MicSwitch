using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Input;
using MicSwitch.MainWindow.Models;
using MicSwitch.Modularity;
using PoeShared.UI;
using PInvoke;

namespace MicSwitch.Services
{
    internal sealed class ComplexHotkeyTracker : DisposableReactiveObject, IComplexHotkeyTracker
    {
        private static readonly IFluentLog Log = typeof(ComplexHotkeyTracker).PrepareLogger();
        private static readonly Process CurrentProcess = Process.GetCurrentProcess();

        private readonly IHotkeyConverter hotkeyConverter;
        private readonly IConfigProvider<MicSwitchHotkeyConfig> configProvider;
        private readonly IHotkeyTracker hotkeyTracker;
        private HookForm hookForm;
        private HotkeyConfig pendingHotkeyConfig = HotkeyConfig.Empty;
        private MuteMode pendingMuteMode = MuteMode.ToggleMute;
        private volatile bool hookFormReady;

        public ComplexHotkeyTracker(
            [NotNull] IHotkeyConverter hotkeyConverter,
            [NotNull] IConfigProvider<MicSwitchHotkeyConfig> configProvider,
            [NotNull] IFactory<IHotkeyTracker> hotkeyTrackerFactory)
        {
            this.hotkeyConverter = hotkeyConverter;
            this.configProvider = configProvider;
            this.hotkeyTracker = hotkeyTrackerFactory.Create();
            Log.Debug($"Scheduling HotkeyTracker initialization using background scheduler");
            this.RaiseWhenSourceValue(x => x.IsActive, hotkeyTracker, x => x.IsActive).AddTo(Anchors);
            
            var bgThread = new Thread(x => Initialize())
            {
                IsBackground = true, 
                ApartmentState = ApartmentState.STA, 
                Name = "HotkeyTracker"
            };
            bgThread.Start();
        }

        public bool IsActive => hotkeyTracker.IsActive;

        public event EventHandler HotkeyPressed;

        private void Initialize()
        {
            Log.Debug($"Initializing HotkeyTracker");

            configProvider.WhenChanged
                .Select(x => new { Hotkey = x.Hotkey ?? HotkeyConfig.Empty, x.MuteMode, x.Hotkey?.IgnoreModifiers })
                .SubscribeSafe(
                    config =>
                    {
                        pendingHotkeyConfig = config.Hotkey;
                        pendingMuteMode = config.MuteMode;
                        hotkeyTracker.IgnoreModifiers = config.IgnoreModifiers ?? false;
                        ApplyHotkeyConfig(config.Hotkey, config.MuteMode);
                    }, Log.HandleUiException)
                .AddTo(Anchors);

            try
            {
                Log.Debug($"Creating form for hooking keyboard and mouse events, process main window: {CurrentProcess.MainWindowTitle} {CurrentProcess.MainWindowHandle}");
                hookForm = new HookForm();
                hookForm.HotkeyPressed += (_, _) => HotkeyPressed?.Invoke(this, EventArgs.Empty);
                hookForm.Loaded += (_, _) =>
                {
                    hookFormReady = true;
                    ApplyHotkeyConfig(pendingHotkeyConfig, pendingMuteMode);
                };
                Log.Debug($"Running message loop in hook form");
                var result = hookForm.ShowDialog();
                Log.Debug($"Message loop terminated gracefully, dialog result: {result}");
            }
            catch (Exception e)
            {
                Log.HandleUiException(new ApplicationException("Exception occurred in Complex Hotkey message loop", e));
            }
            finally
            {
                hookFormReady = false;
                UnregisterNativeHotkey();
                Log.Debug($"Hook form thread terminated");
            }
        }

        private void ApplyHotkeyConfig(HotkeyConfig config, MuteMode muteMode)
        {
            var primary = ConvertHotkey(config.Key);
            var alternative = ConvertHotkey(config.AlternativeKey);

            hotkeyTracker.HotkeyMode = muteMode == MuteMode.PushToMute || muteMode == MuteMode.PushToTalk
                ? HotkeyMode.Hold
                : HotkeyMode.Click;
            hotkeyTracker.SuppressKey = config.Suppress;

            if (TryRegisterNativeHotkey(primary, muteMode))
            {
                // The native registration is exclusive and consumes the key. Do not also
                // register the same combination with the low-level hook, otherwise one
                // key press would toggle the microphone twice.
                hotkeyTracker.Clear();
                return;
            }

            UnregisterNativeHotkey();
            hotkeyTracker.Clear();
            try
            {
                if (primary != null)
                {
                    hotkeyTracker.Add(primary);
                }

                if (alternative != null)
                {
                    hotkeyTracker.Add(alternative);
                }
            }
            catch (Exception e)
            {
                Log.Error($"Failed to parse config hotkeys: {config}", e);
            }
        }

        private bool TryRegisterNativeHotkey(HotkeyGesture primary, MuteMode muteMode)
        {
            if (hookForm == null || !hookFormReady || muteMode != MuteMode.ToggleMute || primary == null || !primary.IsKeyboard)
            {
                return false;
            }

            try
            {
                return hookForm.Dispatcher.CheckAccess()
                    ? hookForm.TryRegisterHotkey(primary)
                    : hookForm.Dispatcher.Invoke(() => hookForm.TryRegisterHotkey(primary));
            }
            catch (Exception e)
            {
                Log.Warn("Failed to register native hotkey", e);
                return false;
            }
        }

        private void UnregisterNativeHotkey()
        {
            var form = hookForm;
            if (form == null || !hookFormReady)
            {
                return;
            }

            try
            {
                if (form.Dispatcher.CheckAccess())
                {
                    form.UnregisterHotkey();
                }
                else
                {
                    form.Dispatcher.BeginInvoke(new Action(form.UnregisterHotkey));
                }
            }
            catch (Exception e)
            {
                Log.Warn("Failed to unregister native hotkey", e);
            }
        }

        private HotkeyGesture ConvertHotkey(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || string.Equals(value, "None", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            try
            {
                var gesture = hotkeyConverter.ConvertFromString(value);
                return gesture == null || gesture.IsEmpty ? null : gesture;
            }
            catch (Exception e)
            {
                Log.Error($"Failed to parse hotkey '{value}'", e);
                return null;
            }
        }

        private sealed class HookForm : Window
        {
            private const int WM_HOTKEY = 0x0312;
            private const int HotkeyId = 0x4D53;
            private const int HWND_MESSAGE = -3;
            private const uint MOD_ALT = 0x0001;
            private const uint MOD_CONTROL = 0x0002;
            private const uint MOD_SHIFT = 0x0004;
            private const uint MOD_WIN = 0x0008;
            private const uint MOD_NOREPEAT = 0x4000;

            private readonly CompositeDisposable anchors = new CompositeDisposable();
            private HwndSource hwndSource;

            public HookForm()
            {
                var assembly = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
                Title = $"{assembly.GetName().Name} {assembly.GetName().Version} {nameof(HookForm)}";
                ShowInTaskbar = false;
                WindowStyle = WindowStyle.None;
                ResizeMode = ResizeMode.NoResize;
                Width = 0;
                Height = 0;
                this.Loaded += OnLoaded;
                Log.Info("HookForm created");

                this.LogWndProc("HookForm").AddTo(anchors);
            }

            public event EventHandler HotkeyPressed;

            public bool TryRegisterHotkey(HotkeyGesture gesture)
            {
                if (gesture == null || !gesture.IsKeyboard)
                {
                    return false;
                }

                var handle = new WindowInteropHelper(this).EnsureHandle();
                if (handle == IntPtr.Zero)
                {
                    return false;
                }

                EnsureHook(handle);
                UnregisterHotkey();

                var modifiers = 0u;
                if ((gesture.ModifierKeys & ModifierKeys.Alt) == ModifierKeys.Alt)
                {
                    modifiers |= MOD_ALT;
                }
                if ((gesture.ModifierKeys & ModifierKeys.Control) == ModifierKeys.Control)
                {
                    modifiers |= MOD_CONTROL;
                }
                if ((gesture.ModifierKeys & ModifierKeys.Shift) == ModifierKeys.Shift)
                {
                    modifiers |= MOD_SHIFT;
                }
                if ((gesture.ModifierKeys & ModifierKeys.Windows) == ModifierKeys.Windows)
                {
                    modifiers |= MOD_WIN;
                }

                var virtualKey = KeyInterop.VirtualKeyFromKey(gesture.Key);
                if (virtualKey == 0)
                {
                    return false;
                }

                if (!RegisterHotKey(handle, HotkeyId, modifiers | MOD_NOREPEAT, (uint)virtualKey))
                {
                    Log.Warn($"Failed to register native hotkey {gesture}, error: {Marshal.GetLastWin32Error()}");
                    return false;
                }

                Log.Info($"Registered native hotkey {gesture}");
                return true;
            }

            public void UnregisterHotkey()
            {
                var source = hwndSource;
                if (source != null)
                {
                    UnregisterHotKey(source.Handle, HotkeyId);
                }
            }

            private void OnLoaded(object sender, RoutedEventArgs e)
            {
                this.Loaded -= OnLoaded;

                Log.Info("HookForm loaded, applying style...");
                var hwnd = new WindowInteropHelper(this).EnsureHandle();
                Log.Debug($"HookForm handle: {hwnd.ToHexadecimal()}");
                UnsafeNative.HideSystemMenu(hwnd);
                UnsafeNative.SetWindowExTransparent(hwnd);
                UnsafeNative.SetWindowRgn(hwnd, Rectangle.Empty);
                Log.Info("HookForm successfully initialized");
            }

            protected override void OnClosed(EventArgs e)
            {
                UnregisterHotkey();
                if (hwndSource != null)
                {
                    hwndSource.RemoveHook(WndProc);
                    hwndSource = null;
                }
                base.OnClosed(e);
                anchors.Dispose();
            }
            
            protected override void OnSourceInitialized(EventArgs e)
            {
                base.OnSourceInitialized(e);
                if (PresentationSource.FromVisual(this) is HwndSource source)
                {
                    EnsureHook(source.Handle);
                    User32.SetParent(source.Handle, (IntPtr)HWND_MESSAGE);
                }
            }

            private void EnsureHook(IntPtr handle)
            {
                if (hwndSource != null)
                {
                    return;
                }

                var source = HwndSource.FromHwnd(handle);
                if (source != null)
                {
                    hwndSource = source;
                    source.AddHook(WndProc);
                }
            }

            private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
            {
                if (msg == WM_HOTKEY && wParam.ToInt32() == HotkeyId)
                {
                    Log.Info("Native hotkey pressed");
                    HotkeyPressed?.Invoke(this, EventArgs.Empty);
                    handled = true;
                }

                return IntPtr.Zero;
            }

            [DllImport("user32.dll", SetLastError = true)]
            private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

            [DllImport("user32.dll", SetLastError = true)]
            private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        }
    }
}
