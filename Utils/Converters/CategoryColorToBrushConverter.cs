using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;

namespace ShiJing.Utils.Converters
{
    /// <summary>
    /// 把分类的 <c>#RRGGBB</c> 颜色字符串转换为画刷，供列表色条 / 弹出层圆点使用。
    /// 解析失败时回退到默认强调色。
    /// </summary>
    public sealed class CategoryColorToBrushConverter : IValueConverter
    {
        // 按颜色值缓存冻结画刷，避免列表滚动时反复创建。
        private static readonly System.Collections.Generic.Dictionary<string, Brush> Cache =
            new(StringComparer.OrdinalIgnoreCase);

        private static readonly Brush FallbackBrush = CreateBrush("#2563EB");

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is string color && !string.IsNullOrWhiteSpace(color))
            {
                try
                {
                    if (ColorConverter.ConvertFromString(color) is Color parsed)
                        return CreateBrush(parsed, color);
                }
                catch
                {
                    // 忽略非法颜色，落到默认画刷。
                }
            }

            return FallbackBrush;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            Binding.DoNothing;

        private static Brush CreateBrush(string color) =>
            ColorConverter.ConvertFromString(color) is Color parsed
                ? CreateBrush(parsed, color)
                : FallbackBrush;

        private static Brush CreateBrush(Color color, string key)
        {
            if (Cache.TryGetValue(key, out var cached))
                return cached;

            var brush = new SolidColorBrush(color);
            brush.Freeze();
            Cache[key] = brush;
            return brush;
        }
    }
}
