using System.Security.Cryptography;
using System.Text;
using ClickFlow.Core.Models;

namespace ClickFlow.Core.Translate;

/// <summary>
/// 译文磁盘缓存：每个条目一个 UTF-8 文本文件，文件名由「方向 + 模型 + 专业领域 + 原文」的 SHA-256 派生。
/// 仅缓存成功译文；读写失败一律按未命中 / 忽略处理，不影响正常翻译。
/// </summary>
public sealed class TranslationCache
{
    public const int DefaultMaxEntries = 5000;
    private const int KeyHexLength = 32; // 128 位指纹，足以避免碰撞

    private readonly string _directory;
    private readonly int _maxEntries;
    private readonly Dictionary<string, string> _memory = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private int _diskCount = -1;

    public TranslationCache(string directory, int maxEntries = DefaultMaxEntries)
    {
        if (string.IsNullOrWhiteSpace(directory)) throw new ArgumentException("缓存目录不能为空", nameof(directory));
        _directory = Path.GetFullPath(directory);
        _maxEntries = Math.Max(100, maxEntries);
    }

    public string DirectoryPath => _directory;

    /// <summary>由模型、方向、专业领域与原文生成缓存键（小写十六进制，32 字符）。</summary>
    public static string MakeKey(string? model, TranslateDirection direction, string? domain, string? text)
    {
        string payload = $"{(int)direction}\n{(model ?? "").Trim()}\n{(domain ?? "").Trim()}\n{text ?? ""}";
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(hash.AsSpan(0, KeyHexLength / 2)).ToLowerInvariant();
    }

    public bool TryGet(string? key, out string translation)
    {
        translation = "";
        if (!IsValidKey(key)) return false;
        lock (_gate)
        {
            if (_memory.TryGetValue(key!, out string? cached))
            {
                translation = cached;
                return true;
            }
            try
            {
                string path = EntryPath(key!);
                if (!File.Exists(path)) return false;
                string value = File.ReadAllText(path, Encoding.UTF8).Trim();
                if (value.Length == 0) return false;
                _memory[key!] = value;
                translation = value;
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    public void Set(string? key, string? translation)
    {
        if (!IsValidKey(key)) return;
        string value = (translation ?? "").Trim();
        if (value.Length == 0) return;

        lock (_gate)
        {
            _memory[key!] = value;
            string? temp = null;
            try
            {
                Directory.CreateDirectory(_directory);
                string path = EntryPath(key!);
                temp = path + "." + Guid.NewGuid().ToString("N")[..6] + ".tmp";
                File.WriteAllText(temp, value, new UTF8Encoding(false));
                File.Move(temp, path, overwrite: true);
                if (_diskCount >= 0) _diskCount++;
                if (CountOnDisk() > _maxEntries) PruneOldest();
            }
            catch
            {
                try
                {
                    if (temp != null && File.Exists(temp)) File.Delete(temp);
                }
                catch
                {
                    // 忽略临时文件清理失败
                }
            }
        }
    }

    /// <summary>清空内存与磁盘上的全部译文缓存。</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _memory.Clear();
            _diskCount = 0;
            try
            {
                if (!Directory.Exists(_directory)) return;
                foreach (string file in Directory.EnumerateFiles(_directory))
                {
                    try { File.Delete(file); } catch { /* 单个文件被占用时跳过 */ }
                }
            }
            catch
            {
                // 目录不可访问时忽略
            }
        }
    }

    /// <summary>磁盘上现有的缓存条目数。</summary>
    public int CountOnDisk()
    {
        lock (_gate)
        {
            if (_diskCount >= 0) return _diskCount;
            try
            {
                _diskCount = Directory.Exists(_directory) ? Directory.GetFiles(_directory, "*.txt").Length : 0;
            }
            catch
            {
                _diskCount = 0;
            }
            return _diskCount;
        }
    }

    private void PruneOldest()
    {
        try
        {
            var files = new DirectoryInfo(_directory).GetFiles("*.txt");
            int removeCount = Math.Max(1, files.Length - (int)(_maxEntries * 0.8));
            foreach (var file in files.OrderBy(f => f.LastWriteTimeUtc).Take(removeCount))
            {
                try { file.Delete(); } catch { /* 忽略 */ }
            }
        }
        catch
        {
            // 清理失败不影响使用
        }
        _diskCount = -1;
    }

    private static bool IsValidKey(string? key)
    {
        if (string.IsNullOrEmpty(key) || key.Length != KeyHexLength) return false;
        foreach (char c in key)
        {
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
        }
        return true;
    }

    private string EntryPath(string key) => Path.Combine(_directory, key + ".txt");
}
