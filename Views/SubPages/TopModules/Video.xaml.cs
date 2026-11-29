using ShiJing.Model.Categories;
using ShiJing.ViewModels.Videos;
using System.Windows;
using System.Windows.Controls;

namespace ShiJing.Views.SubPages.TopModules
{
    /// <summary>
    /// Video.xaml 的交互逻辑
    /// </summary>
    public partial class Video : UserControl
    {
        public Video()
        {
            InitializeComponent();
            DataContext = new VideoViewModel();

            // 浮层不在主视觉树中，直接绑定集合实例，避免 Popup 内的 ElementName 绑定失效。
            CategoryFilterTree.ItemsSource = ViewModel.CategoryFilterRoots;

            Loaded += Video_Loaded;
        }

        private VideoViewModel ViewModel => (VideoViewModel)DataContext;

        /// <summary>每次重新进入视频页都从数据库刷新分类定义与分配关系。</summary>
        private void Video_Loaded(object sender, RoutedEventArgs e) => ViewModel.Reload();

        /// <summary>点击分类筛选树节点：应用筛选并关闭浮层。</summary>
        private void CategoryFilterNode_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: CategoryFilterNode node })
                return;

            ViewModel.SelectCategoryFilter(node);
            CategoryFilterButton.IsChecked = false;
        }
    }
}
