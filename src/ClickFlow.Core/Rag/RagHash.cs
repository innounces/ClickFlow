using System.Security.Cryptography;
using System.Text;

namespace ClickFlow.Core.Rag;

internal static class RagHash
{
    /// <summary>SHA-1 前 16 位十六进制（小写），用于片段内容指纹与文档缓存文件名。</summary>
    public static string Short(string? text)
    {
        byte[] hash = SHA1.HashData(Encoding.UTF8.GetBytes(text ?? ""));
        return Convert.ToHexString(hash)[..16].ToLowerInvariant();
    }
}
