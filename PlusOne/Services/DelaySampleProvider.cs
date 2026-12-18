using System;
using NAudio.Wave;

namespace PlusOne.Services;

/// <summary>
/// Thread-safe circular ring buffer ISampleProvider that applies a dynamically adjustable millisecond delay.
/// </summary>
public sealed class DelaySampleProvider : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly float[] _ringBuffer;
    private readonly object _lock = new();
    private readonly int _maxDelaySamples;

    private int _writeIndex;
    private int _readIndex;
    private int _bufferedSamples;
    private int _targetDelaySamples;
    private float[] _scratch = Array.Empty<float>();

    public WaveFormat WaveFormat => _source.WaveFormat;

    public int DelayMs { get; private set; }

    public DelaySampleProvider(ISampleProvider source, int initialDelayMs = 0, int maxDelayMs = 2200)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        int channels = Math.Max(1, source.WaveFormat.Channels);
        int sampleRate = Math.Max(8000, source.WaveFormat.SampleRate);

        _maxDelaySamples = (int)((long)sampleRate * channels * Math.Clamp(maxDelayMs, 100, 4000) / 1000L);
        // Allocate enough ring capacity for max delay + typical read chunk size.
        int bufferSize = _maxDelaySamples + sampleRate * channels;
        _ringBuffer = new float[bufferSize];

        SetDelayMs(initialDelayMs);
    }

    public void SetDelayMs(int delayMs)
    {
        int clampedMs = Math.Max(0, delayMs);
        int channels = WaveFormat.Channels;
        int sampleRate = WaveFormat.SampleRate;
        int samples = (int)((long)sampleRate * channels * clampedMs / 1000L);
        // Align to channel frame boundary so left/right channels never swap.
        samples -= samples % channels;
        samples = Math.Clamp(samples, 0, _maxDelaySamples);

        lock (_lock)
        {
            DelayMs = clampedMs;
            _targetDelaySamples = samples;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _writeIndex = 0;
            _readIndex = 0;
            _bufferedSamples = 0;
        }
    }

    public int Read(float[] buffer, int offset, int count)
        => Read(buffer.AsSpan(offset, count));

    public int Read(Span<float> buffer)
    {
        int count = buffer.Length;
        if (count <= 0)
        {
            return 0;
        }

        if (_scratch.Length < count)
        {
            _scratch = new float[count];
        }

        int sourceRead = _source.Read(_scratch.AsSpan(0, count));

        lock (_lock)
        {
            int len = _ringBuffer.Length;

            // Write incoming samples into the ring buffer.
            for (int i = 0; i < sourceRead; i++)
            {
                _ringBuffer[_writeIndex] = _scratch[i];
                _writeIndex = (_writeIndex + 1) % len;
            }
            _bufferedSamples = Math.Min(_bufferedSamples + sourceRead, len);

            int channels = WaveFormat.Channels;
            int outIndex = 0;

            // If buffered audio is below target delay, emit silence until target delay builds up.
            while (outIndex < count && _bufferedSamples < _targetDelaySamples + (count - outIndex))
            {
                int frameRemaining = Math.Min(channels, count - outIndex);
                for (int c = 0; c < frameRemaining; c++)
                {
                    buffer[outIndex++] = 0f;
                }
            }

            // If buffered audio exceeds target delay (e.g., delay was reduced), drop excess frames cleanly.
            int desiredBuffered = _targetDelaySamples + (count - outIndex);
            if (_bufferedSamples > desiredBuffered + channels * 64)
            {
                int excess = _bufferedSamples - desiredBuffered;
                excess -= excess % channels;
                if (excess > 0)
                {
                    _readIndex = (_readIndex + excess) % len;
                    _bufferedSamples -= excess;
                }
            }

            // Read delayed samples out to the playback buffer.
            while (outIndex < count && _bufferedSamples > 0)
            {
                buffer[outIndex++] = _ringBuffer[_readIndex];
                _readIndex = (_readIndex + 1) % len;
                _bufferedSamples--;
            }

            // Zero-fill any remaining tail.
            while (outIndex < count)
            {
                buffer[outIndex++] = 0f;
            }
        }

        return count;
    }
}
