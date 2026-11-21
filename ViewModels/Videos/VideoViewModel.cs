using Microsoft.Win32;
using Prism.Commands;
using Prism.Mvvm;
using ShiJing.Model.Video;
using ShiJing.Services;
using ShiJing.Utils.Logger;
using ShiJing.Views.Controls.SegmentedControl;
using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;

namespace ShiJing.ViewModels.Videos
{
    public class VideoViewModel : BindableBase
    {
        private readonly VideoFileService _videoFileService = new();

        /// <summary>当前文件夹中的视频，供卡片列表绑定。</summary>
        public ObservableCollection<VideoItem> Videos { get; } = new();

        public VideoViewModel()
        {
            SearchCommand = new DelegateCommand<string>(OnSearch);
            OpenFolderCommand = new DelegateCommand(OnOpenFolder);
            OpenItemFolderCommand = new DelegateCommand<VideoItem>(OnOpenItemFolder);
            RemoveVideoCommand = new DelegateCommand<VideoItem>(OnRemoveVideo);
            PlayVideoCommand = new DelegateCommand<VideoItem>(OnPlayVideo);
        }

        private string _selectedFilter = "全部";

        /// <summary>
        /// 当前选中的筛选/排序项标题（与 SegmentedControl.SelectedValue 双向绑定）。
        /// </summary>
        public string SelectedFilter
        {
            get => _selectedFilter;
            set => SetProperty(ref _selectedFilter, value);
        }

        private SegmentedSortDirection _sortDirection = SegmentedSortDirection.None;

        /// <summary>
        /// 当前排序方向（与 SegmentedControl.SortDirection 双向绑定）。
        /// 选中排序项（按日期/按大小/按时长）时为正向或逆向，选中其他项时为 None。
        /// </summary>
        public SegmentedSortDirection SortDirection
        {
            get => _sortDirection;
            set => SetProperty(ref _sortDirection, value);
        }

        private int totalCount;
        public int TotalCount
        {
            get => totalCount;
            set => SetProperty(ref totalCount, value);
        }

        private string selectedValue = "all";
        public string SelectedValue
        {
            get => selectedValue;
            set => SetProperty(ref selectedValue, value);
        }

        public DelegateCommand<string> SearchCommand { get; }
        public DelegateCommand OpenFolderCommand { get; }

        /// <summary>卡片菜单：打开文件所在位置。</summary>
        public DelegateCommand<VideoItem> OpenItemFolderCommand { get; }

        /// <summary>卡片菜单：从列表移除记录（不删除磁盘文件）。</summary>
        public DelegateCommand<VideoItem> RemoveVideoCommand { get; }

        /// <summary>卡片菜单 / 双击缩略图：播放视频。</summary>
        public DelegateCommand<VideoItem> PlayVideoCommand { get; }

        private void OnSearch(string query)
        {
            AppLogger.Info($"Search for {query}");
        }

        private async void OnOpenFolder()
        {
            var dialog = new OpenFolderDialog
            {
                Title = "打开视频文件夹",
            };
            if (dialog.ShowDialog() != true)
                return;

            try
            {
                // 扫描只读取文件基本信息并找出缩略图路径，图片解码由卡片按需在后台完成。
                var items = await _videoFileService.ScanFolderAsync(dialog.FolderName);
                Videos.Clear();
                foreach (var item in items)
                    Videos.Add(item);

                TotalCount = Videos.Count;
                AppLogger.Info($"已加载 {Videos.Count} 个视频：{dialog.FolderName}");
            }
            catch (Exception ex)
            {
                AppLogger.Error("加载视频文件夹失败", ex);
                MessageBox.Show($"加载视频失败：{ex.Message}", "拾镜", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void OnOpenItemFolder(VideoItem item)
        {
            if (item is null || !File.Exists(item.FilePath))
                return;

            Launch("explorer.exe", $"/select,\"{item.FilePath}\"");
        }

        private void OnRemoveVideo(VideoItem item)
        {
            if (item is null)
                return;

            Videos.Remove(item);
            TotalCount = Videos.Count;
        }

        private void OnPlayVideo(VideoItem item)
        {
            if (item is null || !File.Exists(item.FilePath))
                return;

            Launch(item.FilePath);
        }

        private static void Launch(string fileName, string? arguments = null)
        {
            try
            {
                var startInfo = new ProcessStartInfo(fileName, arguments ?? string.Empty)
                {
                    UseShellExecute = true,
                };
                Process.Start(startInfo);
            }
            catch (Exception ex)
            {
                AppLogger.Warning($"打开失败：{fileName}，{ex.Message}");
            }
        }
    }
}
