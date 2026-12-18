using System.Drawing;

namespace WinDesk.Shell;

public sealed class WindowItem
{
    public IntPtr Handle { get; init; }
    public Guid DesktopId { get; set; }
    public string Title { get; set; } = "";
    public string ProcessName { get; set; } = "";
    public bool IsMinimized { get; set; }
    public Bitmap? Icon { get; set; }
    public string Initial { get; init; } = "?";
}

public sealed class DesktopItem
{
    public Guid Id { get; init; }
    public int Index { get; set; }
    public string Name { get; set; } = "";
    public bool IsCurrent { get; set; }
    public List<WindowItem> Windows { get; } = [];

    public string Label => $"桌面 {Index + 1}";
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Label : $"{Label} · {Name}";
}
