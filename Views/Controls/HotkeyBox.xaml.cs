using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ShiJing.Model.Settings;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace ShiJing.Views.Controls
{
    /// <summary>
    /// 快捷键录入控件：点击显示框后进入监听状态，用户按下组合键即写入 <see cref="Hotkey"/>；
    /// Esc 取消录入，Backspace / Delete 清空，"清除" 按钮也清空。
    /// 通过依赖属性双向绑定到设置模型（格式形如 <c>Ctrl+Alt+S</c>）。
    /// </summary>
    public partial class HotkeyBox : UserControl
    {
        private static readonly Brush CapturingBorderBrush = CreateFrozenBrush(0x25, 0x63, 0xEB);
        private static readonly Brush DefaultBorderBrush = CreateFrozenBrush(0x94, 0xA3, 0xB8);

        private bool _isCapturing;

        /// <summary>快捷键文本（双向绑定），如 <c>Ctrl+Alt+S</c>；为空表示未设置。</summary>
        public string Hotkey
        {
            get => (string)GetValue(HotkeyProperty);
            set => SetValue(HotkeyProperty, value);
        }

        public static readonly DependencyProperty HotkeyProperty =
            DependencyProperty.Register(
                nameof(Hotkey),
                typeof(string),
                typeof(HotkeyBox),
                new FrameworkPropertyMetadata(
                    string.Empty,
                    FrameworkPropertyMetadataOptions.BindsTwoWayByDefault | FrameworkPropertyMetadataOptions.Journal,
                    OnHotkeyChanged));

        public HotkeyBox()
        {
            InitializeComponent();
            UpdateDisplay();
        }

        private static void OnHotkeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var box = (HotkeyBox)d;
            if (!box._isCapturing)
                box.UpdateDisplay();
        }

        private void InputBorder_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            BeginCapture();
            e.Handled = true;
        }

        private void ClearButton_Click(object sender, RoutedEventArgs e)
        {
            SetCurrentValue(HotkeyProperty, string.Empty);
            EndCapture();
        }

        private void InputBorder_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (_isCapturing)
                EndCapture();
        }

        private void InputBorder_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (!_isCapturing)
                return;

            e.Handled = true;

            // Alt 组合键在 WPF 中会以 Key.System 传递，真正的主键放在 SystemKey。
            var key = e.Key == Key.System ? e.SystemKey : e.Key;

            if (key == Key.Escape)
            {
                EndCapture();
                return;
            }

            if (key is Key.Back or Key.Delete)
            {
                SetCurrentValue(HotkeyProperty, string.Empty);
                EndCapture();
                return;
            }

            // 只按了修饰键：等待主键，显示当前已按下的修饰键。
            if (key == Key.None || HotkeyGesture.IsModifierKey(key))
            {
                ShowCapturingModifiers();
                return;
            }

            var modifiers = HotkeyGesture.FromModifierKeys(Keyboard.Modifiers);
            var gesture = new HotkeyGesture(modifiers, key);
            if (!gesture.IsValid)
            {
                DisplayText.Text = "需要包含 Ctrl / Alt / Shift / Win 修饰键";
                return;
            }

            SetCurrentValue(HotkeyProperty, gesture.ToString());
            EndCapture();
        }

        private void BeginCapture()
        {
            _isCapturing = true;
            InputBorder.BorderBrush = CapturingBorderBrush;
            DisplayText.Text = "请按下快捷键（Esc 取消）";
            Focus();
            Keyboard.Focus(this);
        }

        private void EndCapture()
        {
            _isCapturing = false;
            InputBorder.BorderBrush = DefaultBorderBrush;
            UpdateDisplay();
        }

        private void ShowCapturingModifiers()
        {
            var modifiers = HotkeyGesture.FromModifierKeys(Keyboard.Modifiers);
            DisplayText.Text = modifiers == HotkeyModifiers.None
                ? "请按下快捷键（Esc 取消）"
                : $"{FormatModifiers(modifiers)} + …";
        }

        private void UpdateDisplay()
        {
            if (!string.IsNullOrWhiteSpace(Hotkey))
            {
                DisplayText.Text = Hotkey;
                DisplayText.Opacity = 1.0;
                return;
            }

            DisplayText.Text = "未设置（点击后按下快捷键）";
            DisplayText.Opacity = 0.55;
        }

        private static string FormatModifiers(HotkeyModifiers modifiers)
        {
            var text = string.Empty;
            if (modifiers.HasFlag(HotkeyModifiers.Control))
                text += "Ctrl + ";
            if (modifiers.HasFlag(HotkeyModifiers.Alt))
                text += "Alt + ";
            if (modifiers.HasFlag(HotkeyModifiers.Shift))
                text += "Shift + ";
            if (modifiers.HasFlag(HotkeyModifiers.Windows))
                text += "Win + ";
            return text.TrimEnd(' ', '+');
        }

        private static Brush CreateFrozenBrush(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }
    }
}
