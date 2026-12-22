using Concentus;
using Concentus.Oggfile;
using NAudio;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace QuestDub.App.Services;

/// <summary>
/// 统一 48kHz 立体声浮点音频总线：
/// - 兼容 .opus（纯托管 Concentus.Oggfile 内存解码，零落盘）与 .wav（24kHz/48kHz 自动重采样，零文件锁）
/// - 样本级 20ms 线性淡出打断（最多保留 1 条淡出轨 + 1 条新轨，狂点切句零爆音/零叠加）
/// - 捕获 MmException 自动重建输出设备，防止耳机热插拔崩溃
/// </summary>
public sealed class AudioPlayerService : IDisposable
{
    private const int BusSampleRate = 48000;
    private const int BusChannels = 2;
    private static readonly WaveFormat BusFormat = WaveFormat.CreateIeeeFloatWaveFormat(BusSampleRate, BusChannels);

    private readonly object _gate = new();
    private MixingSampleProvider? _mixer;
    private WaveOutEvent? _output;
    private VoiceTrackProvider? _activeTrack;
    private VoiceTrackProvider? _fadingTrack;
    private volatile float _volume = 0.9f;
    private volatile float _playbackSpeed = 1.0f;
    private bool _disposed;

    public AudioPrefetchCache Cache { get; } = new();

    public float Volume
    {
        get => _volume;
        set
        {
            float clamped = Math.Clamp(value, 0f, 1f);
            _volume = clamped;
            var active = _activeTrack;
            if (active is not null) active.Gain = clamped;
        }
    }

    /// <summary>
    /// 播放倍速（0.25x ~ 3.0x，WSOLA 变速不变调，1.0x 直通零开销）。
    /// </summary>
    public float PlaybackSpeed
    {
        get => _playbackSpeed;
        set
        {
            float clamped = Math.Clamp(value, 0.25f, 3.0f);
            _playbackSpeed = clamped;
            Cache.OnSpeedChanged(clamped);
        }
    }

    public void PlayWavFile(string path, int fadeOutMs = 20)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        try
        {
            // 使用 FileShare.ReadWrite 一次性读入内存，绝不锁住后台 TTS 正在更新的本地文件
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var ms = new MemoryStream();
            fs.CopyTo(ms);
            PlayAudioBytes(ms.ToArray(), path, fadeOutMs);
        }
        catch { /* 忽略正在写入尚未就绪的文件 */ }
    }

    public void PlayMono48k(float[] mono48k, int fadeOutMs = 20)
    {
        if (mono48k.Length == 0 || _disposed) return;
        EnqueueTrack(mono48k, fadeOutMs);
    }

    public void PlayAudioBytes(byte[] bytes, string fileNameOrExt, int fadeOutMs = 20)
    {
        if (bytes.Length < 16 || _disposed) return;
        try
        {
            float[] mono48k = DecodeToMono48k(bytes, fileNameOrExt);
            if (mono48k.Length == 0) return;
            float speed = _playbackSpeed;
            if (Math.Abs(speed - 1.0f) >= 0.01f)
                mono48k = AudioTimeStretcher.StretchMono(mono48k, speed);
            EnqueueTrack(mono48k, fadeOutMs);
        }
        catch { /* 损坏音频安全忽略 */ }
    }

    /// <summary>
    /// 播放极短的柔和提示音（供“试听音量”按钮使用，无需外部音频文件）。
    /// </summary>
    public void PlayTestTone()
    {
        int frames = BusSampleRate / 6; // ~166ms
        var buf = new float[frames];
        for (int i = 0; i < frames; i++)
        {
            double t = (double)i / BusSampleRate;
            double env = Math.Sin(Math.PI * i / frames);
            buf[i] = (float)(0.28 * env * Math.Sin(2.0 * Math.PI * 523.25 * t));
        }
        EnqueueTrack(buf, 15);
    }

    public void FadeOutAndStop(int fadeOutMs = 20)
    {
        lock (_gate)
        {
            if (_activeTrack is not null)
            {
                _activeTrack.BeginFadeOut(fadeOutMs);
                _fadingTrack?.ForceKill();
                _fadingTrack = _activeTrack;
                _activeTrack = null;
            }
        }
    }

    private void EnqueueTrack(float[] mono48k, int fadeOutMs)
    {
        lock (_gate)
        {
            if (_disposed) return;
            EnsureBusInitializedLocked();
            if (_mixer is null) return;

            // 最多保留 1 条淡出轨，高频狂点时立即切掉更早的残余淡出轨
            if (_fadingTrack is not null)
            {
                _fadingTrack.ForceKill();
                _fadingTrack = null;
            }
            if (_activeTrack is not null)
            {
                _activeTrack.BeginFadeOut(fadeOutMs);
                _fadingTrack = _activeTrack;
                _activeTrack = null;
            }

            var track = new VoiceTrackProvider(mono48k, _volume);
            _activeTrack = track;
            _mixer.AddMixerInput(track);

            try
            {
                if (_output is not null && _output.PlaybackState != PlaybackState.Playing)
                    _output.Play();
            }
            catch (MmException)
            {
                RebuildBusLocked();
                if (_mixer is not null)
                {
                    _mixer.AddMixerInput(track);
                    try { _output?.Play(); } catch { }
                }
            }
        }
    }

    private void EnsureBusInitializedLocked()
    {
        if (_output is not null && _mixer is not null) return;
        RebuildBusLocked();
    }

    private void RebuildBusLocked()
    {
        try { _output?.Stop(); } catch { }
        try { _output?.Dispose(); } catch { }
        _output = null;
        _mixer = null;

        try
        {
            var mixer = new MixingSampleProvider(BusFormat) { ReadFully = true };
            var output = new WaveOutEvent { DesiredLatency = 65 };
            output.Init(mixer);
            output.Play();
            _mixer = mixer;
            _output = output;
        }
        catch
        {
            // 无可用音频输出设备时静默降级，不崩溃
            try { _output?.Dispose(); } catch { }
            _output = null;
            _mixer = null;
        }
    }

    internal static float[] DecodeToMono48k(byte[] bytes, string fileNameOrExt)
    {
        bool isOpus = fileNameOrExt.EndsWith(".opus", StringComparison.OrdinalIgnoreCase) ||
                      fileNameOrExt.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase) ||
                      (bytes.Length >= 4 && bytes[0] == (byte)'O' && bytes[1] == (byte)'g' && bytes[2] == (byte)'g' && bytes[3] == (byte)'S');
        return isOpus ? DecodeOpusToMono48k(bytes) : DecodeWavToMono48k(bytes);
    }

    internal static float[] DecodeOpusToStereo48k(byte[] opusBytes)
    {
        float[] mono = DecodeOpusToMono48k(opusBytes);
        var stereo = new float[mono.Length * 2];
        for (int i = 0; i < mono.Length; i++)
        {
            stereo[i * 2] = mono[i];
            stereo[i * 2 + 1] = mono[i];
        }
        return stereo;
    }

    internal static float[] DecodeOpusToMono48k(byte[] opusBytes)
    {
        int channels = DetectOpusChannels(opusBytes);
        using var ms = new MemoryStream(opusBytes, writable: false);
        IOpusDecoder decoder = OpusCodecFactory.CreateDecoder(BusSampleRate, channels);
        var ogg = new OpusOggReadStream(decoder, ms);
        var samples = new List<float>(BusSampleRate);

        try
        {
            while (ogg.HasNextPacket)
            {
                short[]? pcm = ogg.DecodeNextPacket();
                if (pcm is null || pcm.Length == 0) continue;

                if (channels == 1)
                {
                    for (int i = 0; i < pcm.Length; i++)
                        samples.Add(pcm[i] / 32768f);
                }
                else
                {
                    for (int i = 0; i + 1 < pcm.Length; i += 2)
                        samples.Add((pcm[i] + pcm[i + 1]) / 65536f);
                }
            }
        }
        finally
        {
            ogg.Close();
        }
        return samples.ToArray();
    }

    private static int DetectOpusChannels(byte[] bytes)
    {
        // 在 Ogg 首页查找 "OpusHead" 签名，偏移 +9 字节为声道数
        ReadOnlySpan<byte> sig = "OpusHead"u8;
        int limit = Math.Min(bytes.Length - 12, 256);
        for (int i = 0; i < limit; i++)
        {
            if (bytes.AsSpan(i, 8).SequenceEqual(sig))
            {
                byte ch = bytes[i + 9];
                return ch == 2 ? 2 : 1;
            }
        }
        return 1;
    }

    private static float[] DecodeWavToMono48k(byte[] wavBytes)
    {
        using var ms = new MemoryStream(wavBytes, writable: false);
        using var reader = new WaveFileReader(ms);
        ISampleProvider provider = reader.ToSampleProvider();

        if (provider.WaveFormat.Channels == 2)
            provider = new StereoToMonoSampleProvider(provider);
        else if (provider.WaveFormat.Channels > 2)
            provider = new MultiplexingSampleProvider(new[] { provider }, 1);

        if (provider.WaveFormat.SampleRate != BusSampleRate)
            provider = new WdlResamplingSampleProvider(provider, BusSampleRate);

        var list = new List<float>(BusSampleRate);
        var chunk = new float[8192];
        int read;
        while ((read = provider.Read(chunk, 0, chunk.Length)) > 0)
        {
            for (int i = 0; i < read; i++) list.Add(chunk[i]);
        }
        return list.ToArray();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            Cache.Clear();
            _activeTrack?.ForceKill();
            _fadingTrack?.ForceKill();
            _activeTrack = null;
            _fadingTrack = null;
            try { _output?.Stop(); } catch { }
            try { _output?.Dispose(); } catch { }
            _output = null;
            _mixer = null;
        }
    }

    private sealed class VoiceTrackProvider : ISampleProvider
    {
        private readonly float[] _monoData;
        private int _framePos;
        private volatile bool _killed;
        private volatile bool _fading;
        private int _fadeTotalFrames;
        private int _fadeRemainingFrames;
        public volatile float Gain;

        public WaveFormat WaveFormat => BusFormat;

        public VoiceTrackProvider(float[] mono48kData, float gain)
        {
            _monoData = mono48kData;
            Gain = gain;
        }

        public void BeginFadeOut(int fadeMs)
        {
            if (_fading || _killed) return;
            if (fadeMs <= 0)
            {
                _killed = true;
                return;
            }
            _fadeTotalFrames = Math.Max(1, BusSampleRate * fadeMs / 1000);
            _fadeRemainingFrames = _fadeTotalFrames;
            _fading = true;
        }

        public void ForceKill() => _killed = true;

        public int Read(float[] buffer, int offset, int count)
        {
            if (_killed || _framePos >= _monoData.Length) return 0;

            int requestedFrames = count / BusChannels;
            int availableFrames = _monoData.Length - _framePos;
            int framesToCopy = Math.Min(requestedFrames, availableFrames);
            float g = Gain;

            if (!_fading)
            {
                for (int i = 0; i < framesToCopy; i++)
                {
                    float s = _monoData[_framePos++] * g;
                    int dst = offset + i * BusChannels;
                    buffer[dst] = s;
                    buffer[dst + 1] = s;
                }
                return framesToCopy * BusChannels;
            }

            int framesWritten = 0;
            for (int i = 0; i < framesToCopy; i++)
            {
                if (_fadeRemainingFrames <= 0)
                {
                    _killed = true;
                    break;
                }
                float fade = (float)_fadeRemainingFrames / _fadeTotalFrames;
                float s = _monoData[_framePos++] * g * fade;
                int dst = offset + i * BusChannels;
                buffer[dst] = s;
                buffer[dst + 1] = s;
                _fadeRemainingFrames--;
                framesWritten++;
            }
            return framesWritten * BusChannels;
        }
    }
}
