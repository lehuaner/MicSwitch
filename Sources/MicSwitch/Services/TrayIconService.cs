using System;
using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;
using MicSwitch.MainWindow.Models;
using MicSwitch.MainWindow.ViewModels;

namespace MicSwitch.Services
{
    /// <summary>
    ///     WinForms tray icon. H.NotifyIcon's TaskbarIcon fails to create a shell icon
    ///     in this environment, while the WinForms implementation is reliable when the
    ///     process has the same integrity level as the shell.
    /// </summary>
    internal sealed class TrayIconService : IDisposable
    {
        private readonly MainWindowViewModel viewModel;
        private readonly IImageProvider imageProvider;
        private readonly NotifyIcon notifyIcon;
        private readonly ContextMenuStrip contextMenu;
        private readonly Icon fallbackIcon;
        private bool disposed;

        public TrayIconService(MainWindowViewModel viewModel)
        {
            this.viewModel = viewModel;
            imageProvider = viewModel.ImageProvider;
            fallbackIcon = LoadFallbackIcon();

            notifyIcon = new NotifyIcon
            {
                Icon = fallbackIcon,
                Text = "MicSwitch",
                Visible = true
            };

            contextMenu = new ContextMenuStrip
            {
                ShowImageMargin = false
            };
            var showItem = new ToolStripMenuItem("显示主窗口");
            showItem.Click += (_, _) => Execute(viewModel.ShowAppCommand);
            var exitItem = new ToolStripMenuItem("退出");
            exitItem.Click += (_, _) => Execute(viewModel.ExitAppCommand);
            contextMenu.Items.Add(showItem);
            contextMenu.Items.Add(new ToolStripSeparator());
            contextMenu.Items.Add(exitItem);
            notifyIcon.ContextMenuStrip = contextMenu;

            notifyIcon.MouseClick += (_, e) =>
            {
                if (e.Button == MouseButtons.Left && e.Clicks == 1)
                {
                    Execute(viewModel.MicrophoneController.MuteCommand);
                }
            };
            notifyIcon.DoubleClick += (_, _) => Execute(viewModel.ShowAppCommand);
            imageProvider.PropertyChanged += OnImageProviderPropertyChanged;
            UpdateIcon();
            UpdateTooltip();
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            imageProvider.PropertyChanged -= OnImageProviderPropertyChanged;
            notifyIcon.Visible = false;
            notifyIcon.Dispose();
            contextMenu.Dispose();
        }

        private void OnImageProviderPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(IImageProvider.MicrophoneImageAsIcon))
            {
                return;
            }

            UpdateIcon();
            UpdateTooltip();
        }

        private void UpdateIcon()
        {
            try
            {
                var icon = imageProvider.MicrophoneImageAsIcon;
                notifyIcon.Icon = icon != null && icon.Width > 0 ? icon : fallbackIcon;
            }
            catch
            {
                notifyIcon.Icon = fallbackIcon;
            }
        }

        private void UpdateTooltip()
        {
            var muted = imageProvider.MicrophoneDeviceController?.Mute == true;
            notifyIcon.Text = muted ? "MicSwitch - 麦克风已静音" : "MicSwitch - 麦克风已开启";
        }

        private static void Execute(System.Windows.Input.ICommand command)
        {
            if (command?.CanExecute(null) == true)
            {
                command.Execute(null);
            }
        }

        private static Icon LoadFallbackIcon()
        {
            try
            {
                var path = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(path))
                {
                    var icon = Icon.ExtractAssociatedIcon(path);
                    if (icon != null)
                    {
                        return icon;
                    }
                }
            }
            catch
            {
                // Fall through to the system icon.
            }

            return SystemIcons.Application;
        }
    }
}
