using System;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using ShiJing.Model.Settings;
using ShiJing.Utils.Logger;

namespace ShiJing.Services.Hotkeys
{
    /// <summary>
    /// 全局快捷键监听（单例）：基于 Win32 <c>RegisterHotKey</c>，应用不在前台时也能收到按键。
    /// 内部维护一个消息窗口（HWND_MESSAGE）接收 WM_HOTKEY，命中后在创建窗口的线程（UI 线程）上
    /// 触发 <see cref="HotkeyPressed"/>。同一时间只注册一个快捷键，重新注册会先注销旧组合。
    /// </summary>
    public sealed class GlobalHotkeyService
    {
        private const int HotkeyId = 0x534A; // 'SJ'
        private const int WmHotkey = 0x0312;
        private const uint ModNoRepeat = 0x4000;
        private const int ErrorHotkeyAlreadyRegistered = 1409;
        private static readonly IntPtr HwndMessage = new(-3);

        private readonly object _sync = new();
        private HwndSource? _source;
        private HotkeyGesture? _current;

        private GlobalHotkeyService()
        {
        }

        public static GlobalHotkeyService Instance { get; } = new();

        /// <summary>当前生效的快捷键；未注册时为 null。</summary>
        public HotkeyGesture? Current
        {
            get
            {
                lock (_sync)
                    return _current;
            }
        }

        /// <summary>用户按下已注册的快捷键。</summary>
        public event EventHandler? HotkeyPressed;

        /// <summary>
        /// 注册快捷键（必须先注销旧组合）。gesture 为 null 时仅注销。
        /// 必须在 UI 线程调用；注册失败时返回 false 并通过 <paramref name="error"/> 给出原因。
        /// </summary>
        public bool TryRegister(HotkeyGesture? gesture, out string? error)
        {
            error = null;
            Unregister();

            if (gesture is not { } value)
                return true;

            if (!value.IsValid)
            {
                error = "快捷键无效：需要包含 Ctrl / Alt / Shift / Win 修饰键（纯功能键除外）";
                return false;
            }

            var virtualKey = value.VirtualKey;
            if (virtualKey == 0)
            {
                error = "快捷键无效：无法识别按键";
                return false;
            }

            try
            {
                EnsureSource();
            }
            catch (Exception ex)
            {
                error = $"无法创建快捷键监听窗口：{ex.Message}";
                AppLogger.Error("创建全局快捷键监听窗口失败", ex);
                return false;
            }

            lock (_sync)
            {
                if (_source is null)
                {
                    error = "快捷键监听窗口不可用";
                    return false;
                }

                if (!RegisterHotKey(_source.Handle, HotkeyId, value.ToWin32Modifiers() | ModNoRepeat, virtualKey))
                {
                    var code = Marshal.GetLastWin32Error();
                    error = code == ErrorHotkeyAlreadyRegistered
                        ? $"快捷键 {value} 已被其他程序占用"
                        : $"注册快捷键 {value} 失败（错误码 {code}）";
                    AppLogger.Warning($"注册全局快捷键失败：{value}，{error}");
                    return false;
                }

                _current = value;
            }

            AppLogger.Info($"已注册全局快捷键：{value}");
            return true;
        }

        /// <summary>注销当前快捷键（保留监听窗口以便下次注册）。</summary>
        public void Unregister()
        {
            lock (_sync)
            {
                if (_current is null)
                    return;

                if (_source is not null)
                {
                    try
                    {
                        UnregisterHotKey(_source.Handle, HotkeyId);
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Debug($"注销全局快捷键失败：{ex.Message}");
                    }
                }

                _current = null;
            }
        }

        /// <summary>应用退出时调用：注销快捷键并释放消息窗口。</summary>
        public void Shutdown()
        {
            HwndSource? source;
            lock (_sync)
            {
                if (_current is not null && _source is not null)
                {
                    try
                    {
                        UnregisterHotKey(_source.Handle, HotkeyId);
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Debug($"注销全局快捷键失败：{ex.Message}");
                    }
                }

                _current = null;
                source = _source;
                _source = null;
            }

            if (source is null)
                return;

            try
            {
                source.RemoveHook(WndProc);
                source.Dispose();
            }
            catch (Exception ex)
            {
                AppLogger.Debug($"释放快捷键监听窗口失败：{ex.Message}");
            }
        }

        private void EnsureSource()
        {
            lock (_sync)
            {
                if (_source is not null)
                    return;

                var parameters = new HwndSourceParameters("ShiJing.GlobalHotkey")
                {
                    ParentWindow = HwndMessage,
                    WindowStyle = 0,
                    ExtendedWindowStyle = 0,
                };

                _source = new HwndSource(parameters);
                _source.AddHook(WndProc);
            }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != WmHotkey || wParam.ToInt32() != HotkeyId)
                return IntPtr.Zero;

            handled = true;
            try
            {
                HotkeyPressed?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                AppLogger.Error("处理全局快捷键失败", ex);
            }

            return IntPtr.Zero;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    }
}
