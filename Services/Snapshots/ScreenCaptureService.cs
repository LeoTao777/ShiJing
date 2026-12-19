using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using ScreenGrab;
using ShiJing.Utils.Logger;

namespace ShiJing.Services.Snapshots
{
    /// <summary>
    /// 屏幕区域截图服务（单例），参考 STranslate 的做法：
    /// 底层复用 MIT 开源包 ScreenGrab（<c>ScreenGrabber.CaptureAsync</c>），
    /// 在每个显示器上弹出置顶半透明遮罩窗口显示冻结的全屏截图，用户鼠标框选区域后
    /// 从冻结画面中裁剪出 <see cref="Bitmap"/> 返回；Esc 或右键取消返回 null。
    ///
    /// 截图前会先隐藏应用主窗口（与 STranslate 一致）再等待 150ms，避免把应用自己截进去；
    /// 截图完成后恢复主窗口。
    /// </summary>
    public sealed class ScreenCaptureService
    {
        /// <summary>隐藏主窗口后等待其从屏幕上消失的时间（毫秒）。</summary>
        private const int HideWindowDelayMs = 150;

        private bool _isCapturing;

        private ScreenCaptureService()
        {
        }

        public static ScreenCaptureService Instance { get; } = new();

        /// <summary>当前是否有截图选区正在进行。</summary>
        public bool IsCapturing => _isCapturing;

        /// <summary>
        /// 进入屏幕框选截图，返回选区位图；用户取消或失败时返回 null。
        /// 必须在 UI 线程调用（内部会创建 WPF 遮罩窗口）。
        /// </summary>
        public async Task<Bitmap?> CaptureAsync(bool showAuxiliaryLines = false)
        {
            if (_isCapturing || ScreenGrabber.IsCapturing)
                return null;

            _isCapturing = true;

            var hiddenWindows = new List<Window>();
            Window? previouslyActive = null;

            try
            {
                // 与 STranslate 一致：可见且非置顶的应用窗口先隐藏，让待截画面完整露出；
                // 包括主窗口和已打开的其他独立窗口（如截图查看窗口）。
                var windows = Application.Current?.Windows;
                if (windows is not null)
                {
                    foreach (Window window in windows)
                    {
                        if (window is null || !window.IsVisible || window.Topmost || window.WindowState == WindowState.Minimized)
                            continue;

                        if (window.IsActive)
                            previouslyActive = window;

                        window.Hide();
                        hiddenWindows.Add(window);
                    }
                }

                if (hiddenWindows.Count > 0)
                    await Task.Delay(HideWindowDelayMs);

                return await ScreenGrabber.CaptureAsync(showAuxiliaryLines);
            }
            catch (Exception ex)
            {
                AppLogger.Error("屏幕截图失败", ex);
                return null;
            }
            finally
            {
                _isCapturing = false;

                foreach (var window in hiddenWindows)
                    window.Show();

                if (previouslyActive is not null)
                    previouslyActive.Activate();
                else if (hiddenWindows.Count > 0)
                    hiddenWindows[^1].Activate();
            }
        }
    }
}
