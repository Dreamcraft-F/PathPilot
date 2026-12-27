using System.IO;
using System.Text;

namespace PathPilot.Platform;

public sealed record DialogInjectionAttempt(bool WasSupportedFileDialog, bool Succeeded);

/// <summary>
/// Windows 标准打开 / 保存文件对话框（#32770）原位路径注入器：
/// - 严格校验前台窗口为可见的 #32770 且包含 DUIViewWndClassName / SHELLDLL_DefView；
/// - 显式排除「选择文件夹 (FOS_PICKFOLDERS)」对话框，防止发送 IDOK 误确认并提前关闭对话框；
/// - 零剪贴板污染、零全局模拟按键（不受中文输入法干扰）；
/// - 注入前暂存「文件名」框原有普通文件名（排除 "."/".."/多选列表/通配符），等待导航完成后原样恢复。
/// </summary>
public sealed class FileDialogInjector
{
    private const int FileNameComboId = 1148;
    private const int LegacyFileNameEditId = 1152;
    private const uint SendTimeoutMs = 1500;

    public bool IsSupportedFileDialog(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd) || !NativeMethods.IsWindowVisible(hwnd))
            return false;

        if (!string.Equals(NativeMethods.GetWindowClassName(hwnd), "#32770", StringComparison.Ordinal))
            return false;

        return InspectDialogControls(hwnd).IsRealFileDialog;
    }

    public async Task<bool> TryInjectAsync(IntPtr dialogHwnd, string targetPath)
    {
        var attempt = await TryInjectWithStatusAsync(dialogHwnd, targetPath);
        return attempt.Succeeded;
    }

    public Task<DialogInjectionAttempt> TryInjectWithStatusAsync(IntPtr dialogHwnd, string targetPath)
    {
        if (dialogHwnd == IntPtr.Zero || string.IsNullOrWhiteSpace(targetPath) || !Directory.Exists(targetPath))
            return Task.FromResult(new DialogInjectionAttempt(false, false));

        return Task.Run(() => TryInjectInternal(dialogHwnd, targetPath));
    }

    private DialogInjectionAttempt TryInjectInternal(IntPtr dialogHwnd, string targetPath)
    {
        if (!NativeMethods.IsWindow(dialogHwnd) || !NativeMethods.IsWindowVisible(dialogHwnd))
            return new DialogInjectionAttempt(false, false);

        if (!string.Equals(NativeMethods.GetWindowClassName(dialogHwnd), "#32770", StringComparison.Ordinal))
            return new DialogInjectionAttempt(false, false);

        var controls = InspectDialogControls(dialogHwnd);
        if (!controls.IsRealFileDialog || controls.FileNameEditHwnd == IntPtr.Zero)
            return new DialogInjectionAttempt(false, false);

        var editHwnd = controls.FileNameEditHwnd;
        var originalText = ReadWindowText(editHwnd);
        var formattedTarget = FormatDirectoryForInjection(targetPath);
        if (string.IsNullOrEmpty(formattedTarget))
            return new DialogInjectionAttempt(true, false);

        // 1. 写入目标目录路径（校验 SendMessageTimeout 与目标返回值 lpdwResult != 0，防止 UIPI 静默拒绝）
        if (NativeMethods.SendMessageTimeout(
                editHwnd,
                NativeMethods.WM_SETTEXT,
                IntPtr.Zero,
                formattedTarget,
                NativeMethods.SMTO_ABORTIFHUNG,
                SendTimeoutMs,
                out var setResult) == IntPtr.Zero || setResult == IntPtr.Zero)
        {
            return new DialogInjectionAttempt(true, false);
        }

        // 2. 向对话框发送 IDOK 触发目录切换
        var okBtn = controls.OkButtonHwnd;
        var sentOk = NativeMethods.SendMessageTimeout(
            dialogHwnd,
            NativeMethods.WM_COMMAND,
            (IntPtr)NativeMethods.IDOK,
            okBtn,
            NativeMethods.SMTO_ABORTIFHUNG,
            SendTimeoutMs,
            out _) != IntPtr.Zero;

        if (!sentOk) return new DialogInjectionAttempt(true, false);

        // 3. 若原文本是合法普通文件名（如另存为默认文件名），轮询等待对话框完成导航后再回填
        if (ShouldRestoreOriginalFileName(originalText, formattedTarget))
        {
            for (var wait = 0; wait < 8; wait++)
            {
                Thread.Sleep(30);
                if (!NativeMethods.IsWindow(dialogHwnd) || !NativeMethods.IsWindowVisible(dialogHwnd) || !NativeMethods.IsWindow(editHwnd))
                    return new DialogInjectionAttempt(true, true);

                var current = ReadWindowText(editHwnd);
                if (!string.Equals(current, formattedTarget, StringComparison.OrdinalIgnoreCase))
                    break;
            }

            if (NativeMethods.IsWindow(dialogHwnd) &&
                NativeMethods.IsWindowVisible(dialogHwnd) &&
                NativeMethods.IsWindow(editHwnd))
            {
                NativeMethods.SendMessageTimeout(
                    editHwnd,
                    NativeMethods.WM_SETTEXT,
                    IntPtr.Zero,
                    originalText!,
                    NativeMethods.SMTO_ABORTIFHUNG,
                    SendTimeoutMs,
                    out _);
            }
        }

        return new DialogInjectionAttempt(true, true);
    }

    /// <summary>
    /// 为文件对话框注入规范化目录文本：折叠多余尾斜杠并统一附加单个尾随反斜杠。
    /// </summary>
    public static string FormatDirectoryForInjection(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath)) return string.Empty;
        var p = rawPath.Trim().Replace('/', '\\');

        if (p.StartsWith(@"\\", StringComparison.Ordinal))
        {
            var trimmed = p.TrimEnd('\\');
            return trimmed.Length <= 2 ? string.Empty : trimmed + "\\";
        }

        var withoutTrailing = p.TrimEnd('\\');
        if (string.IsNullOrEmpty(withoutTrailing)) return string.Empty;
        return withoutTrailing + "\\";
    }

    /// <summary>
    /// 判断原文件名框里的文本是否应在跳转目录后还原：
    /// 仅还原真实普通文件名（保护「另存为」默认文件名），严格拒绝路径、"."/".."、多选列表与通配符过滤器。
    /// </summary>
    public static bool ShouldRestoreOriginalFileName(string? originalText, string? injectedTarget)
    {
        if (string.IsNullOrWhiteSpace(originalText)) return false;
        var trimmed = originalText.Trim();
        if (trimmed is "." or "..") return false;

        var targetTrimmed = (injectedTarget ?? string.Empty).Trim();
        if (!string.IsNullOrEmpty(targetTrimmed) &&
            string.Equals(trimmed, targetTrimmed, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // 拒绝路径、盘符、多选引号列表 ("a.txt" "b.txt") 及通配符过滤器 (*.png / *.cs;*.xaml)
        if (trimmed.Contains('\\') ||
            trimmed.Contains('/') ||
            trimmed.Contains('"') ||
            trimmed.Contains('*') ||
            trimmed.Contains('?') ||
            (trimmed.Length >= 2 && trimmed[1] == ':'))
        {
            return false;
        }

        return true;
    }

    private sealed record DialogControls(bool IsRealFileDialog, IntPtr FileNameEditHwnd, IntPtr OkButtonHwnd);

    private static DialogControls InspectDialogControls(IntPtr dialogHwnd)
    {
        var hasShellView = false;
        var primaryEdit = IntPtr.Zero;
        var floatSinkEdit = IntPtr.Zero;
        var fallbackEdit = IntPtr.Zero;
        var okButton = NativeMethods.GetDlgItem(dialogHwnd, NativeMethods.IDOK);

        // 识别并排除「选择文件夹 (FOS_PICKFOLDERS)」对话框：
        // 对文件夹选择框发送 IDOK 会直接提交并关闭对话框而非切目录！
        if (okButton != IntPtr.Zero)
        {
            var okText = ReadWindowText(okButton);
            if (!string.IsNullOrWhiteSpace(okText) &&
                (okText.Contains("文件夹", StringComparison.OrdinalIgnoreCase) ||
                 okText.Contains("Folder", StringComparison.OrdinalIgnoreCase)))
            {
                return new DialogControls(false, IntPtr.Zero, okButton);
            }
        }

        NativeMethods.EnumChildWindows(dialogHwnd, (child, _) =>
        {
            var cls = NativeMethods.GetWindowClassName(child);
            if (cls is "DUIViewWndClassName" or "SHELLDLL_DefView")
            {
                hasShellView = true;
            }
            else if (cls == "Edit")
            {
                if (IsInsideAddressOrSearchBand(child, dialogHwnd))
                    return true;

                var ctrlId = NativeMethods.GetDlgCtrlID(child);
                var parent = NativeMethods.GetParent(child);
                var parentCls = parent != IntPtr.Zero ? NativeMethods.GetWindowClassName(parent) : string.Empty;
                var parentId = parent != IntPtr.Zero ? NativeMethods.GetDlgCtrlID(parent) : 0;
                var grandParent = parent != IntPtr.Zero ? NativeMethods.GetParent(parent) : IntPtr.Zero;
                var grandParentCls = grandParent != IntPtr.Zero ? NativeMethods.GetWindowClassName(grandParent) : string.Empty;
                var grandParentId = grandParent != IntPtr.Zero ? NativeMethods.GetDlgCtrlID(grandParent) : 0;

                // 优先级 1：经典或现代 ComboBoxEx32(1148) -> ComboBox -> Edit，或 Edit/ComboBox 自身 ID == 1148
                if (primaryEdit == IntPtr.Zero &&
                    (ctrlId == FileNameComboId ||
                     parentId == FileNameComboId ||
                     (parentCls == "ComboBox" && grandParentCls == "ComboBoxEx32" && grandParentId == FileNameComboId)))
                {
                    primaryEdit = child;
                }
                // 优先级 2：Win11 现代 IFileDialog（DUIViewWndClassName -> DirectUIHWND -> FloatNotifySink -> ComboBox -> Edit）
                else if (floatSinkEdit == IntPtr.Zero &&
                         parentCls == "ComboBox" &&
                         (grandParentCls == "FloatNotifySink" || grandParentCls == "ComboBoxEx32") &&
                         NativeMethods.IsWindowVisible(child))
                {
                    floatSinkEdit = child;
                }
                // 优先级 3：旧式 GetOpenFileName 的直接 Edit(1152)
                else if (ctrlId == LegacyFileNameEditId && fallbackEdit == IntPtr.Zero)
                {
                    fallbackEdit = child;
                }
            }
            return true;
        }, IntPtr.Zero);

        var resolvedEdit = primaryEdit != IntPtr.Zero
            ? primaryEdit
            : (floatSinkEdit != IntPtr.Zero ? floatSinkEdit : fallbackEdit);
        return new DialogControls(hasShellView && resolvedEdit != IntPtr.Zero, resolvedEdit, okButton);
    }

    private static bool IsInsideAddressOrSearchBand(IntPtr hwnd, IntPtr stopAtDialog)
    {
        var cur = NativeMethods.GetParent(hwnd);
        var depth = 0;
        while (cur != IntPtr.Zero && cur != stopAtDialog && depth++ < 12)
        {
            var cls = NativeMethods.GetWindowClassName(cur);
            if (cls is "ReBarWindow32" or "Address Band Root" or "TravelBand" or "UniversalSearchBand" or "SearchEditBoxWrapperClass" or "Search Box")
            {
                return true;
            }
            cur = NativeMethods.GetParent(cur);
        }
        return false;
    }

    private static string? ReadWindowText(IntPtr hwnd)
    {
        if (NativeMethods.SendMessageTimeout(
                hwnd,
                NativeMethods.WM_GETTEXTLENGTH,
                IntPtr.Zero,
                IntPtr.Zero,
                NativeMethods.SMTO_ABORTIFHUNG,
                500,
                out var lenPtr) == IntPtr.Zero)
        {
            return null;
        }

        var len = (int)lenPtr.ToInt64();
        if (len <= 0 || len > 4096) return string.Empty;

        var sb = new StringBuilder(len + 2);
        if (NativeMethods.SendMessageTimeout(
                hwnd,
                NativeMethods.WM_GETTEXT,
                (IntPtr)sb.Capacity,
                sb,
                NativeMethods.SMTO_ABORTIFHUNG,
                500,
                out _) == IntPtr.Zero)
        {
            return null;
        }

        return sb.ToString();
    }
}
