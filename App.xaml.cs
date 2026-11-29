using ShiJing.Utils.Logger;
using ShiJing.Utils.Settings;
using System.Windows;
using Serilog;
using ShiJing.Services.Categories;
namespace ShiJing
{
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            // 启动时加载持久化配置（文件不存在则生成默认 settings.json），
            // 并应用到全局 LoggerService，覆盖单例的默认配置。
            var settings = SettingsManager.LoadOrCreate();

            LogConfig.Initialize();

            // 分类数据保存在本地 SQLite 数据库（%LOCALAPPDATA%\ShiJing\shijing.db），
            // 启动时确保数据库与表结构已创建，失败不阻断应用启动。
            try
            {
                CategoryService.Instance.Initialize();
                AppLogger.Info($"分类数据库：{CategoryService.Instance.DatabasePath}");
            }
            catch (Exception ex)
            {
                AppLogger.Error("初始化分类数据库失败", ex);
                MessageBox.Show(
                    $"分类数据库初始化失败，分类功能可能不可用：{ex.Message}",
                    "拾镜",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }

            AppLogger.Info("应用启动");

            base.OnStartup(e);
        }

        protected override void OnExit(ExitEventArgs e)
        {
            AppLogger.Info("应用退出");

            // 刷新并关闭异步日志管道
            Log.CloseAndFlush();

            base.OnExit(e);
        }
    }
}
