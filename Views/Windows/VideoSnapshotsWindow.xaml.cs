using System.Windows;
using ShiJing.Model.Video;
using ShiJing.ViewModels.Videos;

namespace ShiJing.Views.Windows
{
    /// <summary>
    /// 视频截图独立窗口：左侧列表 + 右侧大图预览，可把任意一张截图设为视频卡片缩略图。
    /// </summary>
    public partial class VideoSnapshotsWindow : Window
    {
        private readonly VideoSnapshotsViewModel _viewModel;

        public VideoSnapshotsWindow(VideoItem video)
        {
            InitializeComponent();
            _viewModel = new VideoSnapshotsViewModel(video);
            DataContext = _viewModel;

            Loaded += (_, _) => _ = _viewModel.LoadAsync();
            Closed += (_, _) => _viewModel.Dispose();
        }

        private void DeleteButton_Click(object sender, RoutedEventArgs e)
        {
            if (_viewModel.SelectedSnapshot is not { } snapshot)
                return;

            var result = MessageBox.Show(
                this,
                $"删除这张截图？\n{snapshot.FilePath}",
                "拾镜",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (result == MessageBoxResult.Yes)
                _viewModel.DeleteSelected();
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
    }
}
