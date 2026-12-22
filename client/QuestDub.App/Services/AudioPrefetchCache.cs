using QuestDub.Core.Models;

namespace QuestDub.App.Services;

public readonly record struct AudioCacheKey(string PackId, string LineId);

/// <summary>
/// 线程安全、按 (PackId, LineId) 索引的两级前瞻预热缓存（绝非 FIFO 播放队列，狂点跳句绝不串播）：
/// - L1：48kHz 单声道原始解码 PCM（与倍速无关，内存较立体声减半）
/// - L2：当前倍速下 WSOLA 拉伸后的 48kHz 单声道成品缓冲（1.0x 直通 L1 不重复存储）
/// - 切倍速时仅清空 L2 保留 L1；LRU 上限默认 12 条，防止内存膨胀
/// </summary>
public sealed class AudioPrefetchCache
{
    private const int DefaultMaxEntries = 12;

    private readonly object _gate = new();
    private readonly int _maxEntries;

    private readonly Dictionary<AudioCacheKey, (float[] Data, LinkedListNode<AudioCacheKey> Node)> _l1 = new();
    private readonly LinkedList<AudioCacheKey> _l1Lru = new();

    private readonly Dictionary<AudioCacheKey, (float[] Data, LinkedListNode<AudioCacheKey> Node)> _l2 = new();
    private readonly LinkedList<AudioCacheKey> _l2Lru = new();

    private float _currentSpeed = 1.0f;
    private long _readyHits;
    private long _rawHits;
    private long _misses;

    public AudioPrefetchCache(int maxEntries = DefaultMaxEntries)
        => _maxEntries = Math.Max(1, maxEntries);

    public long ReadyHits => Interlocked.Read(ref _readyHits);
    public long RawHits => Interlocked.Read(ref _rawHits);
    public long Misses => Interlocked.Read(ref _misses);
    public int L1Count { get { lock (_gate) return _l1.Count; } }
    public int L2Count { get { lock (_gate) return _l2.Count; } }

    public bool TryGetReadyMono48k(AudioCacheKey key, float speed, out float[] mono48k)
    {
        float clamped = Math.Clamp(speed, 0.25f, 3.0f);
        lock (_gate)
        {
            if (Math.Abs(clamped - 1.0f) < 0.01f)
            {
                if (TryGetLocked(_l1, _l1Lru, key, out mono48k))
                {
                    Interlocked.Increment(ref _readyHits);
                    return true;
                }
                Interlocked.Increment(ref _misses);
                return false;
            }

            if (Math.Abs(clamped - _currentSpeed) < 0.01f && TryGetLocked(_l2, _l2Lru, key, out mono48k))
            {
                Interlocked.Increment(ref _readyHits);
                return true;
            }

            Interlocked.Increment(ref _misses);
            mono48k = Array.Empty<float>();
            return false;
        }
    }

    public bool TryGetRawMono48k(AudioCacheKey key, out float[] rawMono48k)
    {
        lock (_gate)
        {
            if (TryGetLocked(_l1, _l1Lru, key, out rawMono48k))
            {
                Interlocked.Increment(ref _rawHits);
                return true;
            }
            rawMono48k = Array.Empty<float>();
            return false;
        }
    }

    public void PutL1(AudioCacheKey key, float[] rawMono48k)
    {
        if (rawMono48k.Length == 0) return;
        lock (_gate)
        {
            PutLocked(_l1, _l1Lru, key, rawMono48k);
        }
    }

    public void PutL2(AudioCacheKey key, float speed, float[] stretchedMono48k)
    {
        if (stretchedMono48k.Length == 0) return;
        float clamped = Math.Clamp(speed, 0.25f, 3.0f);
        if (Math.Abs(clamped - 1.0f) < 0.01f) return;

        lock (_gate)
        {
            // 防呆：若后台拉伸期间用户已切倍速，直接丢弃旧倍速成品，绝不写脏 L2
            if (Math.Abs(clamped - _currentSpeed) >= 0.01f) return;
            PutLocked(_l2, _l2Lru, key, stretchedMono48k);
        }
    }

    /// <summary>倍速变化：只清 L2 并更新当前倍速，保留 L1 原始解码结果。</summary>
    public void OnSpeedChanged(float newSpeed)
    {
        float clamped = Math.Clamp(newSpeed, 0.25f, 3.0f);
        lock (_gate)
        {
            if (Math.Abs(_currentSpeed - clamped) < 0.01f) return;
            _currentSpeed = clamped;
            _l2.Clear();
            _l2Lru.Clear();
        }
    }

    public void InvalidatePack(string packId)
    {
        if (string.IsNullOrWhiteSpace(packId)) return;
        lock (_gate)
        {
            RemoveByPackLocked(_l1, _l1Lru, packId);
            RemoveByPackLocked(_l2, _l2Lru, packId);
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _l1.Clear();
            _l1Lru.Clear();
            _l2.Clear();
            _l2Lru.Clear();
        }
    }

    /// <summary>
    /// 后台异步预热候选台词列表（NextIds 分支 + 顺延 N 句）：优先补齐 L1，非 1.0x 时顺带预热 L2。
    /// </summary>
    public Task PrefetchAsync(
        string packId,
        IReadOnlyList<DialogueLine> candidates,
        Func<DialogueLine, (byte[] Bytes, string Ext)?> reader,
        float speed,
        CancellationToken ct)
    {
        if (candidates.Count == 0 || ct.IsCancellationRequested)
            return Task.CompletedTask;

        float capturedSpeed = Math.Clamp(speed, 0.25f, 3.0f);
        return Task.Run(() =>
        {
            foreach (var line in candidates)
            {
                if (ct.IsCancellationRequested) break;
                if (string.IsNullOrWhiteSpace(line.Audio)) continue;

                var key = new AudioCacheKey(packId, line.Id);
                try
                {
                    if (!TryPeekRaw(key, out float[] rawMono))
                    {
                        var payload = reader(line);
                        if (payload is null || payload.Value.Bytes.Length < 16) continue;
                        if (ct.IsCancellationRequested) break;

                        rawMono = AudioPlayerService.DecodeToMono48k(payload.Value.Bytes, payload.Value.Ext);
                        if (rawMono.Length == 0) continue;
                        PutL1(key, rawMono);
                    }

                    if (Math.Abs(capturedSpeed - 1.0f) >= 0.01f && !TryPeekL2(key, capturedSpeed))
                    {
                        if (ct.IsCancellationRequested) break;
                        float[] stretched = AudioTimeStretcher.StretchMono(rawMono, capturedSpeed);
                        PutL2(key, capturedSpeed, stretched);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    // 单条预热失败不影响其余候选句
                }
            }
        }, ct);
    }

    private bool TryPeekRaw(AudioCacheKey key, out float[] rawMono)
    {
        lock (_gate)
        {
            if (_l1.TryGetValue(key, out var entry))
            {
                rawMono = entry.Data;
                return true;
            }
            rawMono = Array.Empty<float>();
            return false;
        }
    }

    private bool TryPeekL2(AudioCacheKey key, float speed)
    {
        lock (_gate)
        {
            return Math.Abs(speed - _currentSpeed) < 0.01f && _l2.ContainsKey(key);
        }
    }

    private static bool TryGetLocked(
        Dictionary<AudioCacheKey, (float[] Data, LinkedListNode<AudioCacheKey> Node)> dict,
        LinkedList<AudioCacheKey> lru,
        AudioCacheKey key,
        out float[] data)
    {
        if (dict.TryGetValue(key, out var entry))
        {
            if (entry.Node != lru.First)
            {
                lru.Remove(entry.Node);
                lru.AddFirst(entry.Node);
            }
            data = entry.Data;
            return true;
        }
        data = Array.Empty<float>();
        return false;
    }

    private void PutLocked(
        Dictionary<AudioCacheKey, (float[] Data, LinkedListNode<AudioCacheKey> Node)> dict,
        LinkedList<AudioCacheKey> lru,
        AudioCacheKey key,
        float[] data)
    {
        if (dict.TryGetValue(key, out var existing))
        {
            lru.Remove(existing.Node);
            var node = lru.AddFirst(key);
            dict[key] = (data, node);
            return;
        }

        while (dict.Count >= _maxEntries && lru.Last is not null)
        {
            var oldest = lru.Last.Value;
            lru.RemoveLast();
            dict.Remove(oldest);
        }

        var newNode = lru.AddFirst(key);
        dict[key] = (data, newNode);
    }

    private static void RemoveByPackLocked(
        Dictionary<AudioCacheKey, (float[] Data, LinkedListNode<AudioCacheKey> Node)> dict,
        LinkedList<AudioCacheKey> lru,
        string packId)
    {
        var toRemove = new List<AudioCacheKey>();
        foreach (var k in dict.Keys)
        {
            if (string.Equals(k.PackId, packId, StringComparison.OrdinalIgnoreCase))
                toRemove.Add(k);
        }
        foreach (var k in toRemove)
        {
            if (dict.Remove(k, out var entry))
                lru.Remove(entry.Node);
        }
    }
}
