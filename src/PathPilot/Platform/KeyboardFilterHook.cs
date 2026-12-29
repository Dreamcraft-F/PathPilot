using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace PathPilot.Platform;

/// <summary>
/// 无焦点抢占的光波交互键盘过滤器：
/// - 仅当光波处于展开且光标停留在光波区域内时生效；
/// - 支持：盲打字符（英文/中文拼音首字母）、Backspace、Enter、Esc、Delete（精准删除）、Ctrl+C（复制悬停路径）；
/// - 鼠标不在光波内或使用其他快捷键时 100% 原样放行给 IDEA/浏览器等前台软件。
/// </summary>
public sealed class KeyboardFilterHook : IDisposable
{
    private readonly Func<bool> _shouldIntercept;
    private readonly Func<bool> _hasActionTarget;
    private readonly Func<bool> _isSelectAllActive;
    private readonly Func<bool> _isSearchEmpty;
    private readonly Action<char> _onChar;
    private readonly Action _onBackspace;
    private readonly Action _onEnter;
    private readonly Action _onEscape;
    private readonly Action _onCopy;
    private readonly Action _onSelectAll;
    private readonly Action _onDelete;
    private readonly Func<bool>? _isOrbOpen;
    private readonly Action? _onOrbEscape;
    private readonly Action? _onOrbDelete;
    private readonly Action? _onOrbEnter;
    private readonly Action<int>? _onOrbArrow;

    private readonly NativeMethods.LowLevelKeyboardProc _proc;
    private IntPtr _hookId = IntPtr.Zero;

    public KeyboardFilterHook(
        Func<bool> shouldIntercept,
        Func<bool> hasActionTarget,
        Func<bool> isSelectAllActive,
        Func<bool> isSearchEmpty,
        Action<char> onChar,
        Action onBackspace,
        Action onEnter,
        Action onEscape,
        Action onCopy,
        Action onSelectAll,
        Action onDelete,
        Func<bool>? isOrbOpen = null,
        Action? onOrbEscape = null,
        Action? onOrbDelete = null,
        Action? onOrbEnter = null,
        Action<int>? onOrbArrow = null)
    {
        _shouldIntercept = shouldIntercept;
        _hasActionTarget = hasActionTarget;
        _isSelectAllActive = isSelectAllActive;
        _isSearchEmpty = isSearchEmpty;
        _onChar = onChar;
        _onBackspace = onBackspace;
        _onEnter = onEnter;
        _onEscape = onEscape;
        _onCopy = onCopy;
        _onSelectAll = onSelectAll;
        _onDelete = onDelete;
        _isOrbOpen = isOrbOpen;
        _onOrbEscape = onOrbEscape;
        _onOrbDelete = onOrbDelete;
        _onOrbEnter = onOrbEnter;
        _onOrbArrow = onOrbArrow;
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
        if (nCode >= 0 && wParam == (IntPtr)NativeMethods.WM_KEYDOWN)
        {
            // 模块 B「在场星环」已展开时仅响应轻量 Esc / Enter / Delete / 方向键；按 Win / Alt+Tab 时自动收起防残影
            if (_isOrbOpen?.Invoke() == true)
            {
                var ctrlB = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_CONTROL) & 0x8000) != 0;
                var altB = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_MENU) & 0x8000) != 0;
                var winB = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_LWIN) & 0x8000) != 0 ||
                           (NativeMethods.GetAsyncKeyState(NativeMethods.VK_RWIN) & 0x8000) != 0;
                var infoB = Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);
                var vkB = (int)infoB.vkCode;

                if (winB || vkB == NativeMethods.VK_LWIN || vkB == NativeMethods.VK_RWIN || (altB && vkB == 0x09 /* VK_TAB */))
                {
                    _onOrbEscape?.Invoke();
                    return NativeMethods.CallNextHookEx(_hookId, nCode, wParam, lParam);
                }

                if (!ctrlB && !altB && !winB)
                {
                    if (vkB == NativeMethods.VK_ESCAPE) { _onOrbEscape?.Invoke(); return (IntPtr)1; }
                    if (vkB == NativeMethods.VK_RETURN) { _onOrbEnter?.Invoke(); return (IntPtr)1; }
                    if (vkB == NativeMethods.VK_DELETE) { _onOrbDelete?.Invoke(); return (IntPtr)1; }
                    if (vkB == NativeMethods.VK_RIGHT || vkB == NativeMethods.VK_DOWN) { _onOrbArrow?.Invoke(1); return (IntPtr)1; }
                    if (vkB == NativeMethods.VK_LEFT || vkB == NativeMethods.VK_UP) { _onOrbArrow?.Invoke(-1); return (IntPtr)1; }
                }
                return NativeMethods.CallNextHookEx(_hookId, nCode, wParam, lParam);
            }

            if (_shouldIntercept())
            {
            // OverlayWindow 具备 WS_EX_NOACTIVATE，不能用依赖线程消息队列的 GetKeyState/GetKeyboardState，
            // 必须使用实时全局物理按键状态 GetAsyncKeyState，避免 Ctrl+C 漏判或误吞 Ctrl+S/Win+E。
            var ctrl = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_CONTROL) & 0x8000) != 0;
            var alt = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_MENU) & 0x8000) != 0;
            var win = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_LWIN) & 0x8000) != 0 ||
                      (NativeMethods.GetAsyncKeyState(NativeMethods.VK_RWIN) & 0x8000) != 0;
            var shift = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_SHIFT) & 0x8000) != 0;

            var info = Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);
            var vk = (int)info.vkCode;

            // 光波内按 Ctrl+A：全选非收藏历史（进入两步清空确认态，再按 Delete 清空 / Esc 取消）
            if (ctrl && !alt && !win && vk == NativeMethods.VK_A && _isSearchEmpty())
            {
                _onSelectAll();
                return (IntPtr)1;
            }

            // 光波内按 Ctrl+C：复制当前悬停路径（仅当存在悬停目标时拦截，否则放行给其他软件）
            if (ctrl && !alt && !win && vk == NativeMethods.VK_C && _hasActionTarget())
            {
                _onCopy();
                return (IntPtr)1;
            }

            if (!ctrl && !alt && !win)
            {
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
                // 光波展开且光标在光波区内按 Delete：始终拦截绝不漏穿到底层资源管理器/IDE误删真实磁盘文件；
                // 处于 Ctrl+A 全选态或悬停有效目标时执行删除
                if (vk == NativeMethods.VK_DELETE)
                {
                    if (_isSelectAllActive() || _hasActionTarget())
                    {
                        _onDelete();
                    }
                    return (IntPtr)1;
                }

                // 手动组装实时键盘状态数组，并以 wFlags=4 (0x0004) 调用 ToUnicode，避免破坏前台软件死键/IME状态
                var state = new byte[256];
                if (shift) state[NativeMethods.VK_SHIFT] = 0x80;
                if ((NativeMethods.GetKeyState(NativeMethods.VK_CAPITAL) & 0x0001) != 0)
                    state[NativeMethods.VK_CAPITAL] = 0x01;

                var sb = new StringBuilder(4);
                var count = NativeMethods.ToUnicode(info.vkCode, info.scanCode, state, sb, sb.Capacity, 4);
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
