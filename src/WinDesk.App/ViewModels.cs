using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace WinDesk.App;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Raise([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }
}

public sealed class WindowVm : Observable
{
    public required IntPtr Handle { get; init; }
    public required Guid DesktopId { get; init; }
    public ImageSource? Icon { get => _icon; set => Set(ref _icon, value); }
    private ImageSource? _icon;
    public string Initial { get; init; } = "?";

    private string _title = "";
    public string Title { get => _title; set => Set(ref _title, value); }

    private string _processName = "";
    public string ProcessName { get => _processName; set => Set(ref _processName, value); }

    private bool _isMinimized;
    public bool IsMinimized { get => _isMinimized; set => Set(ref _isMinimized, value); }

    public string HandleHex => $"0x{Handle.ToInt64():X}";
}

public sealed class DesktopVm : Observable
{
    public DesktopVm(Guid id, int index, string name, bool isCurrent)
    {
        Id = id; _index = index; _name = name; _isCurrent = isCurrent;
        Windows.CollectionChanged += (_, _) => { Raise(nameof(Count)); Raise(nameof(IsEmpty)); Raise(nameof(CountText)); };
    }

    public Guid Id { get; }
    public ObservableCollection<WindowVm> Windows { get; } = [];

    private int _index;
    public int Index { get => _index; set { if (Set(ref _index, value)) { Raise(nameof(Label)); Raise(nameof(DisplayName)); } } }

    private string _name = "";
    public string Name { get => _name; set { if (Set(ref _name, value)) Raise(nameof(DisplayName)); } }

    private bool _isCurrent;
    public bool IsCurrent { get => _isCurrent; set => Set(ref _isCurrent, value); }

    private bool _isEditing;
    /// <summary>是否处于"改名字"的编辑态（卡片头换成输入框）。</summary>
    public bool IsEditing
    {
        get => _isEditing;
        set { if (Set(ref _isEditing, value)) Raise(nameof(IsNotEditing)); }
    }

    public bool IsNotEditing => !_isEditing;

    private string _editName = "";
    /// <summary>编辑中的临时文本，取消时丢弃。</summary>
    public string EditName { get => _editName; set => Set(ref _editName, value); }

    public void BeginEdit()
    {
        EditName = Name;
        IsEditing = true;
    }

    public void CancelEdit()
    {
        IsEditing = false;
        EditName = "";
    }

    public string Label => $"桌面 {Index + 1}";
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Label : $"{Label} · {Name}";
    public int Count => Windows.Count;
    public bool IsEmpty => Windows.Count == 0;
    public string CountText => Windows.Count == 0 ? "无窗口" : $"{Windows.Count} 个窗口";
}
