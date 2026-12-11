using System.Drawing;
using System.Windows;
using MicSwitch.MainWindow.Models;
using Newtonsoft.Json;
using PoeShared.Audio.Models;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace MicSwitch.Modularity
{
    internal sealed class MicSwitchConfig : IPoeEyeConfigVersioned
    {
        public static readonly string DiscordInviteLink = @"https://discord.gg/BExRm22";
        
        public bool StartMinimized { get; set; }

        public MMDeviceId MicrophoneLineId { get; set; }
        
        public string OutputDeviceId { get; set; }
        
        public bool MinimizeOnClose { get; set; } = true;

        public bool CornerIndicatorEnabled { get; set; } = true;

        public bool CornerIndicatorOnlyWhenInUse { get; set; } = true;

        public double CornerIndicatorMargin { get; set; } = 12;

        /// <summary>Overall size of the corner microphone indicator, in DIPs.</summary>
        public double CornerIndicatorSize { get; set; } = 52;

        /// <summary>When true the corner indicator is click-through and cannot be moved.</summary>
        public bool CornerIndicatorLocked { get; set; } = true;

        /// <summary>Top-left screen position in DIPs. Null falls back to CornerIndicatorMargin.</summary>
        public double? CornerIndicatorX { get; set; }

        /// <summary>Top-left screen position in DIPs. Null falls back to CornerIndicatorMargin.</summary>
        public double? CornerIndicatorY { get; set; }

        public double CornerIndicatorOpacity { get; set; } = 1.0;

        public bool VolumeControlEnabled { get; set; } = false;
        
        public float? Volume { get; set; }
        
        public Rect? MainWindowBounds { get; set; }

        [Obsolete("Replaced with Notifications")]
        public TwoStateNotification? Notification { get; set; }
        
        public TwoStateNotification Notifications { get; set; } = new TwoStateNotification
        {
            On = "Beep300",
            Off = "Beep750"
        };

        public float NotificationVolume { get; set; } = 1;
        
        [Obsolete("Replaced with MicSwitchHotkeyConfig")]
        public MuteMode? MuteMode { get; set; }
        
        [Obsolete("Replaced with MicSwitchHotkeyConfig")]
        public bool? SuppressHotkey { get; set; }
        
        [Obsolete("Replaced with MicSwitchHotkeyConfig")]
        public string MicrophoneHotkey { get; set; }

        [Obsolete("Replaced with MicSwitchHotkeyConfig")]
        public string MicrophoneHotkeyAlt { get; set; }

        [Obsolete("Replaced with OverlayConfig")]
        public Point? OverlayLocation { get; set; }

        [Obsolete("Replaced with OverlayConfig")]
        public Size? OverlaySize { get; set; }

        [Obsolete("Replaced with OverlayConfig")]
        public Rectangle? OverlayBounds { get; set; }

        [Obsolete("Replaced with OverlayConfig")]
        public float? OverlayOpacity { get; set; }

        [Obsolete("Replaced with OverlayVisibilityMode")]
        public bool? OverlayEnabled { get; set; }

        [Obsolete("Replaced with OverlayVisibilityMode")]
        public byte[] MutedMicrophoneIcon { get; set; }
        
        [Obsolete("Replaced with OverlayVisibilityMode")]
        public byte[] MicrophoneIcon { get; set; }

        public int Version { get; set; } = 1;
    }
}