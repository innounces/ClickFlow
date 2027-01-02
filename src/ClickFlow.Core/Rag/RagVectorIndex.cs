using System.IO;
using System.Text;
using System.Text.Json;
using ClickFlow.Core.Models;

namespace ClickFlow.Core.Rag;

/// <summary>向量索引构建进度。</summary>
public sealed record RagBuildProgress(int Done, int Total, string? CurrentDoc = null);

/// <summary>语义检索命中。</summary>
public sealed record VectorSearchHit(int ChunkIndex, RagChunk Chunk, float Similarity);

/// <summary>
/// 片段向量缓存与语义检索：按「接口地址 + 向量模型」分目录，每个文档一个二进制文件
/// （魔数 + JSON 头 + float32 向量），以片段内容指纹为键增量复用，重复构建只对新增/变化的片段调用向量接口。
/// 缓存文件为临时文件 + 原子替换写入；损坏或模型不匹配的文件按不存在处理。
/// </summary>
public sealed class RagVectorIndex
{
    public const int DefaultBatchSize = 16;

    private const int FileVersion = 1;
    private const int MaxDimension = 8192;
    private const int MaxHeaderBytes = 8 * 1024 * 1024;
    private static readonly byte[] Magic = { (byte)'C', (byte)'F', (byte)'R', (byte)'V' };
    private static readonly JsonSerializerOptions HeaderJson = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private sealed class VectorFileHeader
    {
        public int Version { get; set; } = FileVersion;
        public string Model { get; set; } = "";
        public int Dim { get; set; }
        public List<string> Hashes { get; set; } = new();
    }

    private readonly string _rootDirectory;
    private readonly string _modelKey;
    private readonly string _directory;
    private readonly object _sync = new();

    private RagChunk[] _chunks = Array.Empty<RagChunk>();
    private float[]?[] _vectors = Array.Empty<float[]?>();
    private int _dimension;
    private int _vectorized;

    public RagVectorIndex(string ragDataDirectory, string apiBaseUrl, string model)
    {
        _rootDirectory = Path.Combine(ragDataDirectory, "vectors");
        _modelKey = (model ?? "").Trim();
        string normalizedBase = RagSettings.NormalizeBaseUrl(apiBaseUrl) ?? (apiBaseUrl ?? "").Trim();
        _directory = Path.Combine(_rootDirectory, RagHash.Short(normalizedBase + "|" + _modelKey));
    }

    public string StorageDirectory => _directory;
    public string Model => _modelKey;

    public int Dimension
    {
        get { lock (_sync) return _dimension; }
    }

    public int TotalChunks
    {
        get { lock (_sync) return _chunks.Length; }
    }

    public int VectorizedChunks
    {
        get { lock (_sync) return _vectorized; }
    }

    public int MissingChunks => TotalChunks - VectorizedChunks;

    /// <summary>设置当前片段集合并从磁盘缓存加载已有向量（不访问网络）。</summary>
    public void SetChunks(IReadOnlyList<RagChunk> chunks)
    {
        var chunkArray = chunks.ToArray();
        var vectors = new float[]?[chunkArray.Length];
        int dimension = 0;
        int vectorized = 0;

        foreach (var group in chunkArray.Select((chunk, index) => (chunk, index)).GroupBy(x => x.chunk.DocPath, StringComparer.OrdinalIgnoreCase))
        {
            var file = ReadDocumentFile(DocumentFilePath(group.Key));
            if (file == null) continue;
            if (dimension == 0) dimension = file.Dimension;
            if (file.Dimension != dimension) continue;
            foreach (var (chunk, index) in group)
            {
                if (file.Vectors.TryGetValue(chunk.ContentHash, out var vector) && vector.Length == dimension)
                {
                    vectors[index] = vector;
                    vectorized++;
                }
            }
        }

        lock (_sync)
        {
            _chunks = chunkArray;
            _vectors = vectors;
            _dimension = dimension;
            _vectorized = vectorized;
        }
    }

    /// <summary>返回尚未向量化的片段（按文档顺序）。</summary>
    public List<RagChunk> GetMissingChunks()
    {
        lock (_sync)
        {
            var missing = new List<RagChunk>();
            for (int i = 0; i < _chunks.Length; i++)
                if (_vectors[i] == null) missing.Add(_chunks[i]);
            return missing;
        }
    }

    /// <summary>
    /// 对尚未向量化的片段分批调用 embedBatch 并写入磁盘缓存；每完成一批即更新内存索引并汇报进度。
    /// 返回本次新向量化的片段数量。
    /// </summary>
    public async Task<int> BuildMissingAsync(
        Func<IReadOnlyList<string>, CancellationToken, Task<float[][]>> embedBatch,
        IProgress<RagBuildProgress>? progress = null,
        int batchSize = DefaultBatchSize,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(embedBatch);
        if (batchSize <= 0) batchSize = DefaultBatchSize;

        RagChunk[] chunks;
        float[]?[] vectors;
        lock (_sync)
        {
            chunks = _chunks;
            vectors = _vectors;
        }
        if (chunks.Length == 0) return 0;

        var pendingByDoc = new List<(string DocPath, List<(RagChunk Chunk, int Index)> Items)>();
        int total = 0;
        foreach (var group in chunks.Select((chunk, index) => (chunk, index))
                     .Where(x => vectors[x.index] == null)
                     .GroupBy(x => x.chunk.DocPath, StringComparer.OrdinalIgnoreCase))
        {
            var items = group.Select(x => (x.chunk, x.index)).ToList();
            pendingByDoc.Add((group.Key, items));
            total += items.Count;
        }
        if (total == 0)
        {
            progress?.Report(new RagBuildProgress(0, 0));
            return 0;
        }

        progress?.Report(new RagBuildProgress(0, total, pendingByDoc[0].DocPath));
        int done = 0;

        foreach (var (docPath, items) in pendingByDoc)
        {
            ct.ThrowIfCancellationRequested();
            var docVectors = new Dictionary<string, float[]>(StringComparer.Ordinal);

            for (int offset = 0; offset < items.Count; offset += batchSize)
            {
                ct.ThrowIfCancellationRequested();
                var batch = items.GetRange(offset, Math.Min(batchSize, items.Count - offset));
                var inputs = batch.Select(x => x.Chunk.Text).ToList();
                float[][] embedded = await embedBatch(inputs, ct).ConfigureAwait(false);
                if (embedded == null || embedded.Length != batch.Count)
                    throw new RagApiException($"向量接口返回的数量与请求不一致（请求 {batch.Count} 条，返回 {embedded?.Length ?? 0} 条）");

                for (int b = 0; b < batch.Count; b++)
                {
                    var raw = embedded[b];
                    if (raw == null || raw.Length == 0)
                        throw new RagApiException("向量接口返回了空的向量");
                    if (raw.Length > MaxDimension)
                        throw new RagApiException($"向量维度异常（{raw.Length}）");
                    var normalized = Normalize(raw);
                    int dimension;
                    lock (_sync)
                    {
                        if (_dimension == 0 && ReferenceEquals(_vectors, vectors)) _dimension = normalized.Length;
                        dimension = _dimension;
                    }
                    if (dimension != 0 && normalized.Length != dimension)
                        throw new RagApiException($"向量维度不一致：模型返回 {normalized.Length} 维，已有索引为 {dimension} 维");

                    docVectors[batch[b].Chunk.ContentHash] = normalized;
                    lock (_sync)
                    {
                        if (ReferenceEquals(_vectors, vectors) && batch[b].Index < vectors.Length && vectors[batch[b].Index] == null)
                        {
                            vectors[batch[b].Index] = normalized;
                            _vectorized++;
                        }
                    }
                    done++;
                }
                progress?.Report(new RagBuildProgress(done, total, docPath));
            }

            // 把该文档当前所有可用向量（含本次新增与磁盘缓存）写回缓存文件
            if (docVectors.Count > 0)
            {
                var allForDoc = new Dictionary<string, float[]>(StringComparer.Ordinal);
                foreach (var (chunk, index) in items)
                {
                    if (docVectors.TryGetValue(chunk.ContentHash, out var vec)) allForDoc[chunk.ContentHash] = vec;
                }
                // items 只包含缺失片段；已缓存的片段也要保留在文件里
                foreach (var (chunk, index) in chunks.Select((c, i) => (c, i)).Where(x => string.Equals(x.c.DocPath, docPath, StringComparison.OrdinalIgnoreCase)))
                {
                    var existing = vectors[index];
                    if (existing != null && !allForDoc.ContainsKey(chunk.ContentHash)) allForDoc[chunk.ContentHash] = existing;
                }
                SaveDocumentFile(DocumentFilePath(docPath), allForDoc);
            }
        }
        return total;
    }

    /// <summary>语义检索的最低余弦相似度：低于该值的片段视为与问题无关（不同模型的相似度基线不同，阈值偏保守）。</summary>
    public const float DefaultMinSimilarity = 0.22f;

    /// <summary>
    /// 用查询向量做余弦相似度检索并过滤无关结果：低于最低相似度、或与其余片段相比缺乏区分度时返回空列表，
    /// 避免语义检索对无关问题也硬凑出若干片段。
    /// </summary>
    public IReadOnlyList<VectorSearchHit> Search(float[]? queryVector, int limit = 24, float minSimilarity = DefaultMinSimilarity)
    {
        if (queryVector == null || queryVector.Length == 0 || limit <= 0) return Array.Empty<VectorSearchHit>();

        RagChunk[] chunks;
        float[]?[] vectors;
        int dimension;
        lock (_sync)
        {
            chunks = _chunks;
            vectors = _vectors;
            dimension = _dimension;
        }
        if (dimension == 0 || queryVector.Length != dimension || chunks.Length == 0) return Array.Empty<VectorSearchHit>();

        var query = Normalize(queryVector);
        var hits = new List<VectorSearchHit>();
        for (int i = 0; i < chunks.Length && i < vectors.Length; i++)
        {
            var vector = vectors[i];
            if (vector == null || vector.Length != dimension) continue;
            float dot = 0;
            for (int d = 0; d < dimension; d++) dot += query[d] * vector[d];
            hits.Add(new VectorSearchHit(i, chunks[i], dot));
        }
        if (hits.Count == 0) return Array.Empty<VectorSearchHit>();

        hits.Sort(static (a, b) => a.Similarity != b.Similarity ? b.Similarity.CompareTo(a.Similarity) : a.ChunkIndex.CompareTo(b.ChunkIndex));
        float top = hits[0].Similarity;
        if (top < minSimilarity) return Array.Empty<VectorSearchHit>();

        // 足够多的片段且最高分与中位数差距很小时，说明查询向量与所有片段都差不多（通常是不相关的问题）
        if (hits.Count >= 4)
        {
            float median = hits[hits.Count / 2].Similarity;
            if (top - median < 0.04f) return Array.Empty<VectorSearchHit>();
        }

        float cutoff = Math.Max(minSimilarity, top * 0.55f);
        var result = new List<VectorSearchHit>();
        foreach (var hit in hits)
        {
            if (hit.Similarity < cutoff) break;
            result.Add(hit);
            if (result.Count >= limit) break;
        }
        return result;
    }

    private static float[] Normalize(float[] vector)
    {
        double sum = 0;
        foreach (float v in vector)
        {
            if (float.IsNaN(v) || float.IsInfinity(v)) throw new RagApiException("向量接口返回了非法数值");
            sum += (double)v * v;
        }
        double norm = Math.Sqrt(sum);
        var result = new float[vector.Length];
        if (norm < 1e-9)
        {
            Array.Copy(vector, result, vector.Length);
            return result;
        }
        for (int i = 0; i < vector.Length; i++) result[i] = (float)(vector[i] / norm);
        return result;
    }

    private string DocumentFilePath(string docPath) => Path.Combine(_directory, RagHash.Short(docPath.ToLowerInvariant()) + ".bin");

    private sealed class DocumentVectorFile
    {
        public int Dimension { get; init; }
        public Dictionary<string, float[]> Vectors { get; init; } = new(StringComparer.Ordinal);
    }

    private DocumentVectorFile? ReadDocumentFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
            if (stream.Length < 12) return null;
            byte[] magic = reader.ReadBytes(4);
            if (magic.Length != 4 || !magic.AsSpan().SequenceEqual(Magic)) return null;
            int version = reader.ReadInt32();
            if (version != FileVersion) return null;
            int headerLength = reader.ReadInt32();
            if (headerLength <= 0 || headerLength > MaxHeaderBytes || 12L + headerLength > stream.Length) return null;
            byte[] headerBytes = reader.ReadBytes(headerLength);
            if (headerBytes.Length != headerLength) return null;
            var header = JsonSerializer.Deserialize<VectorFileHeader>(headerBytes, HeaderJson);
            if (header == null || header.Version != FileVersion || header.Dim <= 0 || header.Dim > MaxDimension) return null;
            if (!string.Equals(header.Model, _modelKey, StringComparison.Ordinal)) return null;
            if (header.Hashes == null || header.Hashes.Count > 500_000) return null;

            long expectedBody = (long)header.Hashes.Count * header.Dim * sizeof(float);
            if (stream.Length - stream.Position < expectedBody) return null;

            var vectors = new Dictionary<string, float[]>(header.Hashes.Count, StringComparer.Ordinal);
            var buffer = new byte[header.Dim * sizeof(float)];
            foreach (string hash in header.Hashes)
            {
                if (string.IsNullOrEmpty(hash) || vectors.ContainsKey(hash)) return null;
                int readTotal = 0;
                while (readTotal < buffer.Length)
                {
                    int read = stream.Read(buffer, readTotal, buffer.Length - readTotal);
                    if (read <= 0) return null;
                    readTotal += read;
                }
                var vector = new float[header.Dim];
                Buffer.BlockCopy(buffer, 0, vector, 0, buffer.Length);
                bool valid = true;
                foreach (float v in vector)
                {
                    if (float.IsNaN(v) || float.IsInfinity(v)) { valid = false; break; }
                }
                if (!valid) return null;
                vectors[hash] = vector;
            }
            return new DocumentVectorFile { Dimension = header.Dim, Vectors = vectors };
        }
        catch
        {
            return null; // 损坏的缓存文件按不存在处理，后续增量重建
        }
    }

    private void SaveDocumentFile(string path, Dictionary<string, float[]> entries)
    {
        if (entries.Count == 0) return;
        Directory.CreateDirectory(_directory);
        int dimension = entries.Values.First().Length;
        var header = new VectorFileHeader
        {
            Version = FileVersion,
            Model = _modelKey,
            Dim = dimension,
            Hashes = entries.Keys.ToList()
        };
        byte[] headerBytes = JsonSerializer.SerializeToUtf8Bytes(header, HeaderJson);

        string tempPath = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: false))
            {
                writer.Write(Magic);
                writer.Write(FileVersion);
                writer.Write(headerBytes.Length);
                writer.Write(headerBytes);
                var buffer = new byte[dimension * sizeof(float)];
                foreach (string hash in header.Hashes)
                {
                    Buffer.BlockCopy(entries[hash], 0, buffer, 0, buffer.Length);
                    writer.Write(buffer);
                }
                writer.Flush();
            }
            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* 忽略清理失败 */ }
        }
    }
}
