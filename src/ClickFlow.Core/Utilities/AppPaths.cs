using System.IO;

namespace ClickFlow.Core.Utilities;

/// <summary>
/// 应用目录约定：录制文件默认统一保存在程序所在目录下的 recordings 文件夹。
/// 发布版即 exe 同级的 recordings；源码调试（dotnet run）时为构建输出目录下的 recordings。
/// </summary>
public static class AppPaths
{
    public const string RecordingsFolderName = "recordings";

    /// <summary>当前运行环境下的默认录制目录（绝对路径）。</summary>
    public static string RecordingsDirectory => ResolveRecordingsDirectory(AppContext.BaseDirectory);

    /// <summary>根据给定的程序目录解析默认录制目录（便于测试）。</summary>
    public static string ResolveRecordingsDirectory(string baseDirectory)
    {
        if (string.IsNullOrWhiteSpace(baseDirectory))
            baseDirectory = AppContext.BaseDirectory;

        return Path.Combine(Path.GetFullPath(baseDirectory), RecordingsFolderName);
    }

    /// <summary>确保默认录制目录存在并返回其路径；创建失败时抛出异常，由调用方处理。</summary>
    public static string EnsureRecordingsDirectory()
    {
        string dir = RecordingsDirectory;
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>全文搜索索引目录（元数据 + 文档正文内容），放在本机用户数据目录，不随漫游配置同步。</summary>
    public static string SearchIndexDirectory
    {
        get
        {
            string? dataRoot = DataRootOverride;
            return dataRoot != null
                ? Path.Combine(dataRoot, "search-index")
                : ResolveSearchIndexDirectory(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        }
    }

    /// <summary>知识库问答数据目录（向量缓存等），与全文索引同在本机用户数据目录下。</summary>
    public static string RagDataDirectory
    {
        get
        {
            string? dataRoot = DataRootOverride;
            return dataRoot != null
                ? Path.Combine(dataRoot, "rag-index")
                : ResolveRagDataDirectory(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        }
    }

    /// <summary>中英互译的译文缓存目录，与全文索引同在本机用户数据目录下。</summary>
    public static string TranslateCacheDirectory
    {
        get
        {
            string? dataRoot = DataRootOverride;
            return dataRoot != null
                ? Path.Combine(dataRoot, "translate-cache")
                : ResolveTranslateCacheDirectory(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        }
    }

    /// <summary>译文库目录：保存可被全文搜索索引的译文 Markdown 文件，位于本机用户数据目录下。</summary>
    public static string TranslationLibraryDirectory
    {
        get
        {
            string? dataRoot = DataRootOverride;
            return dataRoot != null
                ? Path.Combine(dataRoot, "translations")
                : ResolveTranslationLibraryDirectory(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        }
    }

    /// <summary>环境变量 CLICKFLOW_DATA_DIR 可整体重定向本机数据目录（用于自动化测试隔离真实数据）。</summary>
    private static string? DataRootOverride
    {
        get
        {
            string? overridden = Environment.GetEnvironmentVariable("CLICKFLOW_DATA_DIR");
            if (string.IsNullOrWhiteSpace(overridden)) return null;
            try { return Path.GetFullPath(overridden.Trim()); }
            catch { return null; }
        }
    }

    /// <summary>根据给定的本地应用数据目录解析全文索引目录（便于测试）。</summary>
    public static string ResolveSearchIndexDirectory(string localAppDataDirectory)
    {
        if (string.IsNullOrWhiteSpace(localAppDataDirectory))
            localAppDataDirectory = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(Path.GetFullPath(localAppDataDirectory), "ClickFlow", "search-index");
    }

    /// <summary>根据给定的本地应用数据目录解析知识库问答数据目录（便于测试）。</summary>
    public static string ResolveRagDataDirectory(string localAppDataDirectory)
    {
        if (string.IsNullOrWhiteSpace(localAppDataDirectory))
            localAppDataDirectory = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(Path.GetFullPath(localAppDataDirectory), "ClickFlow", "rag-index");
    }

    /// <summary>根据给定的本地应用数据目录解析中英互译译文缓存目录（便于测试）。</summary>
    public static string ResolveTranslateCacheDirectory(string localAppDataDirectory)
    {
        if (string.IsNullOrWhiteSpace(localAppDataDirectory))
            localAppDataDirectory = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(Path.GetFullPath(localAppDataDirectory), "ClickFlow", "translate-cache");
    }

    /// <summary>根据给定的本地应用数据目录解析译文库目录（便于测试）。</summary>
    public static string ResolveTranslationLibraryDirectory(string localAppDataDirectory)
    {
        if (string.IsNullOrWhiteSpace(localAppDataDirectory))
            localAppDataDirectory = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(Path.GetFullPath(localAppDataDirectory), "ClickFlow", "translations");
    }

    /// <summary>判断文件是否位于默认录制目录中。</summary>
    public static bool IsInRecordingsDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            string dir = Path.GetFullPath(RecordingsDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string full = Path.GetFullPath(path);
            return full.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>用于界面提示的短路径：位于默认录制目录时显示为 recordings\文件名。</summary>
    public static string GetDisplayPath(string path)
    {
        return IsInRecordingsDirectory(path)
            ? Path.Combine(RecordingsFolderName, Path.GetFileName(path))
            : path;
    }
}
