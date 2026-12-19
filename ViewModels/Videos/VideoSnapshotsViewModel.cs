using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using Prism.Commands;
using Prism.Mvvm;
using ShiJing.Model.Video;
using ShiJing.Services;
using ShiJing.Services.Snapshots;
using ShiJing.Services.Thumbnails;
using ShiJing.Utils.Logger;
using ShiJing.Utils.Settings;

namespace ShiJing.ViewModels.Videos
{
    /// <summary>
    /// 视频截图独立窗口的 ViewModel：列出某个视频的全部截图，左侧列表 + 右侧大图预览，
    /// 支持「设为缩略图」「删除」「打开文件位置」；截图变化（例如窗口打开时按快捷键抓图）自动刷新。
    /// </summary>
    public class VideoSnapshotsViewModel : BindableBase, IDisposable
    {
        /// <summary>列表缩略图解码宽度。</summary>
        private const int ListPreviewDecodeWidth = 200;

        /// <summary>右侧大图预览解码宽度。</summary>
        private const int LargePreviewDecodeWidth = 1280;

        private readonly VideoItem _video;
        private readonly VideoFileService _fileService = new();
        private readonly string _hotkeyText;

        private int _loadVersion;
        private int _previewVersion;
        private bool _disposed;

        public VideoSnapshotsViewModel(VideoItem video)
        {
            _video = video ?? throw new ArgumentNullException(nameof(video));
            _hotkeyText = LoadHotkeyText();

            SetThumbnailCommand = new DelegateCommand(SetSelectedAsThumbnail, CanSetThumbnail);
            DeleteCommand = new DelegateCommand(DeleteSelected, () => SelectedSnapshot is not null);
            OpenLocationCommand = new DelegateCommand(OpenSelectedLocation, () => SelectedSnapshot is not null);

            SnapshotService.Instance.SnapshotsChanged += OnSnapshotsChanged;
        }

        /// <summary>当前视频的全部截图（按时间点 / 主键升序）。</summary>
        public ObservableCollection<VideoSnapshot> Snapshots { get; } = new();

        public string WindowTitle => $"{_video.DisplayName} - 视频截图";

        /// <summary>截图数量摘要。</summary>
        public string SummaryText => Snapshots.Count == 0 ? "暂无截图" : $"共 {Snapshots.Count} 张";

        /// <summary>没有截图时的引导文字。</summary>
        public string EmptyHint => string.IsNullOrWhiteSpace(_hotkeyText)
            ? "该视频还没有截图。在设置页配置截图快捷键后，选中视频卡片按快捷键框选画面即可添加。"
            : $"该视频还没有截图。选中视频卡片后按 {_hotkeyText} 框选画面即可添加。";

        /// <summary>是否没有任何截图。</summary>
        public bool IsEmpty => Snapshots.Count == 0;

        private VideoSnapshot? _selectedSnapshot;

        /// <summary>当前在列表中选中的截图。</summary>
        public VideoSnapshot? SelectedSnapshot
        {
            get => _selectedSnapshot;
            set
            {
                if (!SetProperty(ref _selectedSnapshot, value))
                    return;

                _ = LoadSelectedPreviewAsync(value);
                RaisePropertyChanged(nameof(HasSelection));
                RaisePropertyChanged(nameof(SelectedTitle));
                RaiseCommandStates();
            }
        }

        /// <summary>是否存在选中的截图。</summary>
        public bool HasSelection => SelectedSnapshot is not null;

        /// <summary>选中的截图是否已经是当前缩略图。</summary>
        public bool SelectedIsBound => SelectedSnapshot?.IsBound == true;

        /// <summary>选中截图的描述文本（来源类型 / 尺寸 / 创建时间）。</summary>
        public string SelectedTitle
        {
            get
            {
                if (SelectedSnapshot is not { } snapshot)
                    return string.Empty;

                var kind = string.Equals(snapshot.Source, "screen", StringComparison.OrdinalIgnoreCase)
                    ? "屏幕截图"
                    : snapshot.PositionText;
                var size = snapshot.Width > 0 && snapshot.Height > 0
                    ? $" · {snapshot.Width}×{snapshot.Height}"
                    : string.Empty;
                var time = snapshot.CreatedAt == default
                    ? string.Empty
                    : $" · {snapshot.CreatedAt.LocalDateTime:yyyy-MM-dd HH:mm:ss}";
                return kind + size + time;
            }
        }

        private ImageSource? _selectedPreview;

        /// <summary>右侧大图预览（后台解码，切换选中项时更新）。</summary>
        public ImageSource? SelectedPreview
        {
            get => _selectedPreview;
            private set => SetProperty(ref _selectedPreview, value);
        }

        /// <summary>把选中截图设为视频缩略图。</summary>
        public DelegateCommand SetThumbnailCommand { get; }

        /// <summary>删除选中截图。</summary>
        public DelegateCommand DeleteCommand { get; }

        /// <summary>在资源管理器中定位选中截图文件。</summary>
        public DelegateCommand OpenLocationCommand { get; }

        /// <summary>从数据库重新加载截图列表，并尽量保留当前选中项。</summary>
        public async Task LoadAsync()
        {
            var version = ++_loadVersion;
            var previousSelectedPath = SelectedSnapshot?.FilePath;

            IReadOnlyList<VideoSnapshot> snapshots;
            string? boundPath;
            try
            {
                snapshots = await Task.Run(() => SnapshotService.Instance.GetSnapshots(_video.FilePath))
                    .ConfigureAwait(true);
                boundPath = await Task.Run(() => VideoThumbnailService.Instance.GetThumbnailPath(_video.FilePath))
                    .ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                AppLogger.Warning($"读取视频截图列表失败：{_video.FilePath}，{ex.Message}");
                return;
            }

            if (version != _loadVersion)
                return;

            Snapshots.Clear();
            foreach (var snapshot in snapshots)
            {
                snapshot.IsBound = !string.IsNullOrWhiteSpace(boundPath)
                    && string.Equals(boundPath, snapshot.FilePath, StringComparison.OrdinalIgnoreCase);
                Snapshots.Add(snapshot);
            }

            _video.SnapshotCount = snapshots.Count;
            RaisePropertyChanged(nameof(SummaryText));
            RaisePropertyChanged(nameof(IsEmpty));
            RaisePropertyChanged(nameof(EmptyHint));

            // 恢复选中项：优先之前的选中项，其次当前绑定缩略图，最后第一张。
            var target = Snapshots.FirstOrDefault(item =>
                    string.Equals(item.FilePath, previousSelectedPath, StringComparison.OrdinalIgnoreCase))
                ?? Snapshots.FirstOrDefault(item => item.IsBound)
                ?? Snapshots.FirstOrDefault();
            SelectedSnapshot = target;

            // 列表缩略图后台解码（解码结果已 Freeze，可安全在 UI 线程赋值）。
            await Task.WhenAll(snapshots.Select(async snapshot =>
            {
                var preview = await VideoFileService
                    .LoadThumbnailAsync(snapshot.FilePath, ListPreviewDecodeWidth)
                    .ConfigureAwait(true);
                if (version == _loadVersion)
                    snapshot.Preview = preview;
            }));
        }

        /// <summary>把当前选中的截图设为视频卡片缩略图。</summary>
        public void SetSelectedAsThumbnail()
        {
            if (SelectedSnapshot is not { } snapshot)
                return;

            try
            {
                SnapshotService.Instance.BindSnapshot(snapshot);

                foreach (var item in Snapshots)
                    item.IsBound = ReferenceEquals(item, snapshot);

                // 直接更新 VideoItem，卡片已订阅 PropertyChanged，会自动刷新封面。
                _video.Thumbnail = null;
                _video.ThumbnailPath = snapshot.FilePath;

                RaisePropertyChanged(nameof(SelectedIsBound));
                RaiseCommandStates();
                AppLogger.Info($"已在截图窗口设置缩略图：{snapshot.FilePath}");
            }
            catch (Exception ex)
            {
                AppLogger.Error("设置视频缩略图失败", ex);
                ShowMessage($"设置缩略图失败：{ex.Message}", MessageBoxImage.Warning);
            }
        }

        /// <summary>
        /// 删除当前选中的截图（不弹确认框，由窗口 code-behind 确认后调用）。
        /// 若删除的是当前缩略图，则恢复为默认缩略图（配套封面图 / 系统缩略图）。
        /// </summary>
        public void DeleteSelected()
        {
            if (SelectedSnapshot is not { } snapshot)
                return;

            var index = Snapshots.IndexOf(snapshot);
            try
            {
                var wasBound = SnapshotService.Instance.DeleteSnapshot(snapshot);
                Snapshots.Remove(snapshot);
                _video.SnapshotCount = SnapshotService.Instance.GetSnapshotCount(_video.FilePath);

                if (wasBound)
                {
                    var fallback = _fileService.FindThumbnailPath(_video);
                    _video.Thumbnail = null;
                    _video.ThumbnailPath = fallback;
                }

                SelectedSnapshot = Snapshots.Count == 0
                    ? null
                    : Snapshots[Math.Min(Math.Max(index, 0), Snapshots.Count - 1)];

                RaisePropertyChanged(nameof(SummaryText));
                RaisePropertyChanged(nameof(IsEmpty));
            }
            catch (Exception ex)
            {
                AppLogger.Error("删除截图失败", ex);
                ShowMessage($"删除截图失败：{ex.Message}", MessageBoxImage.Warning);
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            SnapshotService.Instance.SnapshotsChanged -= OnSnapshotsChanged;
            _loadVersion++;
            _previewVersion++;
        }

        private bool CanSetThumbnail() => SelectedSnapshot is not null && !SelectedSnapshot.IsBound;

        private async Task LoadSelectedPreviewAsync(VideoSnapshot? snapshot)
        {
            var version = ++_previewVersion;
            SelectedPreview = null;
            if (snapshot is null)
                return;

            var image = await VideoFileService
                .LoadThumbnailAsync(snapshot.FilePath, LargePreviewDecodeWidth)
                .ConfigureAwait(true);
            if (version != _previewVersion)
                return;

            SelectedPreview = image;
        }

        private void OpenSelectedLocation()
        {
            if (SelectedSnapshot is not { } snapshot || !File.Exists(snapshot.FilePath))
                return;

            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{snapshot.FilePath}\"")
                {
                    UseShellExecute = true,
                });
            }
            catch (Exception ex)
            {
                AppLogger.Warning($"打开截图文件位置失败：{snapshot.FilePath}，{ex.Message}");
            }
        }

        private void OnSnapshotsChanged(object? sender, SnapshotsChangedEventArgs e)
        {
            if (_disposed || !string.Equals(e.VideoPath, _video.FilePath, StringComparison.OrdinalIgnoreCase))
                return;

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is null)
                return;

            if (dispatcher.CheckAccess())
                _ = LoadAsync();
            else
                dispatcher.BeginInvoke(new Action(() => _ = LoadAsync()));
        }

        private void RaiseCommandStates()
        {
            RaisePropertyChanged(nameof(SelectedIsBound));
            SetThumbnailCommand.RaiseCanExecuteChanged();
            DeleteCommand.RaiseCanExecuteChanged();
            OpenLocationCommand.RaiseCanExecuteChanged();
        }

        private static string LoadHotkeyText()
        {
            try
            {
                return SettingsManager.LoadOrCreate().SnapShot.CaptureHotkey ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private void ShowMessage(string message, MessageBoxImage image)
        {
            var owner = Application.Current?.Windows
                .OfType<Window>()
                .FirstOrDefault(window => window.IsActive) ?? Application.Current?.MainWindow;

            if (owner is null)
                MessageBox.Show(message, "拾镜", MessageBoxButton.OK, image);
            else
                MessageBox.Show(owner, message, "拾镜", MessageBoxButton.OK, image);
        }
    }
}
