using System.Diagnostics;
using AiImageTool.Core;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Toolkit.Shell.Storage;

namespace AiImageTool.Ui;

public partial class StudioView : UserControl
{
    private StudioModel VM => (StudioModel)DataContext!;
    private Window Owner => (Window)TopLevel.GetTopLevel(this)!;
    private double _scale = 1;
    private Vector _offset;
    private Point? _drag;
    private double _leftWidth = 260, _rightWidth = 250;

    public StudioView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not StudioModel vm) return;
            Templates.ItemsSource = vm.VisibleTemplates.Select(t => t.DisplayName).ToArray();
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(vm.Preview)) Zoom(1);
                if (e.PropertyName == nameof(vm.VisibleTemplates)) Templates.ItemsSource = vm.VisibleTemplates.Select(t => t.DisplayName).ToArray();
            };
        };
        Templates.SelectionChanged += (_, _) =>
        {
            if (Templates.SelectedItem is string name && VM.Templates.FirstOrDefault(t => t.DisplayName == name) is { } template)
            { _ = ApplyTemplate(template); Templates.SelectedIndex = -1; }
        };
        var widths = SettingsStore.Get<double[]>("aiimage.widths");
        if (widths is { Length: 2 })
        {
            _leftWidth = widths[0];
            _rightWidth = widths[1];
        }
        Layout.SizeChanged += (_, _) => FitColumns();
        LeftSplit.DragCompleted += (_, _) => SaveWidths();
        RightSplit.DragCompleted += (_, _) => SaveWidths();
        AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = DragDropEffects.Copy);
        AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            if (e.DataTransfer.TryGetFiles() is { } files) await AddFiles(files.OfType<IStorageFile>().ToArray());
        });
        AddHandler(KeyDownEvent, async (_, e) =>
        {
            if (e.Key != Key.V || e.KeyModifiers != KeyModifiers.Control || VM.Busy) return;
            try
            {
                if (Owner.Clipboard is { } clipboard && (await clipboard.GetDataFormatsAsync()).Contains(DataFormat.Bitmap))
                { e.Handled = true; await PasteImage(); }
            }
            catch (Exception ex) { VM.Status = ImageApi.Explain(ex); }
        }, RoutingStrategies.Tunnel);
        CanvasArea.PointerWheelChanged += (_, e) => { Zoom(_scale * Math.Pow(1.15, e.Delta.Y), false); e.Handled = true; };
        CanvasArea.PointerPressed += (_, e) => { _drag = e.GetPosition(CanvasArea); e.Pointer.Capture(CanvasArea); };
        CanvasArea.PointerReleased += (_, e) => { _drag = null; e.Pointer.Capture(null); };
        CanvasArea.PointerCaptureLost += (_, _) => _drag = null;
        CanvasArea.PointerMoved += (_, e) =>
        {
            if (_drag is not { } p) return;
            var current = e.GetPosition(CanvasArea);
            _offset += current - p;
            _drag = current;
            Zoom(_scale, false);
        };
    }

    private void FitColumns()
    {
        var cols = Layout.ColumnDefinitions;
        cols[0].MinWidth = Left.IsVisible ? 222 : 0;
        cols[4].MinWidth = Right.IsVisible ? 210 : 0;
        cols[1].Width = new GridLength(Left.IsVisible ? 8 : 0);
        cols[3].Width = new GridLength(Right.IsVisible ? 8 : 0);
        var space = Layout.Bounds.Width - cols[2].MinWidth - cols[1].Width.Value - cols[3].Width.Value;
        var left = Left.IsVisible ? Math.Max(cols[0].MinWidth, Math.Min(_leftWidth, space - cols[4].MinWidth)) : 0;
        var right = Right.IsVisible ? Math.Max(cols[4].MinWidth, Math.Min(_rightWidth, space - left)) : 0;
        cols[0].Width = new GridLength(left);
        cols[4].Width = new GridLength(right);
    }

    private void SaveWidths()
    {
        Layout.UpdateLayout();
        if (Left.IsVisible) _leftWidth = Layout.ColumnDefinitions[0].ActualWidth;
        if (Right.IsVisible) _rightWidth = Layout.ColumnDefinitions[4].ActualWidth;
        SettingsStore.Set("aiimage.widths", new[] { _leftWidth, _rightWidth });
    }
    private void ToggleLeft(object? sender, RoutedEventArgs e)
    {
        Left.IsVisible = LeftSplit.IsVisible = !Left.IsVisible;
        FitColumns();
    }
    private void ToggleRight(object? sender, RoutedEventArgs e)
    {
        Right.IsVisible = RightSplit.IsVisible = !Right.IsVisible;
        FitColumns();
    }
    private async void ShowLog(object? sender, RoutedEventArgs e) => await new CallLogWindow().ShowDialog(Owner);
    private async void ShowTemplates(object? sender, RoutedEventArgs e) => await new PromptTemplateWindow(VM).ShowDialog(Owner);
    private async Task ApplyTemplate(PromptTemplate template)
    {
        var expanded = await PromptTemplateWindow.ExpandText(template.Text, Owner);
        if (expanded != null) VM.Prompt = expanded;
    }
    private async void ShowQueue(object? sender, RoutedEventArgs e) => await new QueueWindow { DataContext = VM }.ShowDialog(Owner);
    private async void Generate(object? sender, RoutedEventArgs e)
    {
        try
        {
            var request = VM.Capture();
            if (VM.Compare)
            {
                if (string.IsNullOrWhiteSpace(VM.SecondModel) || VM.SecondModel == VM.Model)
                    throw new InvalidOperationException("请选择与当前模型不同的第二个模型。");
                if (!await SiteWindow.Confirm(Owner, $"双模型对比会发送两次真实绘图请求，可能产生两次费用。\n\n模型 1：{VM.Model}\n模型 2：{VM.SecondModel}\n提示词：{request.Prompt}", "确认两次生成")) return;
                VM.Submit(request, VM.SecondModel);
            }
            else VM.Submit(request);
            VM.Prompt = "";
            VM.Status = VM.Compare
                ? "已加入绘图队列：双模型对比共 2 个任务。提示词输入已清空，可继续准备下一条任务。"
                : $"已加入绘图队列：模型 {request.Options.Model}。提示词输入已清空，可继续准备下一条任务。";
            VM.Persist();
        }
        catch (Exception ex) { VM.Status = ImageApi.Explain(ex); }
    }
    private static Work[] SelectedWorks(ListBox list) => list.SelectedItems?.OfType<Work>().ToArray() ?? [];

    private async void HistorySelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is not ListBox list) return;
        var selected = SelectedWorks(list);
        if (selected.LastOrDefault() is { } work && VM.Current?.Id != work.Id) await VM.Show(work);
    }
    private void SelectAllHistory(object? sender, RoutedEventArgs e) => HistoryList.SelectAll();
    private void BatchFavorite(object? sender, RoutedEventArgs e)
    {
        var selected = SelectedWorks(HistoryList);
        if (selected.Length == 0 && VM.Current is { } current) selected = [current];
        if (selected.Length == 0) { VM.Status = "请先选择历史作品。"; return; }
        VM.ToggleFavorite(selected);
    }
    private async void CompareSelected(object? sender, RoutedEventArgs e)
    {
        var selected = SelectedWorks(HistoryList);
        Work? first = selected.FirstOrDefault();
        Work? second = selected.Skip(1).FirstOrDefault();
        if (first != null && second == null) second = VM.Partner(first);
        if (first == null && VM.Current is { } current) { first = current; second = VM.Partner(current); }
        if (first == null || second == null || first.Id == second.Id)
        {
            VM.Status = "请选择一条双模型作品，或同时选择两张作品进行对比。";
            return;
        }
        await new CompareWindow(first, second).ShowDialog(Owner);
    }
    private async void Settings(object? sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new SiteWindow(VM);
            await dialog.ShowDialog(Owner);
            VM.Reload(dialog.Active);
            VM.Persist();
        }
        catch (Exception ex) { VM.Status = ImageApi.Explain(ex); }
    }
    private void OpenFolder(object? sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(VM.Folder);
            Process.Start(new ProcessStartInfo(VM.Folder) { UseShellExecute = true });
        }
        catch (Exception ex) { VM.Status = ImageApi.Explain(ex); }
    }
    private async void ChooseFolder(object? sender, RoutedEventArgs e)
    {
        try
        {
            var folders = await Owner.StorageProvider.OpenFolderPickerAsync(new() { Title = "选择原图保存目录" });
            if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path) { VM.Folder = path; VM.Persist(); }
        }
        catch (Exception ex) { VM.Status = ImageApi.Explain(ex); }
    }
    private void SaveTemplate(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(VM.Prompt)) { VM.Status = "请先输入提示词。"; return; }
        try
        {
            var name = VM.Prompt.Trim().Split('\n')[0].Trim();
            name = name[..Math.Min(name.Length, 16)];
            string key = name;
            for (int i = 2; VM.Templates.Any(t => t.Name == key); i++) key = $"{name} ({i})";
            VM.UpsertTemplate(PromptTemplateStore.New(key, "未分类", VM.Prompt));
            Templates.ItemsSource = VM.VisibleTemplates.Select(t => t.DisplayName).ToArray();
            VM.Status = "已保存本地模板：" + key;
        }
        catch (Exception ex) { VM.Status = ImageApi.Explain(ex); }
    }

    private async void AddRefs(object? sender, RoutedEventArgs e)
    {
        try { await AddFiles(await Owner.StorageProvider.OpenFilePickerAsync(new() { Title = "选择参考图", AllowMultiple = true, FileTypeFilter = [FilePickerFileTypes.ImageAll] })); }
        catch (Exception ex) { VM.Status = ImageApi.Explain(ex); }
    }
    private async Task AddFiles(IEnumerable<IStorageFile> files)
    {
        try
        {
            foreach (var file in files)
                if (file.TryGetLocalPath() is { } path) await AddPath(path);
        }
        catch (Exception ex) { VM.Status = ImageApi.Explain(ex); }
    }
    private async Task AddPath(string path)
    {
        if (new FileInfo(path).Length > 20 * 1024 * 1024) throw new InvalidOperationException("参考图最大 20 MB。");
        AddRef(await File.ReadAllBytesAsync(path));
    }
    private async void UseRef(object? sender, RoutedEventArgs e)
    {
        try { if (VM.Current is { } work) await AddPath(work.File); }
        catch (Exception ex) { VM.Status = ImageApi.Explain(ex); }
    }
    private async void Paste(object? sender, RoutedEventArgs e) => await PasteImage();
    private async Task PasteImage()
    {
        try
        {
            using var bitmap = await Owner.Clipboard!.TryGetBitmapAsync();
            if (bitmap == null) { VM.Status = "剪贴板中没有图片。"; return; }
            using var stream = new MemoryStream();
            bitmap.Save(stream, PngBitmapEncoderOptions.Default);
            AddRef(stream.ToArray());
        }
        catch (Exception ex) { VM.Status = ImageApi.Explain(ex); }
    }
    private void AddRef(byte[] bytes)
    {
        if (VM.Busy) return;
        if (VM.References.Count >= 4 || bytes.Length > 20 * 1024 * 1024) throw new InvalidOperationException("最多 4 张参考图，每张不超过 20 MB。");
        ImageApi.Extension(bytes);
        using var stream = new MemoryStream(bytes);
        var bmp = Bitmap.DecodeToWidth(stream, 96);
        var button = new Button { Content = new Image { Source = bmp, Width = 40, Height = 40 }, Padding = new Thickness(3) };
        AutomationProperties.SetAutomationId(button, "btn-ai-removeref");
        AutomationProperties.SetName(button, "移除参考图");
        ToolTip.SetTip(button, "点击移除参考图");
        button.Click += (_, _) => { VM.References.Remove(bytes); Refs.Children.Remove(button); bmp.Dispose(); };
        Refs.Children.Add(button);
        VM.References.Add(bytes);
    }
    private void ClearRefs(object? sender, RoutedEventArgs e)
    {
        foreach (var button in Refs.Children.OfType<Button>())
            if (button.Content is Image { Source: Bitmap bitmap }) bitmap.Dispose();
        Refs.Children.Clear();
        VM.References.Clear();
    }

    private void Zoom(double scale, bool reset = true)
    {
        if (reset) _offset = default;
        _scale = Math.Clamp(scale, .1, 32);
        Picture.RenderTransform = new MatrixTransform(Matrix.CreateScale(_scale, _scale) * Matrix.CreateTranslation(_offset));
    }
    private void Fit(object? sender, RoutedEventArgs e) => Zoom(1);
    private void Actual(object? sender, RoutedEventArgs e)
    {
        if (VM.Preview is { } bitmap) Zoom(Math.Max(bitmap.PixelSize.Width / CanvasArea.Bounds.Width, bitmap.PixelSize.Height / CanvasArea.Bounds.Height) / Owner.RenderScaling);
    }
    private async void Enlarge(object? sender, TappedEventArgs e)
    {
        if (VM.Preview is not { } bitmap || VM.Busy) return;
        var window = new Window { Width = 980, Height = 720, Title = "查看作品", WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new Image { Source = bitmap, Stretch = Stretch.Uniform } };
        await window.ShowDialog(Owner);
    }
    private async void CopyImage(object? sender, RoutedEventArgs e)
    {
        try { if (VM.Preview is { } bitmap) { await Owner.Clipboard!.SetBitmapAsync(bitmap); VM.Status = "已复制图片。"; } }
        catch (Exception ex) { VM.Status = ImageApi.Explain(ex); }
    }

    private void ImageRightClick(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(sender as Visual ?? this).Properties.PointerUpdateKind != PointerUpdateKind.RightButtonPressed) return;
        var work = sender == Picture ? VM.Current : (sender as Control)?.DataContext as Work;
        if (work == null) return;
        e.Handled = true;
        CreateImageMenu(work).Open((Control)sender!);
    }

    private ContextMenu CreateImageMenu(Work work)
    {
        var menu = new ContextMenu();
        void Add(string id, string label, Func<Task> action, bool enabled = true)
        {
            var item = new MenuItem { Header = label, IsEnabled = enabled };
            AutomationProperties.SetAutomationId(item, "menu-ai-" + id);
            AutomationProperties.SetName(item, label);
            item.Click += async (_, _) =>
            {
                try { await action(); }
                catch (Exception ex) { VM.Status = ImageApi.Explain(ex); }
            };
            menu.Items.Add(item);
        }
        async Task Copy(string text, string message)
        {
            await Owner.Clipboard!.SetTextAsync(text);
            VM.Status = message;
        }
        var recorded = !string.IsNullOrWhiteSpace(work.Prompt);
        Add("viewprompt", "查看完整提示词", () => ShowPrompt(work.Prompt), recorded);
        Add("copyprompt", "复制提示词", () => Copy(work.Prompt, "已复制提示词。"), recorded);
        Add("reuseprompt", "复用提示词", () =>
        {
            VM.Prompt = work.Prompt;
            VM.Status = "已复用提示词，生成参数保持不变。";
            return Task.CompletedTask;
        }, recorded);
        menu.Items.Add(new Separator());
        Add("openimage", "打开图片", () => { OpenImage(work.File); return Task.CompletedTask; });
        Add("locateimage", "打开图片位置", () => { OpenImageLocation(work.File); return Task.CompletedTask; });
        Add("copypath", "复制图片路径", () => Copy(work.File, "已复制图片路径。"));
        return menu;
    }

    private Task ShowPrompt(string prompt)
    {
        var text = new TextBox { Text = prompt, IsReadOnly = true, AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12) };
        AutomationProperties.SetAutomationId(text, "input-ai-fullprompt");
        AutomationProperties.SetName(text, "完整提示词");
        return new Window { Title = "完整提示词", Width = 560, Height = 360,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = text }.ShowDialog(Owner);
    }

    private static void OpenImage(string path)
    {
        if (File.Exists(path)) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private static void OpenImageLocation(string path)
    {
        if (File.Exists(path)) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
    }

    private async void SaveAs(object? sender, RoutedEventArgs e)
    {
        if (VM.Current is not { } work) return;
        try
        {
            var target = await Owner.StorageProvider.SaveFilePickerAsync(new() { SuggestedFileName = Path.GetFileName(work.File), Title = "图片另存为" });
            if (target?.TryGetLocalPath() is { } path) File.Copy(work.File, path, true);
        }
        catch (Exception ex) { VM.Status = ImageApi.Explain(ex); }
    }
    private async void Selected(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is ListBox { SelectedItem: Work work } && VM.Current != work) await VM.Show(work);
    }
    private async void Delete(object? sender, RoutedEventArgs e) => await Remove(false);
    private async void DeleteFile(object? sender, RoutedEventArgs e) => await Remove(true);
    private async Task Remove(bool file)
    {
        var selected = SelectedWorks(HistoryList);
        if (selected.Length == 0 && VM.Current is { } current) selected = [current];
        if (selected.Length == 0) { VM.Status = "请先选择历史作品。"; return; }
        try
        {
            var description = selected.Length == 1 ? "这条记录" : $"选中的 {selected.Length} 条记录";
            if (await SiteWindow.Confirm(Owner, file ? $"永久删除{description}和原图？\n{(selected.Length == 1 ? selected[0].File : "将删除所选作品文件")}" : $"删除{description}？原图将保留。", "删除"))
                VM.Remove(selected, file);
        }
        catch (Exception ex) { VM.Status = ImageApi.Explain(ex); }
    }
    private static void ReleaseThumb(object? sender, RoutedEventArgs e)
    {
        if (sender is Image { Source: Bitmap b } image) { image.Source = null; b.Dispose(); }
    }
    private async void LoadThumb(object? sender, RoutedEventArgs e)
    {
        if (sender is not Image { DataContext: Work work } image) return;
        try
        {
            var bitmap = await Task.Run(() =>
            {
                string path = ImageStore.Thumb(work.Id);
                if (File.Exists(path)) return new Bitmap(path);
                using var stream = File.OpenRead(work.File);
                var thumb = Bitmap.DecodeToWidth(stream, 180);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                thumb.Save(path, PngBitmapEncoderOptions.Default);
                return thumb;
            });
            if (ReferenceEquals(image.DataContext, work) && image.IsLoaded) { ReleaseThumb(image, e); image.Source = bitmap; }
            else bitmap.Dispose();
        }
        catch { /* 原图被移动时保留历史文字。 */ }
    }
}
