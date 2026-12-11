using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace MicSwitch.Services
{
    internal readonly struct MicrophoneLevelSample
    {
        public MicrophoneLevelSample(float level, float decibels)
        {
            Level = level;
            Decibels = decibels;
        }

        /// <summary>0..1, mapped from -60 dB..0 dB.</summary>
        public float Level { get; }

        public float Decibels { get; }
    }

    /// <summary>
    ///     Measures the microphone signal that applications actually receive. While the corner
    ///     indicator is visible it opens a shared WASAPI capture stream, so the meter includes
    ///     the same endpoint APO/effects chain as a browser or meeting app. When no other app is
    ///     using the microphone the stream is closed; the endpoint meter is only used as a
    ///     fallback if a shared stream cannot be opened (for example in exclusive mode).
    /// </summary>
    internal sealed class MicrophoneLevelMonitor : IDisposable
    {
        private static readonly IFluentLog Log = typeof(MicrophoneLevelMonitor).PrepareLogger();
        private static readonly TimeSpan SamplingInterval = TimeSpan.FromMilliseconds(50);
        private static readonly TimeSpan DeviceRefreshInterval = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan CaptureRetryInterval = TimeSpan.FromSeconds(5);

        private readonly DispatcherTimer timer;
        private readonly MMDeviceEnumerator enumerator = new();
        private readonly List<MMDevice> devices = new();
        private readonly Func<string> preferredDeviceId;
        private readonly object peakLock = new();

        private WasapiCapture capture;
        private float pendingPeak;
        private bool captureHasData;
        private DateTime nextDeviceRefresh = DateTime.MinValue;
        private DateTime nextCaptureRetry = DateTime.MinValue;
        private float level;
        private float smoothedPeak;
        private bool paused = true;

        public MicrophoneLevelMonitor(Func<string> preferredDeviceId = null)
        {
            this.preferredDeviceId = preferredDeviceId;
            timer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = SamplingInterval
            };
            timer.Tick += (_, _) => Sample();
        }

        public event EventHandler<MicrophoneLevelSample> LevelUpdated;

        public float Level => level;

        public void Start()
        {
            paused = true;
            RefreshDevices();
        }

        public void SetPaused(bool value)
        {
            if (paused == value)
            {
                if (!paused)
                {
                    EnsureCapture();
                }

                return;
            }

            paused = value;
            if (paused)
            {
                timer.Stop();
                StopCapture();
                level = 0f;
                smoothedPeak = 0f;
                LevelUpdated?.Invoke(this, new MicrophoneLevelSample(0f, -60f));
            }
            else
            {
                nextDeviceRefresh = DateTime.MinValue;
                RefreshDevices();
                timer.Start();
            }
        }

        public void Dispose()
        {
            paused = true;
            timer.Stop();
            StopCapture();
            foreach (var device in devices)
            {
                device.Dispose();
            }
            devices.Clear();
            enumerator.Dispose();
        }

        private void Sample()
        {
            if (DateTime.UtcNow >= nextDeviceRefresh)
            {
                RefreshDevices();
            }

            float peak;
            if (capture != null)
            {
                peak = ConsumeCapturePeak();
                if (!HasCaptureData())
                {
                    // The first capture callback has not arrived yet.
                    peak = Math.Max(peak, ReadEndpointPeak());
                }
            }
            else
            {
                peak = ReadEndpointPeak();
            }

            // Fast attack / slow release keeps the water-level bar readable without lag.
            smoothedPeak = peak > smoothedPeak ? peak : Math.Max(0f, smoothedPeak * 0.78f);

            var decibels = smoothedPeak <= 0.000001f
                ? -60f
                : (float)(20d * Math.Log10(smoothedPeak));
            decibels = Math.Clamp(decibels, -60f, 0f);
            level = (decibels + 60f) / 60f;

            LevelUpdated?.Invoke(this, new MicrophoneLevelSample(level, decibels));
        }

        private float ReadEndpointPeak()
        {
            var peak = 0f;
            foreach (var device in devices)
            {
                try
                {
                    peak = Math.Max(peak, device.AudioMeterInformation.MasterPeakValue);
                }
                catch
                {
                    // Device could be removed or reconfigured between refreshes.
                }
            }

            return peak;
        }

        private void RefreshDevices()
        {
            nextDeviceRefresh = DateTime.UtcNow + DeviceRefreshInterval;
            StopCapture();
            foreach (var device in devices)
            {
                device.Dispose();
            }
            devices.Clear();

            try
            {
                foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
                {
                    devices.Add(device);
                }
            }
            catch (Exception e)
            {
                Log.Warn("Failed to enumerate capture devices for level meter", e);
            }

            if (!paused)
            {
                EnsureCapture();
            }
        }

        private void EnsureCapture()
        {
            if (paused || capture != null || DateTime.UtcNow < nextCaptureRetry)
            {
                return;
            }

            var device = SelectDevice();
            if (device == null)
            {
                return;
            }

            WasapiCapture newCapture = null;
            try
            {
                newCapture = new WasapiCapture(device, true, 50);
                newCapture.DataAvailable += OnDataAvailable;
                newCapture.StartRecording();
                capture = newCapture;
                lock (peakLock)
                {
                    pendingPeak = 0f;
                    captureHasData = false;
                }
                Log.Debug(() => $"Opened WASAPI capture meter for {device.FriendlyName}");
            }
            catch (Exception e)
            {
                capture = null;
                try
                {
                    newCapture?.Dispose();
                }
                catch
                {
                    // Ignore cleanup races
                }

                nextCaptureRetry = DateTime.UtcNow + CaptureRetryInterval;
                Log.Warn($"Failed to open WASAPI capture meter for {device.FriendlyName}; using endpoint meter", e);
            }
        }

        private MMDevice SelectDevice()
        {
            var preferred = preferredDeviceId?.Invoke();
            if (!string.IsNullOrWhiteSpace(preferred))
            {
                var exact = devices.FirstOrDefault(x => string.Equals(x.ID, preferred, StringComparison.OrdinalIgnoreCase));
                if (exact != null)
                {
                    return exact;
                }
            }

            return devices.FirstOrDefault();
        }

        private void OnDataAvailable(object sender, WaveInEventArgs e)
        {
            try
            {
                var peak = CalculatePeak(e.Buffer, e.BytesRecorded, capture?.WaveFormat);
                if (peak <= 0f)
                {
                    return;
                }

                lock (peakLock)
                {
                    if (peak > pendingPeak)
                    {
                        pendingPeak = peak;
                    }
                    captureHasData = true;
                }
            }
            catch
            {
                // A capture device can disappear while a buffer is being processed.
            }
        }

        private float ConsumeCapturePeak()
        {
            lock (peakLock)
            {
                var peak = pendingPeak;
                pendingPeak = 0f;
                return peak;
            }
        }

        private bool HasCaptureData()
        {
            lock (peakLock)
            {
                return captureHasData;
            }
        }

        private void StopCapture()
        {
            var oldCapture = capture;
            capture = null;
            if (oldCapture != null)
            {
                try
                {
                    oldCapture.StopRecording();
                }
                catch
                {
                    // Ignore stop races
                }

                try
                {
                    oldCapture.Dispose();
                }
                catch
                {
                    // Ignore dispose races
                }
            }

            lock (peakLock)
            {
                pendingPeak = 0f;
                captureHasData = false;
            }
        }

        private static float CalculatePeak(byte[] buffer, int bytesRecorded, WaveFormat format)
        {
            if (buffer == null || bytesRecorded <= 0 || format == null)
            {
                return 0f;
            }

            var peak = 0f;
            if (format.Encoding == WaveFormatEncoding.IeeeFloat && format.BitsPerSample == 32)
            {
                for (var i = 0; i + 4 <= bytesRecorded; i += 4)
                {
                    var value = Math.Abs(BitConverter.ToSingle(buffer, i));
                    if (value > peak)
                    {
                        peak = value;
                    }
                }
            }
            else if (format.BitsPerSample == 16)
            {
                for (var i = 0; i + 2 <= bytesRecorded; i += 2)
                {
                    var value = Math.Abs(BitConverter.ToInt16(buffer, i) / 32768f);
                    if (value > peak)
                    {
                        peak = value;
                    }
                }
            }
            else if (format.BitsPerSample == 24)
            {
                for (var i = 0; i + 3 <= bytesRecorded; i += 3)
                {
                    var sample = buffer[i] | (buffer[i + 1] << 8) | (buffer[i + 2] << 16);
                    if ((sample & 0x800000) != 0)
                    {
                        sample |= ~0xFFFFFF;
                    }

                    var value = Math.Abs(sample / 8388608f);
                    if (value > peak)
                    {
                        peak = value;
                    }
                }
            }
            else if (format.BitsPerSample == 32)
            {
                for (var i = 0; i + 4 <= bytesRecorded; i += 4)
                {
                    var value = Math.Abs(BitConverter.ToInt32(buffer, i) / 2147483648f);
                    if (value > peak)
                    {
                        peak = value;
                    }
                }
            }

            return Math.Clamp(peak, 0f, 1f);
        }
    }
}
