using System;
using System.ComponentModel;
using System.Windows;
using log4net;
using MicSwitch.MainWindow.ViewModels;
using MicSwitch.Services;

namespace MicSwitch.MainWindow.Views
{
    /// <summary>
    ///     Interaction logic for MainWindow.xaml
    /// </summary>
    public partial class MainWindow
    {
        private static readonly IFluentLog Log = typeof(MainWindow).PrepareLogger();
        private readonly CompositeDisposable anchors = new();
        private TrayIconService trayIcon;

        public MainWindow(IAppArguments appArguments)
        {
            using var sw = new BenchmarkTimer("MainWindow", Log);
            Log.Debug($"Initializing MainWindow for process {appArguments.ProcessId}");
            InitializeComponent();

            this.LogWndProc("MainWindow").AddTo(anchors);
            sw.Step($"BAML loaded");
        }
        
        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            Log.Debug($"MainWindow unloaded");
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            Log.Debug($"MainWindow loaded");
            try
            {
                Dispatcher.BeginInvoke(
                    new Action(() =>
                    {
                        if (DataContext is MainWindowViewModel viewModel && trayIcon == null)
                        {
                            trayIcon = new TrayIconService(viewModel);
                        }
                    }),
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            }
            catch (Exception ex)
            {
                Log.Warn("Failed to create tray icon", ex);
            }
        }

        private void OnClosed(object sender, EventArgs e)
        {
            Log.Debug($"MainWindow closed");
            trayIcon?.Dispose();
            trayIcon = null;
            anchors.Dispose();
        }

        private void OnClosing(object sender, CancelEventArgs e)
        {
            Log.Debug($"MainWindow is closing");
        }
    }
}