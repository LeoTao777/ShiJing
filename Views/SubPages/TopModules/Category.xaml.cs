using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ShiJing.Model.Categories;
using ShiJing.ViewModels.Categorys;

namespace ShiJing.Views.SubPages.TopModules
{
    /// <summary>
    /// Category.xaml 的交互逻辑：分类定义管理。
    /// </summary>
    public partial class Category : UserControl
    {
        public Category()
        {
            InitializeComponent();
            DataContext = new CategoryViewModel();
        }

        private CategoryViewModel ViewModel => (CategoryViewModel)DataContext;

        /// <summary>每次重新进入分类页都从数据库读取最新分类。</summary>
        private void Category_Loaded(object sender, RoutedEventArgs e) => ViewModel.Load();

        /// <summary>树节点选中变化时同步右侧的层级详情。</summary>
        private void CategoryTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            if (e.NewValue is VideoCategory category)
                ViewModel.SelectCategoryFromTree(category);
        }

        /// <summary>排序号输入框只允许数字。</summary>
        private void NumberTextBox_PreviewTextInput(object sender, TextCompositionEventArgs e) =>
            e.Handled = e.Text.Any(character => !char.IsDigit(character));
    }
}
