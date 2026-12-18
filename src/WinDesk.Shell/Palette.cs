using System.Drawing;

namespace WinDesk.Shell;

/// <summary>配色，与 WPF 版 App.xaml 保持一致。</summary>
internal static class Palette
{
    public static readonly Color Bg = Color.FromArgb(0x1B, 0x1B, 0x1F);
    public static readonly Color BarBg = Color.FromArgb(0x20, 0x20, 0x24);
    public static readonly Color CardBg = Color.FromArgb(0x25, 0x25, 0x29);
    public static readonly Color CardHeadBg = Color.FromArgb(0x2A, 0x2A, 0x30);
    public static readonly Color RowBg = Color.FromArgb(0x2D, 0x2D, 0x33);
    public static readonly Color RowHoverBg = Color.FromArgb(0x37, 0x37, 0x3F);
    public static readonly Color Border = Color.FromArgb(0x3A, 0x3A, 0x43);
    public static readonly Color Fg = Color.FromArgb(0xE8, 0xE8, 0xEC);
    public static readonly Color Dim = Color.FromArgb(0x9A, 0x9A, 0xA6);
    public static readonly Color Accent = Color.FromArgb(0x4E, 0x9C, 0xF5);
    public static readonly Color AccentDim = Color.FromArgb(0x2B, 0x4A, 0x73);
    public static readonly Color AccentText = Color.FromArgb(0x9C, 0xCC, 0xFF);
    public static readonly Color Warn = Color.FromArgb(0xE0, 0x81, 0x5B);
    public static readonly Color BtnBg = Color.FromArgb(0x2F, 0x2F, 0x36);
    public static readonly Color BtnHoverBg = Color.FromArgb(0x3B, 0x3B, 0x45);
    public static readonly Color BtnDownBg = Color.FromArgb(0x4A, 0x4A, 0x56);
    public static readonly Color IconBg = Color.FromArgb(0x3A, 0x3A, 0x44);
    public static readonly Color EmptyFg = Color.FromArgb(0x6E, 0x6E, 0x7A);
    public static readonly Color EditBg = Color.FromArgb(0x1B, 0x1B, 0x1F);
}
