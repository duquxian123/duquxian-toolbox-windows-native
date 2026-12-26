using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using DuquxianToolbox.Core;
using Microsoft.Win32;

namespace DuquxianToolbox.Plugin.Organizer;

/// <summary>
/// 「媒体整理」页面。功能与验证逻辑全部委托给 <see cref="OrganizerController"/> / <see cref="OrganizerCore"/>，
/// 界面按三步流程组织：选择文件夹 → 检查整理预览 → 执行并查看结果。
/// </summary>
public partial class OrganizerView : UserControl
{
    private enum ViewPhase
    {
        Idle,
        Scanning,
        Preview,
        Executing,
        Done,
    }

    private readonly IToolContext _context;
    private readonly OrganizerController _controller;
    private readonly ObservableCollection<OrganizerPlanRow> _visibleRows = new();

    private List<OrganizerPlanRow> _allRows = new();
    private OrganizerPlan? _plan;
    private string? _previewId;
    private ViewPhase _phase = ViewPhase.Idle;
    private CancellationTokenSource? _scanCts;
    private string _sourceDir = "";
    private string _outputDir = "";
    private string _filter = "all";
    private string _inlineError = "";
    private int _statsGeneration;
    private bool _ready;
    private bool _suppressFilter;

    public OrganizerView(IToolContext context)
    {
        _context = context;
        _controller = new OrganizerController(context);
        InitializeComponent();
        PlanList.ItemsSource = _visibleRows;

        OrganizerState state = _controller.GetState();
        _sourceDir = state.LastSourceDir ?? "";
        _outputDir = state.LastOutputDir ?? "";

        _ready = true;
        UpdateFolderCards();
        UpdatePhase();
        _ = RefreshFolderStatsAsync();
    }

    // ------------------------------------------------------------------ 状态刷新

    private void UpdatePhase()
    {
        ViewPhase phase = _phase;
        bool idle = phase == ViewPhase.Idle;
        bool scanning = phase == ViewPhase.Scanning;
        bool preview = phase is ViewPhase.Preview or ViewPhase.Executing;
        bool executing = phase == ViewPhase.Executing;
        bool done = phase == ViewPhase.Done;
        bool busy = scanning || executing;

        IdleCard.Visibility = idle ? Visibility.Visible : Visibility.Collapsed;
        IdleHintContent.Visibility = idle && _inlineError.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        IdleErrorContent.Visibility = idle && _inlineError.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        IdleErrorText.Text = _inlineError;

        ScanCard.Visibility = scanning ? Visibility.Visible : Visibility.Collapsed;
        PreviewCard.Visibility = preview ? Visibility.Visible : Visibility.Collapsed;
        Step2Section.Visibility = done ? Visibility.Collapsed : Visibility.Visible;
        Step3Section.Visibility = done ? Visibility.Visible : Visibility.Collapsed;

        bool hasDirs = _sourceDir.Length > 0 && _outputDir.Length > 0;
        ScanButton.IsEnabled = hasDirs && !busy;
        ScanButtonText.Text = scanning ? "正在扫描…" : executing ? "正在整理…" : "生成预览";

        SourceCard.IsEnabled = !busy;
        OutputCard.IsEnabled = !busy;
        SourceChooseButton.IsEnabled = !busy;
        OutputChooseButton.IsEnabled = !busy;

        CancelScanButton.Visibility = scanning ? Visibility.Visible : Visibility.Collapsed;
        CancelScanButton.IsEnabled = scanning;

        ConfirmButton.IsEnabled = !busy;
        CancelPreviewButton.IsEnabled = !busy;
        ExecProgressPanel.Visibility = executing ? Visibility.Visible : Visibility.Collapsed;

        if (done)
        {
            OpenOutputButton.IsEnabled = Directory.Exists(_outputDir);
        }
    }

    private void UpdateFolderCards()
    {
        SetFolderText(SourcePathText, _sourceDir);
        SetFolderText(OutputPathText, _outputDir);
        SourceChooseButton.Content = _sourceDir.Length > 0 ? "更换" : "选择";
        OutputChooseButton.Content = _outputDir.Length > 0 ? "更换" : "选择";
    }

    private static void SetFolderText(TextBlock block, string path)
    {
        bool hasPath = path.Length > 0;
        block.Text = hasPath ? path : "未选择";
        block.ToolTip = hasPath ? path : null;
        block.SetResourceReference(TextBlock.ForegroundProperty, hasPath ? "TextPrimaryBrush" : "TextTertiaryBrush");
    }

    private async Task RefreshFolderStatsAsync()
    {
        int generation = ++_statsGeneration;
        string source = _sourceDir;
        string output = _outputDir;
        (string sourceText, string outputText) = await Task.Run(() => (ComputeSourceStats(source), ComputeOutputStats(output)));
        if (generation != _statsGeneration)
        {
            return;
        }

        SourceStatsText.Text = sourceText;
        OutputStatsText.Text = outputText;
        SourceStatsText.ToolTip = sourceText.Length > 30 ? sourceText : null;
        OutputStatsText.ToolTip = outputText.Length > 30 ? outputText : null;
    }

    private static string ComputeSourceStats(string dir)
    {
        if (dir.Length == 0)
        {
            return "点击或拖入";
        }

        try
        {
            if (File.Exists(dir) && !Directory.Exists(dir))
            {
                return "不是文件夹";
            }

            if (!Directory.Exists(dir))
            {
                return "文件夹不存在";
            }

            int photos = 0;
            int videos = 0;
            int others = 0;
            foreach (FileSystemInfo entry in new DirectoryInfo(dir).EnumerateFileSystemInfos())
            {
                if (entry.Name.StartsWith('.'))
                {
                    continue;
                }

                if (entry is not FileInfo || entry.LinkTarget is not null)
                {
                    continue;
                }

                if (OrganizerCore.IsImageFile(entry.Name))
                {
                    photos += 1;
                }
                else if (OrganizerCore.IsVideoFile(entry.Name))
                {
                    videos += 1;
                }
                else
                {
                    others += 1;
                }
            }

            if (photos + videos == 0)
            {
                return others > 0 ? $"没有照片或视频（其他 {others} 个）" : "文件夹为空";
            }

            string text = $"{photos} 张照片 · {videos} 段视频";
            if (others > 0)
            {
                text += $" · 其他 {others} 个不移动";
            }

            return text;
        }
        catch (Exception)
        {
            return "无法读取";
        }
    }

    private static string ComputeOutputStats(string dir)
    {
        if (dir.Length == 0)
        {
            return "按年份建子目录，如 2024";
        }

        try
        {
            if (File.Exists(dir) && !Directory.Exists(dir))
            {
                return "不是文件夹";
            }

            if (!Directory.Exists(dir))
            {
                return "不存在，整理时自动创建";
            }

            int years = 0;
            int entries = 0;
            var yearNames = new List<string>();
            foreach (FileSystemInfo entry in new DirectoryInfo(dir).EnumerateFileSystemInfos())
            {
                entries += 1;
                if (entry is DirectoryInfo && entry.Name.Length == 4 && entry.Name.All(char.IsAsciiDigit))
                {
                    years += 1;
                    if (yearNames.Count < 6)
                    {
                        yearNames.Add(entry.Name);
                    }
                }
            }

            if (years > 0)
            {
                yearNames.Sort(StringComparer.Ordinal);
                string list = string.Join("、", yearNames);
                if (years > yearNames.Count)
                {
                    list += " 等";
                }

                return $"已有 {years} 个年份：{list}";
            }

            return entries == 0 ? "文件夹为空" : $"已有 {entries} 项，整理时新建年份文件夹";
        }
        catch (Exception)
        {
            return "无法读取";
        }
    }

    // ------------------------------------------------------------------ 列表滚动

    /// <summary>
    /// 预览列表自己带滚动条又嵌在页面滚动里：内层还能滚时交给列表，
    /// 滚到边界（或列表本身没溢出）时把滚轮事件转给外层页面，避免页面被"卡住"。
    /// </summary>
    private void PlanList_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        ScrollViewer? inner = FindDescendantScrollViewer(PlanList);
        bool innerCanScroll = inner is not null && inner.ScrollableHeight > 0.5 &&
            ((e.Delta < 0 && inner.VerticalOffset < inner.ScrollableHeight - 0.5) ||
             (e.Delta > 0 && inner.VerticalOffset > 0.5));
        if (innerCanScroll)
        {
            return;
        }

        e.Handled = true;
        var forwarded = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
        {
            RoutedEvent = MouseWheelEvent,
            Source = MainScroll,
        };
        MainScroll.RaiseEvent(forwarded);
    }

    private static ScrollViewer? FindDescendantScrollViewer(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is ScrollViewer viewer)
            {
                return viewer;
            }

            ScrollViewer? nested = FindDescendantScrollViewer(child);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    // ------------------------------------------------------------------ 选择文件夹

    private async void ChooseFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string kind })
        {
            await ChooseFolderAsync(kind);
        }
    }

    private async Task ChooseFolderAsync(string kind)
    {
        if (_phase is ViewPhase.Scanning or ViewPhase.Executing)
        {
            return;
        }

        var dialog = new OpenFolderDialog
        {
            Title = kind == "source" ? "选择待整理的文件夹" : "选择输出文件夹",
            Multiselect = false,
        };
        string current = kind == "source" ? _sourceDir : _outputDir;
        if (current.Length > 0 && Directory.Exists(current))
        {
            dialog.InitialDirectory = current;
        }

        bool? accepted;
        try
        {
            Window? owner = Window.GetWindow(this);
            accepted = owner is not null ? dialog.ShowDialog(owner) : dialog.ShowDialog();
        }
        catch (Exception ex)
        {
            _context.Log.Error("选择文件夹失败", ex, new { kind, path = current });
            ShowError(ex);
            UpdatePhase();
            return;
        }

        if (accepted != true)
        {
            _context.Log.Info("取消选择文件夹", new { kind });
            return;
        }

        await ApplyChosenDirectoryAsync(kind, dialog.FolderName);
    }

    private async Task ApplyChosenDirectoryAsync(string kind, string chosenPath)
    {
        string? normalized;
        try
        {
            normalized = _controller.RegisterChosenDirectory(kind, chosenPath);
        }
        catch (Exception ex)
        {
            _context.Log.Error("登记所选文件夹失败", ex, new { kind, path = chosenPath });
            ShowError(ex);
            UpdatePhase();
            return;
        }

        if (normalized is null)
        {
            return;
        }

        if (kind == "source")
        {
            _sourceDir = normalized;
        }
        else
        {
            _outputDir = normalized;
        }

        CancelPendingPreview();
        _plan = null;
        _allRows = new List<OrganizerPlanRow>();
        _visibleRows.Clear();
        _inlineError = "";
        _phase = ViewPhase.Idle;
        UpdateFolderCards();
        UpdatePhase();
        await RefreshFolderStatsAsync();
    }

    private async void FolderCard_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string kind } card)
        {
            return;
        }

        if (e.OriginalSource is DependencyObject source && IsInsideButton(source, card))
        {
            return;
        }

        await ChooseFolderAsync(kind);
    }

    private void FolderCard_DragOver(object sender, DragEventArgs e)
    {
        bool busy = _phase is ViewPhase.Scanning or ViewPhase.Executing;
        e.Effects = !busy && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Link : DragDropEffects.None;
        e.Handled = true;
    }

    private async void FolderCard_Drop(object sender, DragEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string kind })
        {
            return;
        }

        if (_phase is ViewPhase.Scanning or ViewPhase.Executing)
        {
            return;
        }

        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0)
        {
            return;
        }

        string? directory = paths.FirstOrDefault(Directory.Exists);
        if (directory is null)
        {
            _context.Notify("请拖入一个文件夹", NotificationLevel.Warning);
            return;
        }

        await ApplyChosenDirectoryAsync(kind, directory);

        if (_sourceDir.Length == 0 || _outputDir.Length == 0)
        {
            return;
        }

        // 两个文件夹都选好后，直接生成预览，省去一次点击
        await ScanAsync();
    }

    private static bool IsInsideButton(DependencyObject source, DependencyObject stopAt)
    {
        for (DependencyObject? current = source; current is not null && !ReferenceEquals(current, stopAt);)
        {
            if (current is ButtonBase)
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current);
        }

        return false;
    }

    // ------------------------------------------------------------------ 扫描与预览

    private async void Scan_Click(object sender, RoutedEventArgs e) => await ScanAsync();

    private async void Rescan_Click(object sender, RoutedEventArgs e) => await ScanAsync();

    private async Task ScanAsync()
    {
        if (_phase is ViewPhase.Scanning or ViewPhase.Executing)
        {
            return;
        }

        if (_sourceDir.Length == 0 || _outputDir.Length == 0)
        {
            return;
        }

        CancelPendingPreview();
        _plan = null;
        _allRows = new List<OrganizerPlanRow>();
        _visibleRows.Clear();
        _inlineError = "";
        _phase = ViewPhase.Scanning;
        ScanProgress.IsIndeterminate = true;
        ScanProgress.Value = 0;
        ScanDetail.Text = "正在检查…";
        UpdatePhase();

        var cts = new CancellationTokenSource();
        _scanCts = cts;
        var progress = new Progress<OrganizerProgress>(OnScanProgress);
        string source = _sourceDir;
        string output = _outputDir;
        try
        {
            OrganizerPlan plan = await Task.Run(() => _controller.Scan(source, output, progress, cts.Token));
            if (cts.IsCancellationRequested)
            {
                _context.Log.Info("扫描已取消", new { sourceDir = source, outputDir = output });
                _phase = ViewPhase.Idle;
                UpdatePhase();
                return;
            }

            _previewId = plan.PreviewId;
            _plan = plan;
            BuildRows(plan);
            ResetFilterAndSearch();
            UpdateSummary(plan);
            _phase = ViewPhase.Preview;
            if (plan.Items.Count == 0)
            {
                _context.Notify("没有可整理的照片或视频", NotificationLevel.Error);
            }

            UpdatePhase();
        }
        catch (OperationCanceledException)
        {
            _context.Log.Info("扫描已取消", new { sourceDir = source, outputDir = output });
            _phase = ViewPhase.Idle;
            _context.Notify("已取消扫描", NotificationLevel.Info);
            UpdatePhase();
        }
        catch (Exception ex)
        {
            if (ex is OrganizerException)
            {
                _context.Log.Warn("扫描整理预览失败", new { sourceDir = source, outputDir = output }, ex);
            }
            else
            {
                _context.Log.Error("扫描整理预览失败", ex, new { sourceDir = source, outputDir = output });
            }

            _phase = ViewPhase.Idle;
            ShowError(ex);
            UpdatePhase();
        }
        finally
        {
            if (ReferenceEquals(_scanCts, cts))
            {
                _scanCts = null;
            }

            cts.Dispose();
        }
    }

    private void OnScanProgress(OrganizerProgress progress)
    {
        if (_phase != ViewPhase.Scanning)
        {
            return;
        }

        if (progress.Total <= 0)
        {
            ScanProgress.IsIndeterminate = true;
            ScanDetail.Text = "正在检查…";
            return;
        }

        ScanProgress.IsIndeterminate = false;
        ScanProgress.Maximum = progress.Total;
        ScanProgress.Value = progress.Completed;
        ScanDetail.Text = progress.Completed >= progress.Total
            ? $"已读取 {progress.Total} 个，正在生成预览…"
            : $"正在读取 {progress.Completed + 1} / {progress.Total}：{progress.CurrentFile}";
    }

    private void CancelScan_Click(object sender, RoutedEventArgs e)
    {
        _scanCts?.Cancel();
        CancelScanButton.IsEnabled = false;
        ScanDetail.Text = "正在取消…";
    }

    private void BuildRows(OrganizerPlan plan)
    {
        bool outputIsFile = File.Exists(plan.OutputDir) && !Directory.Exists(plan.OutputDir);
        var blockedYears = new Dictionary<string, string?>(StringComparer.Ordinal);
        var rows = new List<OrganizerPlanRow>(plan.Items.Count);
        foreach (OrganizerPlanItem item in plan.Items)
        {
            string? blockReason = null;
            if (outputIsFile)
            {
                blockReason = "输出路径被同名文件占用";
            }
            else
            {
                if (!blockedYears.TryGetValue(item.Year, out string? cached))
                {
                    string yearPath = Path.Combine(plan.OutputDir, item.Year);
                    cached = File.Exists(yearPath) && !Directory.Exists(yearPath)
                        ? $"年份文件夹「{item.Year}」被文件占用"
                        : null;
                    blockedYears[item.Year] = cached;
                }

                blockReason = cached;
            }

            rows.Add(OrganizerPlanRow.Create(item, blockReason));
        }

        _allRows = rows;
    }

    private void UpdateSummary(OrganizerPlan plan)
    {
        int photos = _allRows.Count(row => row.IsPhoto);
        int videos = _allRows.Count - photos;
        int ready = _allRows.Count(row => row.Status == OrganizerItemStatus.Ready);
        int attention = _allRows.Count(row => row.Status is OrganizerItemStatus.Renamed or OrganizerItemStatus.Estimated);
        int blocked = _allRows.Count(row => row.Status == OrganizerItemStatus.Blocked);
        int estimated = _allRows.Count(row => row.Status == OrganizerItemStatus.Estimated);

        List<string> years = plan.Items.Select(item => item.Year).Distinct(StringComparer.Ordinal).OrderBy(y => y, StringComparer.Ordinal).ToList();
        string yearsText;
        if (years.Count == 0)
        {
            yearsText = "无";
        }
        else if (years.Count <= 6)
        {
            yearsText = string.Join("、", years);
        }
        else
        {
            yearsText = string.Join("、", years.Take(6)) + $" 等 {years.Count} 个年份";
        }

        TotalCountText.Text = plan.Items.Count.ToString();
        OverviewDetailText.Text =
            $"照片 {photos} · 视频 {videos} · 年份 {yearsText}" +
            (estimated > 0 ? $" · 无拍摄时间 {estimated}" : "");

        ChipReadyValue.Text = ready.ToString();
        ChipReadyValue.SetResourceReference(TextBlock.ForegroundProperty, ready > 0 ? "SuccessTextBrush" : "TextTertiaryBrush");
        ChipAttentionValue.Text = attention.ToString();
        ChipAttentionValue.SetResourceReference(TextBlock.ForegroundProperty, attention > 0 ? "WarningTextBrush" : "TextTertiaryBrush");
        ChipBlockedValue.Text = blocked.ToString();
        ChipBlockedValue.SetResourceReference(TextBlock.ForegroundProperty, blocked > 0 ? "ErrorTextBrush" : "TextTertiaryBrush");
        ChipSkippedValue.Text = plan.SkippedNonMedia.ToString();
        ChipSkippedValue.SetResourceReference(TextBlock.ForegroundProperty, plan.SkippedNonMedia > 0 ? "TextPrimaryBrush" : "TextTertiaryBrush");

        bool hasItems = plan.Items.Count > 0;
        TableSection.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
        ConfirmBar.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
        EmptyState.Visibility = hasItems ? Visibility.Collapsed : Visibility.Visible;

        ConfirmText.Text = blocked > 0
            ? $"移动 {plan.Items.Count} 个文件到输出文件夹，不可撤销；{blocked} 个异常会失败并留在原处。"
            : $"移动 {plan.Items.Count} 个文件到输出文件夹，不可撤销。";
        if (_phase != ViewPhase.Executing)
        {
            ConfirmButtonText.Text = $"移动 {plan.Items.Count} 个文件";
        }

        UpdateFilterCounts();
    }

    private void UpdateFilterCounts()
    {
        FilterAll.Content = $"全部 {_allRows.Count}";
        FilterReady.Content = $"可整理 {_allRows.Count(row => row.Status == OrganizerItemStatus.Ready)}";
        FilterRenamed.Content = $"自动编号 {_allRows.Count(row => row.Status == OrganizerItemStatus.Renamed)}";
        FilterEstimated.Content = $"按文件时间 {_allRows.Count(row => row.Status == OrganizerItemStatus.Estimated)}";
        FilterBlocked.Content = $"异常 {_allRows.Count(row => row.Status == OrganizerItemStatus.Blocked)}";
    }

    // ------------------------------------------------------------------ 筛选与搜索

    private void Filter_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready || _suppressFilter)
        {
            return;
        }

        if (sender is FrameworkElement { Tag: string tag })
        {
            _filter = tag;
            RefreshVisibleRows();
        }
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_ready)
        {
            return;
        }

        SearchPlaceholder.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshVisibleRows();
    }

    private void ClearFilter_Click(object sender, RoutedEventArgs e)
    {
        ResetFilterAndSearch();
        RefreshVisibleRows();
    }

    private void ResetFilterAndSearch()
    {
        _filter = "all";
        _suppressFilter = true;
        FilterAll.IsChecked = true;
        _suppressFilter = false;
        SearchBox.Text = "";
        SearchPlaceholder.Visibility = Visibility.Visible;
        RefreshVisibleRows();
    }

    private void RefreshVisibleRows()
    {
        string query = SearchBox.Text.Trim();
        var rows = new List<OrganizerPlanRow>();
        foreach (OrganizerPlanRow row in _allRows)
        {
            if (_filter != "all" && !string.Equals(row.StatusKey, _filter, StringComparison.Ordinal))
            {
                continue;
            }

            if (query.Length > 0 && !MatchesQuery(row, query))
            {
                continue;
            }

            rows.Add(row);
        }

        _visibleRows.Clear();
        foreach (OrganizerPlanRow row in rows)
        {
            _visibleRows.Add(row);
        }

        if (_visibleRows.Count > 0)
        {
            PlanList.ScrollIntoView(_visibleRows[0]);
        }

        NoMatchPanel.Visibility = _allRows.Count > 0 && _visibleRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static bool MatchesQuery(OrganizerPlanRow row, string query) =>
        row.FileName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        row.SourcePath.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        row.TargetText.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        row.TargetPath.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        row.TakenAtText.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        row.Year.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        row.StatusText.Contains(query, StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ 执行

    private async void Confirm_Click(object sender, RoutedEventArgs e) => await ExecuteAsync();

    private async Task ExecuteAsync()
    {
        string? previewId = _previewId;
        if (previewId is null || _phase != ViewPhase.Preview)
        {
            _phase = ViewPhase.Idle;
            UpdatePhase();
            return;
        }

        int total = _plan?.Items.Count ?? 0;
        _phase = ViewPhase.Executing;
        ExecProgress.Maximum = Math.Max(total, 1);
        ExecProgress.Value = 0;
        ExecProgressText.Text = "正在准备…";
        ConfirmButtonText.Text = total > 0 ? $"正在整理… 0/{total}" : "正在整理…";
        UpdatePhase();

        var progress = new Progress<OrganizerProgress>(OnExecuteProgress);
        string source = _sourceDir;
        string output = _outputDir;
        bool executed = false;
        try
        {
            OrganizerExecuteResult result = await Task.Run(() => _controller.Execute(previewId, source, output, progress));
            executed = true;
            _previewId = null;
            _plan = null;
            _allRows = new List<OrganizerPlanRow>();
            _visibleRows.Clear();
            _inlineError = "";
            ShowResult(result);
            _phase = ViewPhase.Done;
            if (result.Failed.Count == 0)
            {
                _context.Notify($"已整理 {result.Moved} 个文件", NotificationLevel.Success);
            }
            else
            {
                _context.Notify($"已移动 {result.Moved} 个，失败 {result.Failed.Count} 个", NotificationLevel.Error);
            }

            UpdatePhase();
            _ = RefreshFolderStatsAsync();
        }
        catch (Exception ex)
        {
            if (executed)
            {
                _context.Log.Error("整理结果展示失败", ex, new { sourceDir = source, outputDir = output });
            }
            else
            {
                _context.Log.Error("执行整理失败", ex, new { sourceDir = source, outputDir = output });
            }

            // 执行失败后凭证也已失效，回到初始状态等待重新扫描
            CancelPendingPreview();
            _plan = null;
            _allRows = new List<OrganizerPlanRow>();
            _visibleRows.Clear();
            _phase = ViewPhase.Idle;
            ShowError(ex);
            UpdatePhase();
        }
    }

    private void OnExecuteProgress(OrganizerProgress progress)
    {
        if (_phase != ViewPhase.Executing)
        {
            return;
        }

        ExecProgress.Maximum = Math.Max(progress.Total, 1);
        ExecProgress.Value = progress.Completed;
        ConfirmButtonText.Text = $"正在整理… {progress.Completed}/{progress.Total}";
        ExecProgressText.Text = progress.Completed >= progress.Total
            ? "正在核对…"
            : $"正在移动 {progress.Completed + 1} / {progress.Total}：{progress.CurrentFile}";
    }

    private void ShowResult(OrganizerExecuteResult result)
    {
        bool hasFailures = result.Failed.Count > 0;
        DoneIcon.Text = hasFailures ? "\uE7BA" : "\uE73E";
        DoneIcon.SetResourceReference(TextBlock.ForegroundProperty, hasFailures ? "WarningTextBrush" : "SuccessTextBrush");
        DoneIconBadge.SetResourceReference(Border.BackgroundProperty, "AccentSubtleBrush");
        DoneTitle.Text = hasFailures ? "整理完成，部分未移动" : "整理完成";

        var parts = new List<string> { $"已移动 {result.Moved} 个" };
        if (hasFailures)
        {
            parts.Add($"失败 {result.Failed.Count} 个（留在原处）");
        }

        if (result.SkippedNonMedia > 0)
        {
            parts.Add($"跳过非媒体 {result.SkippedNonMedia} 个");
        }

        DoneSummary.Text = string.Join(" · ", parts) + "。";
        DoneOutputText.Text = _outputDir;
        DoneOutputText.ToolTip = _outputDir;

        FailuresPanel.Visibility = hasFailures ? Visibility.Visible : Visibility.Collapsed;
        FailuresTitle.Text = $"未移动 {result.Failed.Count} 个";
        FailuresList.ItemsSource = result.Failed;

        DoneHint.Text = hasFailures
            ? "失败文件仍在原处，处理后点击「重新扫描」重试。"
            : result.SkippedNonMedia > 0
                ? "非媒体文件未移动。"
                : "";
        DoneHint.Visibility = DoneHint.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CancelPreview_Click(object sender, RoutedEventArgs e)
    {
        CancelPendingPreview();
        _plan = null;
        _allRows = new List<OrganizerPlanRow>();
        _visibleRows.Clear();
        _inlineError = "";
        _phase = ViewPhase.Idle;
        UpdatePhase();
    }

    private async void ReselectSource_Click(object sender, RoutedEventArgs e) => await ChooseFolderAsync("source");

    private async void OrganizeOther_Click(object sender, RoutedEventArgs e) => await ChooseFolderAsync("source");

    private void OpenOutput_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!Directory.Exists(_outputDir))
            {
                _context.Log.Warn("打开输出文件夹失败：文件夹不存在", new { path = _outputDir });
                _context.Notify("输出文件夹不存在", NotificationLevel.Warning);
                return;
            }

            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_outputDir}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _context.Log.Error("打开输出文件夹失败", ex, new { path = _outputDir });
            _context.Notify(ex.Message, NotificationLevel.Error);
        }
    }

    private void CancelPendingPreview()
    {
        string? previewId = _previewId;
        _previewId = null;
        if (previewId is not null)
        {
            try
            {
                _controller.CancelPreview(previewId);
            }
            catch
            {
                // 取消失败无需打扰用户
            }
        }
    }

    private void ShowError(Exception exception)
    {
        string message = string.IsNullOrEmpty(exception.Message) ? exception.GetType().Name : exception.Message;
        _inlineError = message;
        _context.Notify(message, NotificationLevel.Error);
    }
}
