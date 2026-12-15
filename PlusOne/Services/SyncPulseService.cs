using System;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace PlusOne.Services;

/// <summary>
/// Generates a gentle rhythmic calibration click onto the capture endpoint so listeners can
/// align Bluetooth and wired headsets by ear through the active AudioSyncEngine pipeline.
/// </summary>
public sealed class SyncPulseService : IDisposable
{
    private readonly object _lock = new();
    private WasapiPlayer? _player;
    private MMDevice? _device;
    private MMDeviceEnumerator? _enumerator;
    private Timer? _pulseTimer;
    private bool _isPlaying;
    private bool _disposed;

    public bool IsPlaying => _isPlaying;

    public event EventHandler<bool>? PlayingStateChanged;

    public void Start(string? targetDeviceId = null)
    {
        lock (_lock)
        {
            if (_disposed || _isPlaying)
            {
                return;
            }

            try
            {
                _enumerator = new MMDeviceEnumerator();
                _device = string.IsNullOrWhiteSpace(targetDeviceId)
                    ? _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)
                    : _enumerator.GetDevice(targetDeviceId);

                var provider = new PulseWaveProvider();
                _player = new WasapiPlayerBuilder()
                    .WithDevice(_device)
                    .WithSharedMode()
                    .WithEventSync()
                    .WithLatency(40)
                    .Build();
                _player.Init(provider.ToWaveProvider());
                _player.Play();

                _isPlaying = true;
                _pulseTimer = new Timer(_ => provider.TriggerPulse(), null, 50, 900);
            }
            catch
            {
                StopLocked();
                throw;
            }
        }

        PlayingStateChanged?.Invoke(this, true);
    }

    public void Stop()
    {
        bool wasPlaying;
        lock (_lock)
        {
            wasPlaying = _isPlaying;
            StopLocked();
        }

        if (wasPlaying)
        {
            PlayingStateChanged?.Invoke(this, false);
        }
    }

    private void StopLocked()
    {
        _isPlaying = false;
        _pulseTimer?.Dispose();
        _pulseTimer = null;

        try
        {
            _player?.Stop();
        }
        catch
        {
            // Ignore teardown stop failures.
        }

        _player?.Dispose();
        _player = null;

        _device?.Dispose();
        _device = null;

        _enumerator?.Dispose();
        _enumerator = null;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            StopLocked();
        }
    }

    private sealed class PulseWaveProvider : ISampleProvider
    {
        private const int SampleRate = 48000;
        private const int PulseSamples = 2160; // ~45 ms crisp click
        private volatile int _remainingSamples;
        private int _pulsePosition;

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, 2);

        public void TriggerPulse()
        {
            _pulsePosition = 0;
            _remainingSamples = PulseSamples;
        }

        public int Read(float[] buffer, int offset, int count)
            => Read(buffer.AsSpan(offset, count));

        public int Read(Span<float> buffer)
        {
            buffer.Clear();
            int remaining = _remainingSamples;
            if (remaining <= 0)
            {
                return buffer.Length;
            }

            int frames = buffer.Length / 2;
            int activeFrames = Math.Min(frames, remaining);

            for (int i = 0; i < activeFrames; i++)
            {
                double t = _pulsePosition / (double)SampleRate;
                double envelope = Math.Exp(-_pulsePosition / 450.0);
                float sample = (float)(Math.Sin(2.0 * Math.PI * 880.0 * t) * 0.28 * envelope);

                buffer[i * 2] = sample;
                buffer[i * 2 + 1] = sample;
                _pulsePosition++;
            }

            _remainingSamples = Math.Max(0, remaining - activeFrames);
            return buffer.Length;
        }
    }
}
