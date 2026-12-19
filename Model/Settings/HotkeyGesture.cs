using System;
using System.Collections.Generic;
using System.Windows.Input;

namespace ShiJing.Model.Settings
{
    /// <summary>快捷键修饰键（与 Win32 RegisterHotKey 的 fsModifiers 对应）。</summary>
    [Flags]
    public enum HotkeyModifiers
    {
        None = 0,
        Alt = 1,
        Control = 2,
        Shift = 4,
        Windows = 8,
    }

    /// <summary>
    /// 一个全局快捷键组合（修饰键 + 主键），例如 <c>Ctrl+Alt+S</c>。
    /// 设置里以字符串保存，支持 <see cref="TryParse"/> / <see cref="ToString"/> 互转。
    /// 约束：必须包含至少一个修饰键（纯功能键 F1~F24 除外），避免占用普通按键输入。
    /// </summary>
    public readonly record struct HotkeyGesture(HotkeyModifiers Modifiers, Key Key)
    {
        private const uint ModAlt = 0x0001;
        private const uint ModControl = 0x0002;
        private const uint ModShift = 0x0004;
        private const uint ModWin = 0x0008;

        /// <summary>是否至少包含一个修饰键。</summary>
        public bool HasModifier => Modifiers != HotkeyModifiers.None;

        /// <summary>是否为有效的全局快捷键组合。</summary>
        public bool IsValid => IsValidKey(Key) && (HasModifier || IsFunctionKey(Key));

        /// <summary>主键对应的 Win32 虚拟键码。</summary>
        public uint VirtualKey => (uint)KeyInterop.VirtualKeyFromKey(Key);

        /// <summary>转换为 Win32 RegisterHotKey 使用的 fsModifiers。</summary>
        public uint ToWin32Modifiers()
        {
            uint value = 0;
            if (Modifiers.HasFlag(HotkeyModifiers.Alt))
                value |= ModAlt;
            if (Modifiers.HasFlag(HotkeyModifiers.Control))
                value |= ModControl;
            if (Modifiers.HasFlag(HotkeyModifiers.Shift))
                value |= ModShift;
            if (Modifiers.HasFlag(HotkeyModifiers.Windows))
                value |= ModWin;
            return value;
        }

        public override string ToString()
        {
            var parts = new List<string>(5);
            if (Modifiers.HasFlag(HotkeyModifiers.Control))
                parts.Add("Ctrl");
            if (Modifiers.HasFlag(HotkeyModifiers.Alt))
                parts.Add("Alt");
            if (Modifiers.HasFlag(HotkeyModifiers.Shift))
                parts.Add("Shift");
            if (Modifiers.HasFlag(HotkeyModifiers.Windows))
                parts.Add("Win");
            parts.Add(FormatKey(Key));
            return string.Join("+", parts);
        }

        /// <summary>把 WPF 的 <see cref="ModifierKeys"/> 转换为快捷键修饰键。</summary>
        public static HotkeyModifiers FromModifierKeys(ModifierKeys modifiers)
        {
            var result = HotkeyModifiers.None;
            if (modifiers.HasFlag(ModifierKeys.Control))
                result |= HotkeyModifiers.Control;
            if (modifiers.HasFlag(ModifierKeys.Alt))
                result |= HotkeyModifiers.Alt;
            if (modifiers.HasFlag(ModifierKeys.Shift))
                result |= HotkeyModifiers.Shift;
            if (modifiers.HasFlag(ModifierKeys.Windows))
                result |= HotkeyModifiers.Windows;
            return result;
        }

        /// <summary>解析形如 <c>Ctrl+Alt+S</c> 的文本。</summary>
        public static bool TryParse(string? text, out HotkeyGesture gesture)
        {
            gesture = default;
            if (string.IsNullOrWhiteSpace(text))
                return false;

            var tokens = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (tokens.Length == 0)
                return false;

            var modifiers = HotkeyModifiers.None;
            for (var index = 0; index < tokens.Length - 1; index++)
            {
                switch (tokens[index].ToLowerInvariant())
                {
                    case "ctrl":
                    case "control":
                        modifiers |= HotkeyModifiers.Control;
                        break;
                    case "alt":
                        modifiers |= HotkeyModifiers.Alt;
                        break;
                    case "shift":
                        modifiers |= HotkeyModifiers.Shift;
                        break;
                    case "win":
                    case "windows":
                        modifiers |= HotkeyModifiers.Windows;
                        break;
                    default:
                        return false;
                }
            }

            if (!TryParseKey(tokens[^1], out var key))
                return false;

            var result = new HotkeyGesture(modifiers, key);
            if (!result.IsValid)
                return false;

            gesture = result;
            return true;
        }

        /// <summary>是否是修饰键（左/右 Ctrl、Alt、Shift、Win）。</summary>
        public static bool IsModifierKey(Key key) => key is
            Key.LeftCtrl or Key.RightCtrl or
            Key.LeftAlt or Key.RightAlt or
            Key.LeftShift or Key.RightShift or
            Key.LWin or Key.RWin;

        private static bool IsFunctionKey(Key key) => key >= Key.F1 && key <= Key.F24;

        private static bool IsValidKey(Key key) =>
            key != Key.None
            && key != Key.System
            && key != Key.ImeProcessed
            && key != Key.DeadCharProcessed
            && !IsModifierKey(key);

        private static bool TryParseKey(string token, out Key key)
        {
            key = Key.None;
            if (string.IsNullOrWhiteSpace(token))
                return false;

            if (token.Length == 1)
            {
                var ch = char.ToUpperInvariant(token[0]);
                if (ch is >= 'A' and <= 'Z')
                {
                    key = Key.A + (ch - 'A');
                    return true;
                }

                if (ch is >= '0' and <= '9')
                {
                    key = Key.D0 + (ch - '0');
                    return true;
                }
            }

            return Enum.TryParse(token, ignoreCase: true, out key) && IsValidKey(key);
        }

        private static string FormatKey(Key key)
        {
            if (key is >= Key.A and <= Key.Z)
                return ((char)('A' + (key - Key.A))).ToString();

            if (key is >= Key.D0 and <= Key.D9)
                return ((char)('0' + (key - Key.D0))).ToString();

            return key.ToString();
        }
    }
}
