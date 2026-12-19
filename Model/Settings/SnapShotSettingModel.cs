using System.IO;

namespace ShiJing.Model.Settings
{
    public class SnapShotSettingModel : BindableBase
    {
        private string _snapShotDirectory = Path.Combine(AppContext.BaseDirectory, "snapshots");

        /// <summary>截图保存目录。</summary>
        public string SnapShotDirectory
        {
            get => _snapShotDirectory;
            set => SetProperty(ref _snapShotDirectory, value);
        }

        private string _captureHotkey = "Ctrl+Alt+S";

        /// <summary>
        /// 全局截图快捷键文本（如 <c>Ctrl+Alt+S</c>）；为空表示不启用快捷键。
        /// 由 GlobalHotkeyService 通过 RegisterHotKey 全局监听，应用不在前台时也生效。
        /// </summary>
        public string CaptureHotkey
        {
            get => _captureHotkey;
            set => SetProperty(ref _captureHotkey, value);
        }

        private bool _showAuxiliaryLines;

        /// <summary>屏幕框选截图时是否显示对齐辅助线（传递给 ScreenGrab）。</summary>
        public bool ShowAuxiliaryLines
        {
            get => _showAuxiliaryLines;
            set => SetProperty(ref _showAuxiliaryLines, value);
        }
    }
}
