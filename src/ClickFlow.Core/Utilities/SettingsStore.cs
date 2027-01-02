using System.Text;
using System.Text.Json;
using ClickFlow.Core.Models;

namespace ClickFlow.Core.Utilities;

public static class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    /// <summary>设置文件路径；环境变量 CLICKFLOW_SETTINGS_PATH 可覆盖（用于自动化测试时隔离用户配置）。</summary>
    public static string DefaultPath
    {
        get
        {
            string? overridden = Environment.GetEnvironmentVariable("CLICKFLOW_SETTINGS_PATH");
            if (!string.IsNullOrWhiteSpace(overridden))
            {
                try { return Path.GetFullPath(overridden.Trim()); }
                catch { /* 非法覆盖路径时回退默认位置 */ }
            }
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "ClickFlow",
                "settings.json");
        }
    }

    /// <summary>加载设置；文件不存在或损坏时返回默认设置，不抛异常。</summary>
    public static AppSettings Load(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            if (!File.Exists(path))
                return AppSettings.Defaults();
            string json = File.ReadAllText(path, Encoding.UTF8);
            var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            if (settings == null)
                return AppSettings.Defaults();
            settings.Normalize();
            return settings;
        }
        catch
        {
            return AppSettings.Defaults();
        }
    }

    /// <summary>保存设置（原子替换）。失败时抛出异常，由调用方提示用户。</summary>
    public static void Save(AppSettings settings, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        path ??= DefaultPath;
        string fullPath = Path.GetFullPath(path);
        string? dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string json = JsonSerializer.Serialize(settings, JsonOptions);
        string tempPath = fullPath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            File.WriteAllText(tempPath, json, new UTF8Encoding(false));
            File.Move(tempPath, fullPath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
            catch
            {
                // 忽略临时文件清理异常
            }
        }
    }
}
