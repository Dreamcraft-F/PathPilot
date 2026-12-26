using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace PathPilot.Platform;

/// <summary>
/// 无焦点抢占的「展开态盲打」键盘过滤器：
/// 仅在光波处于展开且光标停留在光波区时拦截字符/退格/回车/Esc；
/// 平时或带 Ctrl/Alt/Win 修饰键时 100% 原样放行给系统与其他软件。
/// </summary>
public sealed class KeyboardFilterHook : IDisposable
{
    private readonly Func<bool> _shouldIntercept;
    private readonly Action<char> _onChar;
    private readonly Action _onBackspace;
    private readonly Action _onEnter;
    private readonly Action _onEscape;

    private readonly NativeMethods.LowLevelKeyboardProc _proc;
    private IntPtr _hookId = IntPtr.Zero;

    public KeyboardFilterHook(
        Func<bool> shouldIntercept,
        Action<char> onChar,
        Action onBackspace,
        Action onEnter,
        Action onEscape)
    {
        _shouldIntercept = shouldIntercept;
        _onChar = onChar;
        _onBackspace = onBackspace;
        _onEnter = onEnter;
        _onEscape = onEscape;
        _proc = HookCallback;
    }

    public void Start()
    {
        if (_hookId != IntPtr.Zero) return;
        using var curProcess = Process.GetCurrentProcess();
        using var curModule = curProcess.MainModule;
        _hookId = NativeMethods.SetWindowsHookEx(
            NativeMethods.WH_KEYBOARD_LL,
            _proc,
            NativeMethods.GetModuleHandle(curModule?.ModuleName),
            0);
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && wParam == (IntPtr)NativeMethods.WM_KEYDOWN && _shouldIntercept())
        {
            var ctrl = (NativeMethods.GetKeyState(NativeMethods.VK_CONTROL) & 0x8000) != 0;
            var alt = (NativeMethods.GetKeyState(NativeMethods.VK_MENU) & 0x8000) != 0;
            var win = (NativeMethods.GetKeyState(NativeMethods.VK_LWIN) & 0x8000) != 0 ||
                      (NativeMethods.GetKeyState(NativeMethods.VK_RWIN) & 0x8000) != 0;

            if (!ctrl && !alt && !win)
            {
                var info = Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);
                var vk = (int)info.vkCode;

                if (vk == NativeMethods.VK_ESCAPE)
                {
                    _onEscape();
                    return (IntPtr)1;
                }
                if (vk == NativeMethods.VK_BACK)
                {
                    _onBackspace();
                    return (IntPtr)1;
                }
                if (vk == NativeMethods.VK_RETURN)
                {
                    _onEnter();
                    return (IntPtr)1;
                }

                // 将虚拟键转成可打印字符（支持大小写与符号）
                var state = new byte[256];
                if (NativeMethods.GetKeyboardState(state))
                {
                    if ((NativeMethods.GetKeyState(NativeMethods.VK_SHIFT) & 0x8000) != 0)
                        state[NativeMethods.VK_SHIFT] = 0x80;

                    var sb = new StringBuilder(4);
                    var count = NativeMethods.ToUnicode(info.vkCode, info.scanCode, state, sb, sb.Capacity, 0);
                    if (count == 1 && !char.IsControl(sb[0]))
                    {
                        _onChar(sb[0]);
                        return (IntPtr)1;
                    }
                }
            }
        }

        return NativeMethods.CallNextHookEx(_hookId, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_hookId != IntPtr.Zero)
        {
            NativeMethods.UnhookWindowsHookEx(_hookId);
            _hookId = IntPtr.Zero;
        }
    }
}
