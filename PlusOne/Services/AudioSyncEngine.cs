using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using PlusOne.Models;

namespace PlusOne.Services;

/// <summary>
/// Captures Windows loopback audio and mirrors it concurrently across multiple output endpoints
/// with per-device resampling, volume control, and normalized millisecond sync offsets.
/// </summary>
public sealed class AudioSyncEngine : IAudioSyncEngine
{
    private readonly object _syncLock = new();
    private readonly Dictionary<string, DeviceAudioSink> _sinks = new(StringComparer.OrdinalIgnoreCase);

    private MMDeviceEnumerator? _enumerator;
    private WasapiRecorder? _capture;
    private MMDevice? _captureMmDevice;
    private WaveFormat? _captureFormat;
    private bool _isStreaming;
    private bool _isDirectPcmMode;
    private bool _disposed;

    public bool IsStreaming => _isStreaming;
    public bool IsDirectPcmMode => _isDirectPcmMode;
    public string? CaptureDeviceId { get; private set; }
    public int BufferLatencyMs { get; set; } = 50;

    public event EventHandler<bool>? StreamingStateChanged;
    public event EventHandler<string>? EngineError;

    public async Task StartAsync(IEnumerable<AudioDeviceItem> targetDevices, string? captureDeviceId = null)
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(AudioSyncEngine));
        }

        await StopAsync().ConfigureAwait(false);

        List<AudioDeviceItem> targets = targetDevices
            .Where(d => !string.IsNullOrWhiteSpace(d.DeviceId))
            .GroupBy(d => d.DeviceId, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();

        lock (_syncLock)
        {
            _isDirectPcmMode = false;
            _enumerator = new MMDeviceEnumerator();
            _captureMmDevice = ResolveCaptureDevice(_enumerator, captureDeviceId);
            if (_captureMmDevice is null)
            {
                EngineError?.Invoke(this, "No active capture audio endpoint was found.");
                CleanupLocked();
                return;
            }

            CaptureDeviceId = _captureMmDevice.ID;
            _capture = new WasapiRecorderBuilder()
                .WithDevice(_captureMmDevice)
                .WithLoopbackCapture()
                .WithSharedMode()
                .WithMmcssThreadPriority("Pro Audio")
                .Build();
            _captureFormat = _capture.WaveFormat;

            foreach (AudioDeviceItem device in targets)
            {
                // Avoid positive feedback loop by never mirroring loopback audio back into the active capture endpoint.
                if (string.Equals(device.DeviceId, CaptureDeviceId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                TryAddSinkLocked(device, startImmediately: false);
            }

            RecalculateNormalizedDelaysLocked();
            foreach (DeviceAudioSink sink in _sinks.Values)
            {
                sink.Clear();
                sink.Start();
            }

            _capture.DataAvailable += OnCaptureDataAvailable;
            _capture.RecordingStopped += OnCaptureRecordingStopped;
            _capture.StartRecording();
            _isStreaming = true;
        }

        StreamingStateChanged?.Invoke(this, true);
    }

    public async Task StartDirectPcmAsync(IEnumerable<AudioDeviceItem> targetDevices, int sampleRate = 48000, int channels = 2, int bitsPerSample = 16)
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(AudioSyncEngine));
        }

        await StopAsync().ConfigureAwait(false);

        List<AudioDeviceItem> targets = targetDevices
            .Where(d => !string.IsNullOrWhiteSpace(d.DeviceId))
            .GroupBy(d => d.DeviceId, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();

        lock (_syncLock)
        {
            _isDirectPcmMode = true;
            _enumerator = new MMDeviceEnumerator();
            CaptureDeviceId = null;
            _captureFormat = bitsPerSample == 32
                ? WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels)
                : new WaveFormat(sampleRate, bitsPerSample, channels);

            foreach (AudioDeviceItem device in targets)
            {
                TryAddSinkLocked(device, startImmediately: false);
            }

            RecalculateNormalizedDelaysLocked();
            foreach (DeviceAudioSink sink in _sinks.Values)
            {
                sink.Clear();
                sink.Start();
            }
            _isStreaming = true;
        }

        StreamingStateChanged?.Invoke(this, true);
    }

    public void PushDirectPcmSamples(ReadOnlySpan<byte> pcmBytes)
    {
        if (pcmBytes.IsEmpty)
        {
            return;
        }

        DeviceAudioSink[] activeSinks;
        lock (_syncLock)
        {
            if (!_isStreaming || !_isDirectPcmMode || _sinks.Count == 0)
            {
                return;
            }
            activeSinks = _sinks.Values.ToArray();
        }

        foreach (DeviceAudioSink sink in activeSinks)
        {
            sink.PushSamples(pcmBytes);
        }
    }

    public void FlushBuffers()
    {
        DeviceAudioSink[] activeSinks;
        lock (_syncLock)
        {
            if (!_isStreaming || _sinks.Count == 0)
            {
                return;
            }
            activeSinks = _sinks.Values.ToArray();
        }

        foreach (DeviceAudioSink sink in activeSinks)
        {
            sink.Clear();
        }
    }

    public Task StopAsync()
    {
        bool wasStreaming;
        lock (_syncLock)
        {
            wasStreaming = _isStreaming;
            CleanupLocked();
            _isStreaming = false;
            _isDirectPcmMode = false;
        }

        if (wasStreaming)
        {
            StreamingStateChanged?.Invoke(this, false);
        }

        return Task.CompletedTask;
    }

    public void AddDevice(AudioDeviceItem device)
    {
        if (device is null || string.IsNullOrWhiteSpace(device.DeviceId))
        {
            return;
        }

        lock (_syncLock)
        {
            if (!_isStreaming || _captureFormat is null)
            {
                return;
            }

            if (!_isDirectPcmMode && string.Equals(device.DeviceId, CaptureDeviceId, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (_sinks.ContainsKey(device.DeviceId))
            {
                return;
            }

            DeviceAudioSink? addedSink = TryAddSinkLocked(device, startImmediately: false);
            RecalculateNormalizedDelaysLocked();
            addedSink?.Start();
        }
    }

    public void RemoveDevice(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
        {
            return;
        }

        lock (_syncLock)
        {
            if (_sinks.Remove(deviceId, out DeviceAudioSink? sink))
            {
                sink.Dispose();
                RecalculateNormalizedDelaysLocked();
            }
        }
    }

    public void UpdateDeviceVolume(string deviceId, double effectiveVolume)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
        {
            return;
        }

        lock (_syncLock)
        {
            if (_sinks.TryGetValue(deviceId, out DeviceAudioSink? sink))
            {
                sink.SetVolume(effectiveVolume);
            }
        }
    }

    public void UpdateDeviceSyncOffset(string deviceId, int syncOffsetMs)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
        {
            return;
        }

        lock (_syncLock)
        {
            if (_sinks.TryGetValue(deviceId, out DeviceAudioSink? sink))
            {
                sink.RequestedSyncOffsetMs = Math.Clamp(syncOffsetMs, -1000, 1000);
                RecalculateNormalizedDelaysLocked();
            }
        }
    }

    private DeviceAudioSink? TryAddSinkLocked(AudioDeviceItem device, bool startImmediately = true)
    {
        if (_enumerator is null || _captureFormat is null)
        {
            return null;
        }

        try
        {
            MMDevice mmDevice = _enumerator.GetDevice(device.DeviceId);
            if (mmDevice.State != DeviceState.Active)
            {
                mmDevice.Dispose();
                return null;
            }

            var sink = new DeviceAudioSink(device, mmDevice, _captureFormat, BufferLatencyMs);
            sink.PlaybackStopped += (_, args) =>
            {
                if (args.Exception is not null)
                {
                    EngineError?.Invoke(this, $"Output stopped for {device.Name}: {args.Exception.Message}");
                }
            };

            _sinks[device.DeviceId] = sink;
            if (startImmediately)
            {
                sink.Start();
            }
            return sink;
        }
        catch (Exception ex)
        {
            EngineError?.Invoke(this, $"Could not start audio output on {device.Name}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Normalizes per-device sync offsets relative to the lowest active offset so negative offsets
    /// effectively delay faster wired devices without adding unnecessary base latency.
    /// </summary>
    private void RecalculateNormalizedDelaysLocked()
    {
        if (_sinks.Count == 0)
        {
            return;
        }

        int minOffset = _sinks.Values.Min(s => s.RequestedSyncOffsetMs);
        foreach (DeviceAudioSink sink in _sinks.Values)
        {
            int normalizedDelayMs = Math.Max(0, sink.RequestedSyncOffsetMs - minOffset);
            sink.SetDelayMs(normalizedDelayMs);
        }
    }

    private void OnCaptureDataAvailable(ReadOnlySpan<byte> buffer, AudioClientBufferFlags flags, long devicePosition, long qpcPosition)
    {
        if (buffer.IsEmpty)
        {
            return;
        }

        DeviceAudioSink[] activeSinks;
        lock (_syncLock)
        {
            if (!_isStreaming || _sinks.Count == 0)
            {
                return;
            }
            activeSinks = _sinks.Values.ToArray();
        }

        foreach (DeviceAudioSink sink in activeSinks)
        {
            sink.PushSamples(buffer);
        }
    }

    private void OnCaptureRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is not null)
        {
            EngineError?.Invoke(this, $"Audio capture interrupted: {e.Exception.Message}");
        }

        bool changed = false;
        lock (_syncLock)
        {
            if (_isStreaming)
            {
                CleanupLocked();
                _isStreaming = false;
                changed = true;
            }
        }

        if (changed)
        {
            StreamingStateChanged?.Invoke(this, false);
        }
    }

    private static MMDevice? ResolveCaptureDevice(MMDeviceEnumerator enumerator, string? captureDeviceId)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(captureDeviceId))
            {
                MMDevice specific = enumerator.GetDevice(captureDeviceId);
                if (specific.State == DeviceState.Active)
                {
                    return specific;
                }
                specific.Dispose();
            }

            return enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        }
        catch
        {
            return null;
        }
    }

    private void CleanupLocked()
    {
        if (_capture is not null)
        {
            _capture.DataAvailable -= OnCaptureDataAvailable;
            _capture.RecordingStopped -= OnCaptureRecordingStopped;
            try
            {
                _capture.StopRecording();
            }
            catch
            {
                // Ignore stop errors if device already disconnected.
            }
            _capture.Dispose();
            _capture = null;
        }

        foreach (DeviceAudioSink sink in _sinks.Values)
        {
            sink.Dispose();
        }
        _sinks.Clear();

        _captureMmDevice?.Dispose();
        _captureMmDevice = null;

        _enumerator?.Dispose();
        _enumerator = null;

        _captureFormat = null;
        CaptureDeviceId = null;
    }

    public void Dispose()
    {
        lock (_syncLock)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            CleanupLocked();
            _isStreaming = false;
        }
    }

    private sealed class DeviceAudioSink : IDisposable
    {
        private readonly AudioDeviceItem _model;
        private readonly MMDevice _mmDevice;
        private readonly BufferedWaveProvider _buffer;
        private readonly DelaySampleProvider _delayProvider;
        private readonly VolumeSampleProvider _volumeProvider;
        private readonly WasapiPlayer _output;
        private bool _disposed;

        public int RequestedSyncOffsetMs { get; set; }

        public event EventHandler<StoppedEventArgs>? PlaybackStopped
        {
            add => _output.PlaybackStopped += value;
            remove => _output.PlaybackStopped -= value;
        }

        public DeviceAudioSink(AudioDeviceItem model, MMDevice mmDevice, WaveFormat captureFormat, int latencyMs)
        {
            _model = model;
            _mmDevice = mmDevice;
            RequestedSyncOffsetMs = model.SyncOffsetMs;

            int clampedLatency = Math.Clamp(latencyMs, 20, 250);

            _buffer = new BufferedWaveProvider(captureFormat, TimeSpan.FromMilliseconds(1200))
            {
                DiscardOnBufferOverflow = true,
                ReadFully = true
            };

            ISampleProvider pipeline = _buffer.ToSampleProvider();

            using AudioClient audioClient = mmDevice.CreateAudioClient();
            WaveFormat mixFormat = audioClient.MixFormat;
            int targetChannels = Math.Max(1, mixFormat.Channels);
            int targetSampleRate = Math.Max(8000, mixFormat.SampleRate);

            pipeline = NormalizeChannels(pipeline, targetChannels);

            if (pipeline.WaveFormat.SampleRate != targetSampleRate)
            {
                pipeline = new WdlResamplingSampleProvider(pipeline, targetSampleRate);
            }

            _delayProvider = new DelaySampleProvider(pipeline, initialDelayMs: 0, maxDelayMs: 2200);
            _volumeProvider = new VolumeSampleProvider(_delayProvider)
            {
                Volume = (float)(Math.Clamp(model.EffectiveVolume, 0, 100) / 100.0)
            };

            _output = new WasapiPlayerBuilder()
                .WithDevice(mmDevice)
                .WithSharedMode()
                .WithEventSync()
                .WithLatency(clampedLatency)
                .WithMmcssThreadPriority("Pro Audio")
                .Build();
            _output.Init(_volumeProvider.ToWaveProvider());
        }

        public void Start()
        {
            _output.Play();
            _model.IsPlaying = true;
        }

        public void PushSamples(ReadOnlySpan<byte> buffer)
        {
            if (!_disposed)
            {
                _buffer.AddSamples(buffer);
            }
        }

        public void Clear()
        {
            if (!_disposed)
            {
                _buffer.ClearBuffer();
                _delayProvider.Clear();
            }
        }

        public void SetVolume(double effectiveVolume)
        {
            _volumeProvider.Volume = (float)(Math.Clamp(effectiveVolume, 0, 100) / 100.0);
        }

        public void SetDelayMs(int delayMs) => _delayProvider.SetDelayMs(delayMs);

        private static ISampleProvider NormalizeChannels(ISampleProvider source, int targetChannels)
        {
            int srcChannels = source.WaveFormat.Channels;
            if (srcChannels == targetChannels)
            {
                return source;
            }

            if (srcChannels == 1 && targetChannels == 2)
            {
                return new MonoToStereoSampleProvider(source);
            }

            var mux = new MultiplexingSampleProvider(new[] { source }, targetChannels);
            for (int outCh = 0; outCh < targetChannels; outCh++)
            {
                int inCh = outCh < srcChannels ? outCh : outCh % srcChannels;
                mux.ConnectInputToOutput(inCh, outCh);
            }
            return mux;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _model.IsPlaying = false;

            try
            {
                _output.Stop();
            }
            catch
            {
                // Ignore stop errors during teardown.
            }

            _output.Dispose();
            _mmDevice.Dispose();
        }
    }
}
