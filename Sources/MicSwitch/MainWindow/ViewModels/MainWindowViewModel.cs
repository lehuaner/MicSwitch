using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Windows;
using System.Windows.Input;
using MaterialDesignColors;
using MaterialDesignThemes.Wpf;
using Microsoft.Win32;
using MicSwitch.MainWindow.Models;
using MicSwitch.Modularity;
using MicSwitch.Services;
using PoeShared.Audio.Services;
using Application = System.Windows.Application;
using Size = System.Windows.Size;

#pragma warning disable 1998

namespace MicSwitch.MainWindow.ViewModels
{
    internal class MainWindowViewModel : DisposableReactiveObject, IMainWindowViewModel
    {
        private static readonly IFluentLog Log = typeof(MainWindowViewModel).PrepareLogger();

        private static readonly TimeSpan ConfigThrottlingTimeout = TimeSpan.FromMilliseconds(250);
        private static readonly string ExplorerExecutablePath = Environment.ExpandEnvironmentVariables(@"%WINDIR%\explorer.exe");
        private static readonly Process CurrentProcess = Process.GetCurrentProcess();
        
        private readonly IWindowTracker mainWindowTracker;
        private readonly IConfigProvider<MicSwitchConfig> configProvider;
        private readonly IConfigProvider<MicSwitchOverlayConfig> overlayConfigProvider;
        private readonly IAudioNotificationsManager notificationsManager;
        private readonly IWindowViewController viewController;
        private readonly IRandomNumberGenerator rng;
        private readonly CornerStatusIndicator cornerStatusIndicator;

        private readonly IStartupManager startupManager;
        private readonly IAppArguments appArguments;
        private readonly IApplicationAccessor applicationAccessor;
        private readonly ObservableAsPropertyHelper<TwoStateNotification> audioNotificationSource;
        private readonly string startupTaskName;
        private readonly string executablePath;

        private static readonly Binder<MainWindowViewModel> Binder = new();

        static MainWindowViewModel()
        {
            Binder.Bind(x => x.MicrophoneController.Controller).To(x => x.Overlay.MicrophoneDeviceController);
            Binder.Bind(x => x.OutputController.Controller).To(x => x.Overlay.OutputDeviceController);
            Binder.Bind(x => x.MicrophoneController.Controller).To(x => x.ImageProvider.MicrophoneDeviceController);
            Binder.Bind(x => x.WaveOutDeviceSelector.SelectedItem).To(x => x.notificationsManager.OutputDevice);
        }
        
        public MainWindowViewModel(
            IAppArguments appArguments,
            IApplicationAccessor applicationAccessor,
            IFactory<IStartupManager, StartupManagerArgs> startupManagerFactory,
            IMicSwitchOverlayViewModel overlay,
            IMicrophoneControllerViewModel microphoneController,
            IOutputControllerViewModel outputController,
            IOverlayWindowController overlayWindowController,
            IWaveOutDeviceSelectorViewModel waveOutDeviceSelector,
            IAudioNotificationsManager audioNotificationsManager,
            IFactory<IAudioNotificationSelectorViewModel> audioSelectorFactory,
            [Dependency(WellKnownWindows.MainWindow)] IWindowTracker mainWindowTracker,
            IConfigProvider<MicSwitchConfig> configProvider,
            IConfigProvider<MicSwitchOverlayConfig> overlayConfigProvider,
            IImageProvider imageProvider,
            IErrorMonitorViewModel errorMonitor,
            IAudioNotificationsManager notificationsManager,
            IWindowViewController viewController,
            IRandomNumberGenerator rng,
            [Dependency(WellKnownSchedulers.UI)] IScheduler uiScheduler)
        {
            Title = $"{(appArguments.IsDebugMode ? "[D]" : "")} {appArguments.AppName} v{appArguments.Version}";

            this.appArguments = appArguments;
            this.applicationAccessor = applicationAccessor;
            this.mainWindowTracker = mainWindowTracker;
            this.configProvider = configProvider;
            this.overlayConfigProvider = overlayConfigProvider;
            this.notificationsManager = notificationsManager;
            this.viewController = viewController;
            this.rng = rng;

            MicrophoneController = microphoneController.AddTo(Anchors);
            OutputController = outputController;
            WaveOutDeviceSelector = waveOutDeviceSelector;
            ImageProvider = imageProvider;

            var initialConfig = configProvider.ActualConfig;
            CornerIndicatorEnabled = initialConfig.CornerIndicatorEnabled;
            CornerIndicatorOnlyWhenInUse = initialConfig.CornerIndicatorOnlyWhenInUse;
            CornerIndicatorSize = initialConfig.CornerIndicatorSize;
            CornerIndicatorLocked = initialConfig.CornerIndicatorLocked;
            CornerIndicatorOpacity = initialConfig.CornerIndicatorOpacity;

            cornerStatusIndicator = new CornerStatusIndicator(imageProvider, configProvider).AddTo(Anchors);
            ErrorMonitor = errorMonitor;
            AudioSelectorWhenMuted = audioSelectorFactory.Create().AddTo(Anchors);
            AudioSelectorWhenUnmuted = audioSelectorFactory.Create().AddTo(Anchors);
            WindowState = WindowState.Minimized;
            Overlay = overlay.AddTo(Anchors);

            try
            {
                executablePath = Environment.ProcessPath ?? CurrentProcess.MainModule?.FileName;
                startupTaskName = $"{appArguments.AppName}{(appArguments.IsDebugMode ? "-debug" : string.Empty)}";
                var startupManagerArgs = new StartupManagerArgs
                {
                    UniqueAppName = startupTaskName,
                    ExecutablePath = executablePath,
                    CommandLineArgs = appArguments.StartupArgs,
                    AutostartFlag = appArguments.AutostartFlag
                };
                this.startupManager = startupManagerFactory.Create(startupManagerArgs);
                if (this.startupManager?.IsRegistered == true)
                {
                    StartupShortcutService.Ensure(startupTaskName, executablePath);
                }
                RunAtLoginToggleCommand = CommandWrapper.Create<bool>(RunAtLoginCommandExecuted,  Observable.Return(startupManager?.IsReady ?? false));
            }
            catch (Exception e)
            {
                Log.Warn("Failed to initialize startup manager", e);
            }

            this.RaiseWhenSourceValue(x => x.IsActive, mainWindowTracker, x => x.IsActive, uiScheduler).AddTo(Anchors);
            this.RaiseWhenSourceValue(x => x.RunAtLogin, startupManager, x => x.IsRegistered, uiScheduler).AddTo(Anchors);
            this.RaiseWhenSourceValue(x => x.ShowOverlaySettings, Overlay, x => x.OverlayVisibilityMode).AddTo(Anchors);

            audioNotificationSource = Observable.Merge(
                    AudioSelectorWhenMuted.ObservableForProperty(x => x.SelectedValue, skipInitial: true),
                    AudioSelectorWhenUnmuted.ObservableForProperty(x => x.SelectedValue, skipInitial: true))
                .Select(x => new TwoStateNotification
                {
                    On = AudioSelectorWhenUnmuted.SelectedValue,
                    Off = AudioSelectorWhenMuted.SelectedValue
                })
                .ToProperty(this, x => x.AudioNotification)
                .AddTo(Anchors);

            this.WhenAnyValue(x => x.AudioNotificationVolume)
                .Subscribe(x =>
                {
                    AudioSelectorWhenUnmuted.Volume = AudioSelectorWhenMuted.Volume = x;
                })
                .AddTo(Anchors);
            
            MicrophoneController.ObservableForProperty(x => x.Mute, skipInitial: true)
                .DistinctUntilChanged()
                .Where(x => !MicrophoneController.DeviceId.IsEmpty)
                .Select(isMuted => isMuted.Value switch
                {
                    true => AudioNotification.Off,
                    false => AudioNotification.On,
                    _ => default(AudioNotificationType).ToString()
                })
                .Where(notificationToPlay => !string.IsNullOrEmpty(notificationToPlay))
                .Select(notificationToPlay => Observable.FromAsync(async token =>
                {
                    Log.Debug($"Playing notification {notificationToPlay}, volume: {AudioNotificationVolume}");
                    try
                    {
                        await audioNotificationsManager.PlayNotification(notificationToPlay, AudioNotificationVolume, token);
                        Log.Debug($"Played notification {notificationToPlay}");
                    }
                    catch (Exception ex)
                    {
                        Log.Debug($"Failed to play notification {notificationToPlay}", ex);
                    }
                }))
                .Switch()
                .SubscribeToErrors(Log.HandleUiException)
                .AddTo(Anchors);

            this.WhenAnyValue(x => x.WindowState)
                .SubscribeSafe(x => ShowInTaskbar = x != WindowState.Minimized, Log.HandleUiException)
                .AddTo(Anchors);
            
            viewController
                .WhenClosing
                .SubscribeSafe(x => HandleWindowClosing(viewController, x), Log.HandleUiException)
                .AddTo(Anchors);

            ToggleOverlayLockCommand = CommandWrapper.Create(ToggleOverlayCommandExecuted);
            ExitAppCommand = CommandWrapper.Create(ExitAppCommandExecuted);
            ShowAppCommand = CommandWrapper.Create(ShowAppCommandExecuted);
            OpenAppDataDirectoryCommand = CommandWrapper.Create(OpenAppDataDirectory);
            OpenUriCommand = CommandWrapper.Create<object>(OpenUriCommandExecuted);
            ResetOverlayPositionCommand = CommandWrapper.Create(ResetOverlayPositionCommandExecuted);
            RunAtLoginToggleCommand = CommandWrapper.Create<bool>(RunAtLoginCommandExecuted, startupManager.WhenAnyValue(x => x.IsReady));
            SelectMicrophoneIconCommand = CommandWrapper.Create(SelectMicrophoneIconCommandExecuted);
            SelectMutedMicrophoneIconCommand = CommandWrapper.Create(SelectMutedMicrophoneIconCommandExecuted);
            ResetMicrophoneIconsCommand = CommandWrapper.Create(ResetMicrophoneIconsCommandExecuted);
            AddSoundCommand = CommandWrapper.Create(AddSoundCommandExecuted);
            PlaySoundCommand = CommandWrapper.Create(PlaySoundCommandExecuted);

            Observable.Merge(configProvider.ListenTo(x => x.Notifications).ToUnit(), configProvider.ListenTo(x => x.NotificationVolume).ToUnit())
                .Select(_ => new { configProvider.ActualConfig.Notifications, configProvider.ActualConfig.NotificationVolume })
                .ObserveOn(uiScheduler)
                .SubscribeSafe(cfg =>
                {
                    Log.Debug($"Applying new notification configuration: {cfg.DumpToTextRaw()} (current: {AudioNotification.DumpToTextRaw()}, volume: {AudioNotificationVolume})");
                    AudioSelectorWhenMuted.SelectedValue = cfg.Notifications.Off;
                    AudioSelectorWhenUnmuted.SelectedValue = cfg.Notifications.On;
                    AudioNotificationVolume = cfg.NotificationVolume;
                }, Log.HandleException)
                .AddTo(Anchors);
            
            configProvider.ListenTo(x => x.MinimizeOnClose)
                .ObserveOn(uiScheduler)
                .SubscribeSafe(x => MinimizeOnClose = x, Log.HandleException)
                .AddTo(Anchors);
            
            configProvider.ListenTo(x => x.CornerIndicatorEnabled)
                .ObserveOn(uiScheduler)
                .SubscribeSafe(x => CornerIndicatorEnabled = x, Log.HandleException)
                .AddTo(Anchors);
            
            configProvider.ListenTo(x => x.CornerIndicatorOnlyWhenInUse)
                .ObserveOn(uiScheduler)
                .SubscribeSafe(x => CornerIndicatorOnlyWhenInUse = x, Log.HandleException)
                .AddTo(Anchors);
            
            configProvider.ListenTo(x => x.CornerIndicatorOpacity)
                .ObserveOn(uiScheduler)
                .SubscribeSafe(x => CornerIndicatorOpacity = x, Log.HandleException)
                .AddTo(Anchors);

            configProvider.ListenTo(x => x.CornerIndicatorSize)
                .ObserveOn(uiScheduler)
                .SubscribeSafe(x => CornerIndicatorSize = x, Log.HandleException)
                .AddTo(Anchors);

            configProvider.ListenTo(x => x.CornerIndicatorLocked)
                .ObserveOn(uiScheduler)
                .SubscribeSafe(x => CornerIndicatorLocked = x, Log.HandleException)
                .AddTo(Anchors);
            
            configProvider.ListenTo(x => x.OutputDeviceId)
                .ObserveOn(uiScheduler)
                .SubscribeSafe(x => WaveOutDeviceSelector.SelectById(x), Log.HandleException)
                .AddTo(Anchors);

            viewController
                .WhenLoaded
                .Take(1)
                .Select(_ => configProvider.ListenTo(y => y.StartMinimized))
                .Switch()
                .Take(1)
                .ObserveOn(uiScheduler)
                .SubscribeSafe(
                    x =>
                    {
                        if (x)
                        {
                            Log.Debug($"StartMinimized option is active - minimizing window, current state: {WindowState}");
                            StartMinimized = true;
                            viewController.Hide();
                        }
                        else
                        {
                            Log.Debug($"StartMinimized option is not active - showing window as Normal, current state: {WindowState}");
                            StartMinimized = false;
                            WindowState = WindowState.Normal;
                            try
                            {
                                viewController.Show();
                            }
                            catch (Exception e)
                            {
                                // Bringing the window to the foreground can be denied by Windows
                                // (for example when the current foreground window is elevated).
                                // The window is already visible in that case, so this is not fatal.
                                Log.Warn("Failed to bring the main window to the foreground", e);
                            }
                        }
                    }, Log.HandleUiException)
                .AddTo(Anchors);

            Observable.Merge(
                    microphoneController.ObservableForProperty(x => x.MuteMode, skipInitial: true).ToUnit(),
                    waveOutDeviceSelector.ObservableForProperty(x => x.SelectedItem, skipInitial: true).ToUnit(),
                    this.ObservableForProperty(x => x.AudioNotification, skipInitial: true).ToUnit(),
                    this.ObservableForProperty(x => x.MinimizeOnClose, skipInitial: true).ToUnit(),
                    this.ObservableForProperty(x => x.Width, skipInitial: true).ToUnit(),
                    this.ObservableForProperty(x => x.Height, skipInitial: true).ToUnit(),
                    this.ObservableForProperty(x => x.Top, skipInitial: true).ToUnit(),
                    this.ObservableForProperty(x => x.Left, skipInitial: true).ToUnit(),
                    this.ObservableForProperty(x => x.AudioNotificationVolume, skipInitial: true).ToUnit(),
                    this.ObservableForProperty(x => x.StartMinimized, skipInitial: true).ToUnit(),
                    this.ObservableForProperty(x => x.CornerIndicatorEnabled, skipInitial: true).ToUnit(),
                    this.ObservableForProperty(x => x.CornerIndicatorOnlyWhenInUse, skipInitial: true).ToUnit(),
                    this.ObservableForProperty(x => x.CornerIndicatorSize, skipInitial: true).ToUnit(),
                    this.ObservableForProperty(x => x.CornerIndicatorLocked, skipInitial: true).ToUnit(),
                    this.ObservableForProperty(x => x.CornerIndicatorOpacity, skipInitial: true).ToUnit())
                .Throttle(ConfigThrottlingTimeout)
                .ObserveOn(uiScheduler)
                .SubscribeSafe(() =>
                {
                    var config = configProvider.ActualConfig.CloneJson();
                    config.Notifications = AudioNotification;
                    config.NotificationVolume = AudioNotificationVolume;
                    config.StartMinimized = StartMinimized;
                    config.MinimizeOnClose = MinimizeOnClose;
                    config.CornerIndicatorEnabled = CornerIndicatorEnabled;
                    config.CornerIndicatorOnlyWhenInUse = CornerIndicatorOnlyWhenInUse;
                    config.CornerIndicatorSize = CornerIndicatorSize;
                    config.CornerIndicatorLocked = CornerIndicatorLocked;
                    config.CornerIndicatorOpacity = CornerIndicatorOpacity;
                    config.OutputDeviceId = waveOutDeviceSelector.SelectedItem?.Id;
                    config.MainWindowBounds = new Rect(Left, Top, Width, Height);
                    configProvider.Save(config);
                }, Log.HandleUiException)
                .AddTo(Anchors);

            viewController.WhenLoaded
                .SubscribeSafe(() =>
                {
                    Log.Debug($"Main window loaded - loading overlay, current process({CurrentProcess.ProcessName} 0x{CurrentProcess.Id:x8}) main window: {CurrentProcess.MainWindowHandle} ({CurrentProcess.MainWindowTitle})");
                    overlayWindowController.RegisterChild(Overlay).AddTo(Anchors);
                    Log.Debug("Overlay loaded successfully");
                }, Log.HandleUiException)
                .AddTo(Anchors);

            configProvider.ListenTo(x => x.MainWindowBounds)
                .WithPrevious()
                .ObserveOn(uiScheduler)
                .SubscribeSafe(x =>
                {
                    Log.Debug($"Main window config bounds updated: {x}");

                    Rect bounds;
                    if (x.Current == null)
                    {
                        var monitorBounds = UnsafeNative.GetMonitorBounds(Rectangle.Empty).ScaleToWpf();
                        var monitorCenter = monitorBounds.Center();
                        bounds = new Rect(
                            monitorCenter.X - DefaultSize.Width / 2f,
                            monitorCenter.Y - DefaultSize.Height / 2f,
                            DefaultSize.Width,
                            DefaultSize.Height);
                    }
                    else
                    {
                        bounds = x.Current.Value;
                    }

                    Left = bounds.Left;
                    Top = bounds.Top;
                    Width = bounds.Width;
                    Height = bounds.Height;
                }, Log.HandleUiException)
                .AddTo(Anchors);
            
            var theme = Theme.Create(
                Theme.Light, 
                primary: SwatchHelper.Lookup[(MaterialDesignColor)PrimaryColor.BlueGrey], 
                accent: SwatchHelper.Lookup[(MaterialDesignColor) SecondaryColor.LightBlue]);
            var paletteHelper = new PaletteHelper();
            paletteHelper.SetTheme(theme);
            
            Binder.Attach(this).AddTo(Anchors);
        }

        public bool IsElevated => appArguments.IsElevated;

        public ICommand ToggleOverlayLockCommand { get; }

        public ICommand ResetOverlayPositionCommand { get; }

        public ICommand ExitAppCommand { get; }

        public ICommand ShowAppCommand { get; }

        public ICommand SelectMutedMicrophoneIconCommand { get; }

        public ICommand SelectMicrophoneIconCommand { get; }

        public ICommand ResetMicrophoneIconsCommand { get; }

        public CommandWrapper OpenAppDataDirectoryCommand { get; }

        public CommandWrapper OpenUriCommand { get; }

        public CommandWrapper RunAtLoginToggleCommand { get; }

        public IMicSwitchOverlayViewModel Overlay { get; }

        public IAudioNotificationSelectorViewModel AudioSelectorWhenUnmuted { get; }

        public IAudioNotificationSelectorViewModel AudioSelectorWhenMuted { get; }

        public IMicrophoneControllerViewModel MicrophoneController { get; }

        public bool IsActive => mainWindowTracker.IsActive;

        public bool RunAtLogin => startupManager?.IsRegistered ?? false;

        public Size MinSize { get; } = new Size(600, 430);

        public Size MaxSize { get; } = new Size(900, 980);

        public Size DefaultSize { get; } = new Size(600, 680);

        private async Task PlaySoundCommandExecuted()
        {
            var notifications = new[] {AudioSelectorWhenMuted, AudioSelectorWhenUnmuted}
                .Where(x => !string.IsNullOrEmpty(x.SelectedValue))
                .ToArray();

            var notificationToPlay = notifications.Any() ? notifications.PickRandom().SelectedValue : AudioNotificationType.Bell.ToString();
            await notificationsManager.PlayNotification(notificationToPlay, AudioNotificationVolume, CancellationToken.None);
        }

        public WindowState WindowState { get; set; }

        public bool ShowOverlaySettings => Overlay.OverlayVisibilityMode != OverlayVisibilityMode.Never;

        public Visibility Visibility { get; set; }

        public bool StartMinimized { get; set; }

        public bool MinimizeOnClose { get; set; }

        public bool CornerIndicatorEnabled { get; set; }

        public bool CornerIndicatorOnlyWhenInUse { get; set; }

        public double CornerIndicatorSize { get; set; } = 52;

        public bool CornerIndicatorLocked { get; set; } = true;

        public double CornerIndicatorOpacity { get; set; } = 1.0;

        public Visibility TrayIconVisibility { get; set; }

        public bool ShowInTaskbar { get; set; }

        public string Title { get; }

        public IOutputControllerViewModel OutputController { get; }
        
        public IWaveOutDeviceSelectorViewModel WaveOutDeviceSelector { get; }
        
        public IImageProvider ImageProvider { get; }
        
        public IErrorMonitorViewModel ErrorMonitor { get; }

        public CommandWrapper AddSoundCommand { get; }
        
        public CommandWrapper PlaySoundCommand { get; }
        
        public string LastOpenedDirectory { get; private set; }

        public double Width { get; set; }

        public double Height { get; set; }

        public double Left { get; set; }

        public double Top { get; set; }

        public TwoStateNotification AudioNotification => audioNotificationSource.Value;

        public float AudioNotificationVolume { get; set; }

        public bool IsDebugMode => appArguments.IsDebugMode;
        
        private async Task ToggleOverlayCommandExecuted()
        {
            if (Overlay.IsLocked && Overlay.UnlockWindowCommand.CanExecute(null))
            {
                Overlay.UnlockWindowCommand.Execute(null);
            }
            else if (!Overlay.IsLocked && Overlay.LockWindowCommand.CanExecute(null))
            {
                Overlay.LockWindowCommand.Execute(null);
            }
        }

        private async Task ExitAppCommandExecuted()
        {
            Log.Debug("Closing application");
            configProvider.Save(configProvider.ActualConfig);
            Application.Current.Shutdown();
        }

        private async Task ShowAppCommandExecuted()
        {
            if (Visibility != Visibility.Visible)
            {
                Log.Debug($"Showing application, currents state: {Visibility}");
                viewController.Show();
            }
            else
            {
                Log.Debug($"Hiding application, currents state: {Visibility}");
                viewController.Hide();
            }
        }

        private void HandleWindowClosing(IViewController viewController, CancelEventArgs args)
        {
            Log.Info($"Main window is closing(cancel: {args.Cancel}), {nameof(Visibility)}: {Visibility}, {nameof(MicSwitchConfig.MinimizeOnClose)}: {configProvider.ActualConfig.MinimizeOnClose}, {nameof(applicationAccessor.IsExiting)}: {applicationAccessor.IsExiting}");
            if (MinimizeOnClose && !applicationAccessor.IsExiting)
            {
                Log.Info("Cancelling main window closure (will be ignored during app shutdown)");
                args.Cancel = true;
                viewController.Hide();
            }
        }

        private async Task SelectMicrophoneIconCommandExecuted()
        {
            var icon = await SelectIcon();
            if (icon == null)
            {
                return;
            }

            var config = overlayConfigProvider.ActualConfig.CloneJson();
            config.MicrophoneIcon = icon;
            overlayConfigProvider.Save(config);
        }
        
        private async Task SelectMutedMicrophoneIconCommandExecuted()
        {
            var icon = await SelectIcon();
            if (icon == null)
            {
                return;
            }

            var config = overlayConfigProvider.ActualConfig.CloneJson();
            config.MutedMicrophoneIcon = icon;
            overlayConfigProvider.Save(config);
        }

        private async Task ResetMicrophoneIconsCommandExecuted()
        {
            var config = overlayConfigProvider.ActualConfig.CloneJson();
            config.MicrophoneIcon = null;
            config.MutedMicrophoneIcon = null;
            overlayConfigProvider.Save(config);
        }

        private async Task RunAtLoginCommandExecuted(bool runAtLogin)
        {
            try
            {
                if (startupManager == null)
                {
                    Log.Warn("Startup manager is not available");
                    return;
                }

                if (runAtLogin)
                {
                    if (!startupManager.Register())
                    {
                        Log.Warn("Failed to add application to Auto-start");
                    }
                    else
                    {
                        Log.Info($"Application successfully added to Auto-start");
                        StartupShortcutService.Ensure(startupTaskName, executablePath);
                    }
                }
                else
                {
                    if (!startupManager.Unregister())
                    {
                        Log.Warn("Failed to remove application from Auto-start");
                    }
                    else
                    {
                        Log.Info("Application successfully removed from Auto-start");
                        StartupShortcutService.Remove(startupTaskName);
                    }
                }
            }
            catch (Exception e)
            {
                Log.Warn("Failed to toggle Auto-start", e);
            }
        }

        private async Task ResetOverlayPositionCommandExecuted()
        {
            Log.Debug($"Resetting overlay position, current size: {Overlay.NativeBounds}");
            Overlay.ResetToDefault();
        }

        private async Task OpenAppDataDirectory()
        {
            await Task.Run(() => Process.Start(ExplorerExecutablePath, appArguments.AppDataDirectory));
        }

        private void OpenUriCommandExecuted(object parameter)
        {
            if (parameter is string uri && !string.IsNullOrWhiteSpace(uri))
            {
                Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
            }
        }

        private async Task AddSoundCommandExecuted()
        {
            Log.Info($"Showing OpenFileDialog to user");

            var op = new OpenFileDialog
            {
                Title = "选择提示音", 
                InitialDirectory = !string.IsNullOrEmpty(LastOpenedDirectory) && Directory.Exists(LastOpenedDirectory) 
                    ? LastOpenedDirectory
                    : Environment.GetFolderPath(Environment.SpecialFolder.CommonMusic),
                CheckPathExists = true,
                Multiselect = false,
                Filter = "支持的音频文件|*.wav;*.mp3|所有文件|*.*"
            };

            if (op.ShowDialog() != true)
            {
                return;
            }

            Log.Debug($"Adding notification {op.FileName}");
            LastOpenedDirectory = Path.GetDirectoryName(op.FileName);
            var notification = notificationsManager.AddFromFile(new FileInfo(op.FileName));
            Log.Debug($"Added notification {notification}, list of notifications: {notificationsManager.Notifications.JoinStrings(", ")}");
        }

        private static async Task<byte[]> SelectIcon()
        {
            Log.Info($"Showing OpenFileDialog to user");

            var initialDirectory = string.Empty;
            var op = new OpenFileDialog
            {
                Title = "选择图标", 
                InitialDirectory = !string.IsNullOrEmpty(initialDirectory) && Directory.Exists(initialDirectory) 
                    ? initialDirectory
                    : Environment.GetFolderPath(Environment.SpecialFolder.CommonPictures),
                CheckPathExists = true,
                Multiselect = false,
                Filter = "支持的图片|*.jpg;*.jpeg;*.png;*.bmp;*.gif|所有文件|*.*"
            };

            if (op.ShowDialog() != true)
            {
                Log.Info("User cancelled OpenFileDialog");
                return null;
            }

            Log.Debug($"Opening image {op.FileName}");
            return await File.ReadAllBytesAsync(op.FileName);
        }
    }
}