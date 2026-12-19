using System.Windows;
using ShiJing.Model.Settings;
using ShiJing.Services.Snapshots;
using ShiJing.Utils.Logger;
using ShiJing.Utils.Settings;

namespace ShiJing.ViewModels.Settings
{
    public class SettingsViewModel : BindableBase
    {
        public SettingsViewModel()
        {
            // 载入已保存的设置（文件不存在时生成默认配置），保证界面反映真实状态
            settingsModel = SettingsManager.LoadOrCreate();

            SaveCommand = new DelegateCommand(Save);
        }

        public SettingsModel settingsModel { get; set; }

        /// <summary>所有可选日志等级，供 ComboBox 绑定。</summary>
        //public LogLevel[] LogLevelValues { get; } = (LogLevel[])Enum.GetValues(typeof(LogLevel));

        /// <summary>保存按钮命令：写入 settings.json 并应用到全局 LoggerService。</summary>
        public DelegateCommand SaveCommand { get; }

        /// <summary>保存设置：持久化到 settings.json，并按新的快捷键文本重新注册全局快捷键。</summary>
        private void Save()
        {
            // 1. 持久化到 settings/settings.json
            SettingsManager.Save(settingsModel);

            // 2. 重新注册全局截图快捷键（编辑后立即生效，无需重启）
            try
            {
                if (SnapshotService.Instance.TryApplyHotkey(settingsModel.SnapShot.CaptureHotkey, out var error))
                {
                    AppLogger.Info(string.IsNullOrWhiteSpace(settingsModel.SnapShot.CaptureHotkey)
                        ? "截图快捷键已清除"
                        : $"截图快捷键已应用：{settingsModel.SnapShot.CaptureHotkey}");
                }
                else if (!string.IsNullOrWhiteSpace(error))
                {
                    AppLogger.Warning($"注册截图快捷键失败：{error}");
                    var owner = Application.Current?.MainWindow;
                    var message = $"{error}\n\n设置已保存，但快捷键暂不可用，请更换组合键后重新保存。";
                    if (owner is null)
                        MessageBox.Show(message, "拾镜", MessageBoxButton.OK, MessageBoxImage.Warning);
                    else
                        MessageBox.Show(owner, message, "拾镜", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("应用截图快捷键失败", ex);
            }
        }
    }
}
