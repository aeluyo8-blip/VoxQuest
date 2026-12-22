using System.Text.Json;
using QuestDub.Core.Models;

namespace QuestDub.Core.Profiles;

/// <summary>
/// 多游戏 Profile 注册表：启动时扫描 profiles/*.json，支持按语音包 game_id 动态切换配置，
/// 并聚合全部已加载游戏的进程名供窗口自动发现使用。
/// </summary>
public sealed class ProfileRegistry
{
    public const string DefaultGameId = "hoyoverse.genshin_impact";
    private readonly Dictionary<string, GameProfile> _profiles = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, GameProfile> Profiles => _profiles;

    public static ProfileRegistry LoadFromDirectory(string dir)
    {
        var registry = new ProfileRegistry();
        if (!Directory.Exists(dir)) return registry;

        foreach (var file in Directory.EnumerateFiles(dir, "*.json", SearchOption.TopDirectoryOnly))
        {
            try
            {
                var p = JsonSerializer.Deserialize<GameProfile>(File.ReadAllText(file));
                if (p is not null && !string.IsNullOrWhiteSpace(p.GameId))
                    registry._profiles[p.GameId] = p;
            }
            catch
            {
                // 单份损坏配置跳过，不阻断启动
            }
        }
        return registry;
    }

    public GameProfile Resolve(string? gameId)
    {
        if (!string.IsNullOrWhiteSpace(gameId) && _profiles.TryGetValue(gameId, out var hit))
            return hit;
        if (_profiles.TryGetValue(DefaultGameId, out var fallback))
            return fallback;
        return _profiles.Values.FirstOrDefault() ?? new GameProfile { GameId = DefaultGameId };
    }

    /// <summary>聚合全部已加载 Profile 的进程名（自动剥离 .exe 后缀，大小写不敏感）。</summary>
    public HashSet<string> GetAllProcessNames()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in _profiles.Values)
        {
            foreach (var raw in p.ProcessNames ?? [])
            {
                var name = raw.Trim();
                if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    name = name[..^4];
                if (!string.IsNullOrEmpty(name))
                    set.Add(name);
            }
        }
        return set;
    }
}
