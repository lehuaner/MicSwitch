using System.ComponentModel;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace MicSwitch.MainWindow.Models
{
    [JsonConverter(typeof(StringEnumConverter))]
    internal enum MuteMode
    {
        [Description("按下热键时切换静音状态")]
        ToggleMute,
        [Description("按住热键时取消静音")]
        PushToTalk,
        [Description("按住热键时静音")]
        PushToMute
    }
}