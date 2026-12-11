using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace MicSwitch.Services
{
    /// <summary>
    ///     Detects whether any application is currently capturing audio from a microphone.
    ///     This mirrors the Windows behaviour: the notification-area microphone icon appears
    ///     only while at least one active audio session is holding a capture device open.
    /// </summary>
    internal sealed class MicrophoneUsageMonitor : IDisposable
    {
        private static readonly IFluentLog Log = typeof(MicrophoneUsageMonitor).PrepareLogger();
        private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);
        private static readonly uint CurrentProcessId = (uint)Environment.ProcessId;

        private readonly CancellationTokenSource cancellation = new();
        private readonly Task pollingTask;
        private volatile bool isMicrophoneInUse;

        public MicrophoneUsageMonitor()
        {
            pollingTask = Task.Run(PollLoop);
        }

        public bool IsMicrophoneInUse => isMicrophoneInUse;

        private void PollLoop()
        {
            using var enumerator = new MMDeviceEnumerator();
            while (!cancellation.IsCancellationRequested)
            {
                try
                {
                    isMicrophoneInUse = Query(enumerator);
                }
                catch (Exception e)
                {
                    isMicrophoneInUse = false;
                    Log.Warn("Failed to detect microphone usage", e);
                }

                if (cancellation.Token.WaitHandle.WaitOne(PollInterval))
                {
                    return;
                }
            }
        }

        private static bool Query(MMDeviceEnumerator enumerator)
        {
            foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            {
                using (device)
                {
                    var sessions = device.AudioSessionManager.Sessions;
                    for (var i = 0; i < sessions.Count; i++)
                    {
                        try
                        {
                            using (var session = sessions[i])
                            {
                                if (session.GetProcessID == CurrentProcessId)
                                {
                                    // The level meter opens its own short-lived capture stream. It must not
                                    // keep the corner indicator visible after the real capturing app stops.
                                    continue;
                                }

                                if (session.State == AudioSessionState.AudioSessionStateActive)
                                {
                                    return true;
                                }
                            }
                        }
                        catch
                        {
                            // Session could be destroyed by its owner between enumeration and query
                        }
                    }
                }
            }

            return false;
        }

        public void Dispose()
        {
            cancellation.Cancel();
            try
            {
                pollingTask.Wait(TimeSpan.FromSeconds(1));
            }
            catch
            {
                // Ignore shutdown races
            }
            cancellation.Dispose();
        }
    }
}
