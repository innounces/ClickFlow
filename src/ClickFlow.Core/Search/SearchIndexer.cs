using System.Diagnostics;
using System.IO;

namespace ClickFlow.Core.Search;

/// <summary>
/// 索引器：扫描所有搜索范围内的文件，与已有索引做增量对比，只解析新增/变化/内容缺失的文件，
/// 删除失效条目，并把可用文档汇总成只读 <see cref="SearchSnapshot"/> 供 <see cref="SearchEngine"/> 检索。
/// 同一实例同一时间只执行一次刷新（内部串行化）。
/// </summary>
public sealed class SearchIndexer
{
    private const int ProgressIntervalMs = 120;

    private readonly SearchIndexStore _store;
    private readonly Func<IReadOnlyList<string>> _foldersProvider;
    private readonly LegacyTextExtractor? _legacyExtractor;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, SearchIndexEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IndexedDocument> _docs = new(StringComparer.OrdinalIgnoreCase);
    private SearchSnapshot _snapshot = SearchSnapshot.Empty;

    public SearchIndexer(SearchIndexStore store, Func<IReadOnlyList<string>> foldersProvider, LegacyTextExtractor? legacyExtractor = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _foldersProvider = foldersProvider ?? throw new ArgumentNullException(nameof(foldersProvider));
        _legacyExtractor = legacyExtractor;

        foreach (var entry in _store.LoadIndex())
        {
            try
            {
                string full = Path.GetFullPath(entry.Path);
                entry.Path = full;
                _entries[full] = entry;
            }
            catch
            {
                // 忽略非法路径条目
            }
        }
    }

    /// <summary>最近一次刷新得到的检索快照（可安全地跨线程读取）。</summary>
    public SearchSnapshot CurrentSnapshot => Volatile.Read(ref _snapshot);

    /// <summary>
    /// 刷新索引。rebuild=true 时清空现有索引重新解析全部文件；否则只处理新增、修改、删除与内容缺失的文件。
    /// 解析取消时已完成的进度会保留，并抛出 <see cref="OperationCanceledException"/>。
    /// </summary>
    public async Task<SearchSnapshot> RefreshAsync(bool rebuild = false, Action<SearchIndexProgress>? progress = null, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => RefreshCore(rebuild, progress, ct), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private SearchSnapshot RefreshCore(bool rebuild, Action<SearchIndexProgress>? progress, CancellationToken ct)
    {
        if (rebuild)
        {
            _entries.Clear();
            _docs.Clear();
            _store.ClearContent();
            TrySaveIndex();
        }

        var folders = NormalizeFolders(_foldersProvider());
        progress?.Invoke(new SearchIndexProgress { Scanning = true, FilesFound = 0, ToExtract = 0, Extracted = 0 });

        // 1. 扫描文件
        var found = new Dictionary<string, (long Size, long Ticks)>(StringComparer.OrdinalIgnoreCase);
        var enumOptions = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
            ReturnSpecialDirectories = false,
            MaxRecursionDepth = 64
        };

        foreach (string folder in folders)
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(folder)) continue;
            try
            {
                foreach (string file in Directory.EnumerateFiles(folder, "*", enumOptions))
                {
                    ct.ThrowIfCancellationRequested();
                    if (!SearchDocumentTypes.TryGetKind(file, out _)) continue;

                    string full;
                    try { full = Path.GetFullPath(file); }
                    catch { continue; }
                    if (IsInsideStore(full)) continue;

                    try
                    {
                        var info = new FileInfo(full);
                        if (!info.Exists) continue;
                        found[full] = (info.Length, info.LastWriteTimeUtc.Ticks);
                    }
                    catch
                    {
                        // 忽略单个文件的元数据读取失败
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // 整个目录不可访问时跳过
            }
        }

        // 2. 移除已不存在的文件
        var removed = new List<string>();
        foreach (string path in _entries.Keys)
        {
            if (!found.ContainsKey(path)) removed.Add(path);
        }
        foreach (string path in removed)
        {
            if (_entries.TryGetValue(path, out var old)) _store.DeleteContent(old.ContentFile);
            _entries.Remove(path);
            _docs.Remove(path);
        }

        // 3. 找出需要解析的文件：新增、大小/修改时间变化、或索引内容文件丢失
        var toExtract = new List<string>();
        foreach (var (path, meta) in found)
        {
            ct.ThrowIfCancellationRequested();
            if (_entries.TryGetValue(path, out var entry) &&
                entry.Size == meta.Size &&
                entry.LastWriteUtcTicks == meta.Ticks)
            {
                bool needsRepair = entry.Status == SearchIndexStatus.Ok && !_store.HasContent(entry.ContentFile);
                if (!needsRepair) continue;
            }
            toExtract.Add(path);
        }
        // 最近修改的优先解析，新文件更快可搜
        toExtract.Sort((a, b) => found[b].Ticks.CompareTo(found[a].Ticks));

        int total = toExtract.Count;
        int done = 0;
        bool dirty = removed.Count > 0 || total > 0;
        progress?.Invoke(new SearchIndexProgress
        {
            FilesFound = found.Count,
            ToExtract = total,
            Extracted = 0,
            CurrentFile = total > 0 ? toExtract[0] : null
        });

        var throttle = Stopwatch.StartNew();
        try
        {
            foreach (string path in toExtract)
            {
                ct.ThrowIfCancellationRequested();
                var meta = found[path];
                _entries.TryGetValue(path, out var oldEntry);
                _docs.Remove(path);
                if (oldEntry != null) _store.DeleteContent(oldEntry.ContentFile);

                var result = DocumentExtractor.Extract(path, _legacyExtractor, ct);
                var entry = new SearchIndexEntry
                {
                    Path = path,
                    Size = meta.Size,
                    LastWriteUtcTicks = meta.Ticks
                };

                if (result.Status == SearchExtractStatus.Ok)
                {
                    entry.Status = SearchIndexStatus.Ok;
                    entry.ContentFile = _store.WriteContent(path, result.Text);
                    entry.CharCount = result.Text.Length;
                    try
                    {
                        _store.WriteSections(entry.ContentFile, result.Sections);
                    }
                    catch
                    {
                        // 位置信息写入失败不影响全文检索，仅知识库问答会缺少页码范围
                    }
                    _docs[path] = new IndexedDocument
                    {
                        Entry = entry,
                        Text = result.Text,
                        Name = Path.GetFileName(path),
                        Folder = Path.GetDirectoryName(path) ?? ""
                    };
                }
                else if (result.Status == SearchExtractStatus.NoText)
                {
                    entry.Status = SearchIndexStatus.NoText;
                }
                else
                {
                    entry.Status = SearchIndexStatus.Failed;
                    entry.Error = TruncateError(result.Error);
                }

                _entries[path] = entry;
                done++;

                bool last = done == total;
                if (last || throttle.ElapsedMilliseconds >= ProgressIntervalMs)
                {
                    throttle.Restart();
                    progress?.Invoke(new SearchIndexProgress
                    {
                        FilesFound = found.Count,
                        ToExtract = total,
                        Extracted = done,
                        CurrentFile = path
                    });
                }
                if (done % 25 == 0) TrySaveIndex();
            }
        }
        catch (OperationCanceledException)
        {
            TrySaveIndex();
            throw;
        }

        if (dirty) TrySaveIndex();
        return BuildSnapshot();
    }

    private SearchSnapshot BuildSnapshot()
    {
        var docs = new List<IndexedDocument>(_entries.Count);
        var broken = new List<string>();
        int noText = 0, failed = 0;

        foreach (var entry in _entries.Values)
        {
            if (entry.Status == SearchIndexStatus.Ok)
            {
                if (_docs.TryGetValue(entry.Path, out var cached) && ReferenceEquals(cached.Entry, entry))
                {
                    docs.Add(cached);
                    continue;
                }

                string? text = _store.ReadContent(entry.ContentFile);
                if (text == null)
                {
                    // 内容文件丢失：移除条目，下次刷新会重新解析
                    broken.Add(entry.Path);
                    continue;
                }

                var doc = new IndexedDocument
                {
                    Entry = entry,
                    Text = text,
                    Name = Path.GetFileName(entry.Path),
                    Folder = Path.GetDirectoryName(entry.Path) ?? ""
                };
                _docs[entry.Path] = doc;
                docs.Add(doc);
            }
            else if (entry.Status == SearchIndexStatus.NoText)
            {
                noText++;
            }
            else
            {
                failed++;
            }
        }

        if (broken.Count > 0)
        {
            foreach (string path in broken)
            {
                _entries.Remove(path);
                _docs.Remove(path);
            }
        }

        var snapshot = new SearchSnapshot(docs, noText, failed);
        Volatile.Write(ref _snapshot, snapshot);
        TrySaveIndex();
        TryPruneOrphans();
        return snapshot;
    }

    private void TrySaveIndex()
    {
        try
        {
            _store.SaveIndex(_entries.Values);
        }
        catch
        {
            // 索引持久化失败不影响本次搜索，下次刷新会重试
        }
    }

    private void TryPruneOrphans()
    {
        try
        {
            _store.PruneContent(_entries.Values
                .Where(e => e.Status == SearchIndexStatus.Ok && e.ContentFile.Length > 0)
                .Select(e => e.ContentFile));
        }
        catch
        {
            // 忽略清理失败
        }
    }

    private bool IsInsideStore(string path)
    {
        string dir = _store.Directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                     + Path.DirectorySeparatorChar;
        return path.StartsWith(dir, StringComparison.OrdinalIgnoreCase);
    }

    private static List<string> NormalizeFolders(IReadOnlyList<string>? folders)
    {
        var result = new List<string>();
        if (folders == null) return result;
        foreach (string folder in folders)
        {
            if (string.IsNullOrWhiteSpace(folder)) continue;
            try
            {
                string full = Path.GetFullPath(folder.Trim());
                string root = Path.GetPathRoot(full) ?? "";
                if (!string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
                    full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (full.Length == 0) continue;
                if (!result.Contains(full, StringComparer.OrdinalIgnoreCase)) result.Add(full);
            }
            catch
            {
                // 忽略非法目录
            }
        }
        return result;
    }

    private static string TruncateError(string? error)
    {
        string text = (error ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        if (text.Length == 0) return "解析失败";
        return text.Length > 180 ? text[..180] + "…" : text;
    }
}
