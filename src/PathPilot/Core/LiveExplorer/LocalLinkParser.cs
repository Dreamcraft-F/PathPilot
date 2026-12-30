using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace PathPilot.Core.LiveExplorer;

public readonly record struct ResolvedLocalTarget(string FullPath, bool IsDirectory)
{
    public string DisplayName
    {
        get
        {
            var trimmed = FullPath.TrimEnd('\\', '/');
            if (trimmed.Length <= 2 && trimmed.EndsWith(':')) return trimmed + "\\";
            var name = Path.GetFileName(trimmed);
            return string.IsNullOrEmpty(name) ? FullPath : name;
        }
    }
}

/// <summary>
/// 从 Antigravity / Codex / Cursor / 浏览器 OLE 拖拽的文本或 HTML 片段中精准提取真实本地文件或目录路径：
/// - 支持 file:///d:/...、URL 编码中文与空格、#L10-L20 行号片段、vscode://file/...、带引号或 :line 后缀的本地路径；
/// - 严格拒收 http/https 等网页链接与不存在的路径，确保绝不误拦截普通网页拖拽。
/// </summary>
public static partial class LocalLinkParser
{
    [GeneratedRegex(@"href\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HtmlHrefRegex();

    [GeneratedRegex(@":\d+(?::\d+)?(?:-\d+(?::\d+)?)?$", RegexOptions.CultureInvariant)]
    private static partial Regex LineColSuffixRegex();

    public static ResolvedLocalTarget? TryResolveFromText(
        string? raw,
        Func<string, bool>? fileExists = null,
        Func<string, bool>? directoryExists = null)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        fileExists ??= File.Exists;
        directoryExists ??= Directory.Exists;

        var candidate = ExtractCandidatePath(raw);
        if (string.IsNullOrWhiteSpace(candidate)) return null;

        if (directoryExists(candidate))
        {
            return new ResolvedLocalTarget(candidate, IsDirectory: true);
        }

        if (fileExists(candidate))
        {
            return new ResolvedLocalTarget(candidate, IsDirectory: false);
        }

        return null;
    }

    public static ResolvedLocalTarget? TryResolveFromHtml(
        string? html,
        Func<string, bool>? fileExists = null,
        Func<string, bool>? directoryExists = null)
    {
        if (string.IsNullOrWhiteSpace(html)) return null;

        foreach (Match match in HtmlHrefRegex().Matches(html))
        {
            if (!match.Success || match.Groups.Count < 2) continue;
            var href = System.Net.WebUtility.HtmlDecode(match.Groups[1].Value);
            var resolved = TryResolveFromText(href, fileExists, directoryExists);
            if (resolved.HasValue) return resolved;
        }

        return null;
    }

    public static string? ExtractCandidatePath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        var text = raw.Trim();
        // 只取首行，避免整段复制误匹配
        var nl = text.IndexOfAny(new[] { '\r', '\n' });
        if (nl >= 0) text = text[..nl].Trim();
        if (text.Length == 0) return null;

        // 剥离成对引号/尖括号
        text = text.Trim('"', '\'', '<', '>', '`');
        if (text.Length == 0) return null;

        // 明确拒收网页协议，防止普通链接误触
        if (text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // 处理 IDE 自定义协议前缀：vscode://file/... / cursor://file/... / antigravity://file/...
        var schemeIdx = text.IndexOf("://file/", StringComparison.OrdinalIgnoreCase);
        if (schemeIdx > 0 && schemeIdx < 24)
        {
            text = "file:///" + text[(schemeIdx + "://file/".Length)..];
        }

        string candidate;
        if (text.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            // 先剥离 #L10-L20 片段和 ?query，并还原 Antigravity / VS Code 常见盘符冒号编码 (%3A -> :)
            var fragIdx = text.IndexOf('#');
            if (fragIdx >= 0) text = text[..fragIdx];
            var queryIdx = text.IndexOf('?');
            if (queryIdx >= 0) text = text[..queryIdx];
            text = text.Replace("%3A", ":", StringComparison.OrdinalIgnoreCase);

            if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.IsFile)
            {
                candidate = uri.LocalPath;
            }
            else
            {
                var stripped = text[5..].TrimStart('/');
                candidate = Uri.UnescapeDataString(stripped).Replace('/', '\\');
            }

            // 兜底剥离偶发前导反斜杠（如 \d:\... -> d:\...）
            if (candidate.Length >= 4 && candidate[0] == '\\' && char.IsLetter(candidate[1]) && candidate[2] == ':')
            {
                candidate = candidate[1..];
            }
        }
        else
        {
            candidate = text;
            // 剥离 Markdown/Agent 常见 #L10-L20 或 :120:4 行号尾巴（注意保留盘符后的冒号如 D:\）
            var hashIdx = candidate.IndexOf("#L", StringComparison.OrdinalIgnoreCase);
            if (hashIdx > 2) candidate = candidate[..hashIdx];

            if (candidate.Length > 3)
            {
                var match = LineColSuffixRegex().Match(candidate);
                if (match.Success && match.Index > 2)
                {
                    candidate = candidate[..match.Index];
                }
            }

            candidate = candidate.Replace('/', '\\');
        }

        candidate = candidate.Trim().Trim('"');

        // 仅允许规范 Windows 盘符绝对路径（如 C:\...）或 UNC 路径（\\server\share\...）
        var isDrivePath = candidate.Length >= 3 &&
            char.IsLetter(candidate[0]) &&
            candidate[1] == ':' &&
            candidate[2] == '\\';
        var isUncPath = candidate.StartsWith(@"\\", StringComparison.Ordinal) && candidate.Length >= 5;
        if (!isDrivePath && !isUncPath) return null;

        try
        {
            // 对合法盘符/UNC 路径做规范化，但不折叠盘符根目录尾斜杠
            var full = Path.GetFullPath(candidate);
            return full;
        }
        catch
        {
            return null;
        }
    }

    public static string? DecodeNullTerminatedString(Stream? stream, Encoding encoding)
    {
        if (stream == null) return null;
        try
        {
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            var bytes = ms.ToArray();
            if (bytes.Length == 0) return null;
            var str = encoding.GetString(bytes);
            var zero = str.IndexOf('\0');
            return zero >= 0 ? str[..zero] : str;
        }
        catch
        {
            return null;
        }
    }
}
