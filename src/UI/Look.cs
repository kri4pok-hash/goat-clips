using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Otkat;

public static class Look
{
    public static readonly Color[] TrackColor = { C("#A1A1AA"), C("#4C9BFF"), C("#8B7CFF"), C("#FF6FA8"), C("#2EC4B6"), C("#5DD879"), C("#A1A1AA") };
    public static Color C(string s) => (Color)ColorConverter.ConvertFromString(s);
    public static Brush B(string key) => (Brush)Application.Current.FindResource(key);
    public static Style S(string key) => (Style)Application.Current.FindResource(key);
    public static SolidColorBrush Solid(Color c, double a = 1) { var b = new SolidColorBrush(c) { Opacity = a }; b.Freeze(); return b; }
    public static TextBlock Text(string t, double size = 14, bool bold = false, bool mute = false) => new() { Text = t, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, Foreground = B(mute ? "Mute" : "Text"), FontFamily = (FontFamily)Application.Current.FindResource("Ui"), TextTrimming = TextTrimming.CharacterEllipsis };
    public static TextBlock Glyph(string g, double size = 15) => new() { Text = g, Style = S("Icon"), FontSize = size };
    public static double Db(float v) => v <= 0.0008 ? 0 : Math.Clamp((20 * Math.Log10(v) + 54) / 54, 0, 1);

    /// <summary>Кнопка удаления: первый щелчок спрашивает, второй удаляет.</summary>
    public static Button Confirm(string tip, Action act)
    {
        var b = new Button { Style = S("IconBtn"), Content = "\uE74D", ToolTip = tip }; bool armed = false;
        void Reset() { armed = false; b.Content = "\uE74D"; b.Width = 34; b.ClearValue(Control.FontFamilyProperty); b.Style = S("IconBtn"); b.ClearValue(Control.ForegroundProperty); b.ClearValue(Control.FontSizeProperty); }
        b.Click += (_, e) => { e.Handled = true; if (armed) { Reset(); act(); return; } armed = true; b.Width = 76; b.FontFamily = (FontFamily)Application.Current.FindResource("Ui"); b.FontSize = 13; b.Content = "Удалить?"; b.Foreground = B("Rec"); };
        b.MouseLeave += (_, _) => Reset(); b.LostKeyboardFocus += (_, _) => Reset();
        return b;
    }
}
