using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace GitMirror.Ui.Views;

/// <summary>
/// 记住用户拖动后的表格列宽：%LOCALAPPDATA%\SystemToolkit\gitmirror-ui.json，下次打开还是这个宽度。
/// 列用表头文字标识（XAML 里改默认列宽不影响已保存的值；改了表头文字等于换了一列，按默认宽度来）。
/// </summary>
public sealed class ColumnWidthMemory
{
    /// <summary>拖动过程中列宽会连续变很多次：停手一小会儿再存盘。</summary>
    private const double SaveDelayMs = 600;

    private static readonly TypeConverter Converter = TypeDescriptor.GetConverter(typeof(DataGridLength));

    private readonly DataGrid _grid;
    private readonly string _storePath;

    /// <summary>XAML 里写的原始列宽（「恢复默认列宽」用）。</summary>
    private readonly Dictionary<string, DataGridLength> _defaults = new(StringComparer.Ordinal);

    /// <summary>上次存盘的列宽：和现在的一样就不重复写文件。</summary>
    private Dictionary<string, string> _saved = new(StringComparer.Ordinal);

    private readonly DispatcherTimer _timer;

    public static string DefaultStorePath => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemToolkit", "gitmirror-ui.json");

    /// <summary>开始记住这个表格的列宽；storePath 默认是本机数据目录里的文件（测试可以指到别处）。</summary>
    public static ColumnWidthMemory Attach(DataGrid grid, string? storePath = null)
    {
        var memory = new ColumnWidthMemory(grid, storePath ?? DefaultStorePath);
        memory.Restore();
        return memory;
    }

    private ColumnWidthMemory(DataGrid grid, string storePath)
    {
        _grid = grid;
        _storePath = storePath;
        foreach (var column in grid.Columns)
        {
            if (Key(column) is not { Length: > 0 } key) continue;
            _defaults[key] = column.Width;
            column.PropertyChanged += OnColumnChanged;
        }
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(SaveDelayMs) };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            Save();
        };
    }

    /// <summary>恢复成 XAML 里的默认列宽。</summary>
    public void Reset()
    {
        foreach (var column in _grid.Columns)
        {
            if (Key(column) is { Length: > 0 } key && _defaults.TryGetValue(key, out var width)) column.Width = width;
        }
        _saved = Current();
        Write(_saved);
    }

    private void OnColumnChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        // 拖动列头边缘时 DataGrid 会改写列的 Width（像素列变成新的像素值，比例列改写比例权重），所以盯这个属性就够
        if (e.Property != DataGridColumn.WidthProperty) return;
        _timer.Stop();
        _timer.Start();
    }

    private void Restore()
    {
        Dictionary<string, string> saved;
        try
        {
            saved = Read();
        }
        catch
        {
            return;   // 文件坏了：用 XAML 里的默认列宽，下次拖动时会重写
        }
        foreach (var column in _grid.Columns)
        {
            if (Key(column) is not { Length: > 0 } key || !saved.TryGetValue(key, out var spec)) continue;
            try
            {
                if (Converter.ConvertFromString(null, CultureInfo.InvariantCulture, spec) is DataGridLength width) column.Width = width;
            }
            catch
            {
                // 写坏了的值不管，这一列按默认宽度来
            }
        }
        _saved = Current();
    }

    private void Save()
    {
        var current = Current();
        if (current.Count == _saved.Count && current.All(kv => _saved.TryGetValue(kv.Key, out var v) && v == kv.Value)) return;
        _saved = current;
        Write(current);
    }

    private Dictionary<string, string> Current()
    {
        var current = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var column in _grid.Columns)
        {
            if (Key(column) is { Length: > 0 } key) current[key] = Format(column.Width);
        }
        return current;
    }

    private static string? Key(DataGridColumn column) =>
        column.Header?.ToString()?.Trim() is { Length: > 0 } header ? header : null;

    /// <summary>存成 XAML 里的写法：像素列是数字，比例列带星号（"2.6*"）——窗口拉大时还按比例伸缩。</summary>
    private static string Format(DataGridLength width) => width.IsStar
        ? width.Value.ToString("0.###", CultureInfo.InvariantCulture) + "*"
        : width.IsAuto ? "Auto" : width.Value.ToString("0.##", CultureInfo.InvariantCulture);

    private Dictionary<string, string> Read() =>
        File.Exists(_storePath) && JsonSerializer.Deserialize<LayoutFile>(File.ReadAllText(_storePath)) is { } layout
            ? layout.Columns
            : [];

    private void Write(Dictionary<string, string> columns)
    {
        try
        {
            File.WriteAllText(_storePath, JsonSerializer.Serialize(new LayoutFile { Columns = columns }));
        }
        catch
        {
            // 列宽记不住不影响使用，下次再存
        }
    }

    private sealed class LayoutFile
    {
        public Dictionary<string, string> Columns { get; set; } = [];
    }
}
