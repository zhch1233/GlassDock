using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using GlassDock.Models;
using GlassDock.Native;
using GlassDock.Services;

namespace GlassDock.UI.Dialogs;

public enum PickerInitialTab
{
    InstalledApps = 0,
    FrequentItems = 1
}

public sealed class PickableSourceRow : INotifyPropertyChanged
{
    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            }
        }
    }

    public string Name { get; init; } = string.Empty;
    public string TargetPath { get; init; } = string.Empty;
    public string Arguments { get; init; } = string.Empty;
    public string WorkingDirectory { get; init; } = string.Empty;
    public DockItemKind Kind { get; init; } = DockItemKind.Application;
    public string MetaInfo { get; init; } = string.Empty;

    public string KindDisplay => Kind switch
    {
        DockItemKind.Application => "应用",
        DockItemKind.Folder => "文件夹",
        DockItemKind.Tool => "工具",
        _ => "文件"
    };

    public event PropertyChangedEventHandler? PropertyChanged;
}

public partial class QuickSourcePickerDialog : Window
{
    private readonly InstalledAppsScannerService _appsScanner;
    private readonly FrequentItemsService _frequentService;
    private readonly AppSettings _settingsSnapshot;
    private readonly bool _allowMultiSelect;

    private List<PickableSourceRow> _appRows = [];
    private List<PickableSourceRow> _frequentRows = [];
    private bool _appsLoaded;
    private bool _frequentLoaded;

    public List<PickableSourceRow> SelectedItems { get; private set; } = [];

    public QuickSourcePickerDialog(
        InstalledAppsScannerService appsScanner,
        FrequentItemsService frequentService,
        AppSettings settingsSnapshot,
        PickerInitialTab initialTab = PickerInitialTab.InstalledApps,
        bool allowMultiSelect = true)
    {
        _appsScanner = appsScanner;
        _frequentService = frequentService;
        _settingsSnapshot = settingsSnapshot.Clone();
        _allowMultiSelect = allowMultiSelect;

        InitializeComponent();

        if (!allowMultiSelect)
        {
            DialogSubTitle.Text = "双击或勾选一个项目后点击确定，即可自动填充路径与名称。";
            ConfirmButton.Content = "✓ 选用此项";
        }

        TabAppsRadio.IsChecked = initialTab == PickerInitialTab.InstalledApps;
        TabFrequentRadio.IsChecked = initialTab == PickerInitialTab.FrequentItems;

        SourceInitialized += (_, _) => WindowBackdropHelper.ApplyModernSettingsBackdrop(this);
        Loaded += QuickSourcePickerDialog_Loaded;
    }

    private async void QuickSourcePickerDialog_Loaded(object sender, RoutedEventArgs e)
    {
        await LoadActiveTabAsync(forceReload: false);
    }

    private async void SourceTab_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        FrequentFilterBar.Visibility = TabFrequentRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        await LoadActiveTabAsync(forceReload: false);
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        await LoadActiveTabAsync(forceReload: true);
    }

    private async Task LoadActiveTabAsync(bool forceReload)
    {
        bool isFreqTab = TabFrequentRadio.IsChecked == true;
        FrequentFilterBar.Visibility = isFreqTab ? Visibility.Visible : Visibility.Collapsed;

        RefreshButton.IsEnabled = false;
        try
        {
            if (isFreqTab)
            {
                if (!_frequentLoaded || forceReload)
                {
                    LoadingStatusText.Text = "正在读取最频繁使用的文件夹 / 工具 / 应用 / 文件...";
                    LoadingStatusText.Visibility = Visibility.Visible;
                    ItemsGrid.ItemsSource = null;

                    var querySettings = _settingsSnapshot.Clone();
                    querySettings.FrequentIncludeApps = true;
                    querySettings.FrequentIncludeFolders = true;
                    querySettings.FrequentIncludeFiles = true;
                    querySettings.FrequentMaxCount = 24;

                    var items = await _frequentService.GetFrequentItemsAsync(querySettings);
                    _frequentRows = items.Select(f =>
                    {
                        var row = new PickableSourceRow
                        {
                            Name = f.Name,
                            TargetPath = f.TargetPath,
                            Kind = f.Kind,
                            MetaInfo = $"{f.AccessCount}次 · {f.LastUsedLocalDisplay} · {f.Source}"
                        };
                        row.PropertyChanged += Row_PropertyChanged;
                        return row;
                    }).ToList();
                    _frequentLoaded = true;
                }
            }
            else
            {
                if (!_appsLoaded || forceReload)
                {
                    LoadingStatusText.Text = "正在拉取本机已安装的应用列表...";
                    LoadingStatusText.Visibility = Visibility.Visible;
                    ItemsGrid.ItemsSource = null;

                    var apps = await _appsScanner.ScanAsync();
                    _appRows = apps.Select(a =>
                    {
                        var row = new PickableSourceRow
                        {
                            Name = a.Name,
                            TargetPath = a.TargetPath,
                            Arguments = a.Arguments,
                            WorkingDirectory = a.WorkingDirectory,
                            Kind = a.Kind,
                            MetaInfo = a.Source
                        };
                        row.PropertyChanged += Row_PropertyChanged;
                        return row;
                    }).ToList();
                    _appsLoaded = true;
                }
            }
        }
        finally
        {
            LoadingStatusText.Visibility = Visibility.Collapsed;
            RefreshButton.IsEnabled = true;
        }

        ApplyFilter();
    }

    private void Row_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PickableSourceRow.IsSelected)) return;

        if (!_allowMultiSelect && sender is PickableSourceRow changed && changed.IsSelected)
        {
            foreach (var r in _appRows.Concat(_frequentRows))
            {
                if (!ReferenceEquals(r, changed) && r.IsSelected)
                    r.IsSelected = false;
            }
        }

        UpdateSelectionCount();
    }

    private void SearchBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) => ApplyFilter();

    private void FreqFilter_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        bool isFreqTab = TabFrequentRadio.IsChecked == true;
        IEnumerable<PickableSourceRow> source = isFreqTab ? _frequentRows : _appRows;

        if (isFreqTab)
        {
            if (FilterAppsRadio.IsChecked == true)
                source = source.Where(r => r.Kind is DockItemKind.Application or DockItemKind.Tool);
            else if (FilterFoldersRadio.IsChecked == true)
                source = source.Where(r => r.Kind == DockItemKind.Folder);
            else if (FilterFilesRadio.IsChecked == true)
                source = source.Where(r => r.Kind == DockItemKind.File);
        }

        string q = SearchBox.Text.Trim();
        if (!string.IsNullOrWhiteSpace(q))
        {
            source = source.Where(r =>
                r.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                r.TargetPath.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                r.MetaInfo.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        ItemsGrid.ItemsSource = source.ToList();
        UpdateSelectionCount();
    }

    private void UpdateSelectionCount()
    {
        int count = _appRows.Count(r => r.IsSelected) + _frequentRows.Count(r => r.IsSelected);
        int totalVisible = (ItemsGrid.ItemsSource as ICollection<PickableSourceRow>)?.Count ?? 0;
        SelectionCountText.Text = $"已勾选 {count} 项（当前列表共 {totalVisible} 项）";
    }

    private void ItemsGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemsGrid.SelectedItem is not PickableSourceRow row) return;
        if (!_allowMultiSelect)
        {
            SelectedItems = [row];
            DialogResult = true;
            Close();
        }
        else
        {
            row.IsSelected = !row.IsSelected;
        }
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        var picked = _appRows.Concat(_frequentRows).Where(r => r.IsSelected).ToList();
        if (picked.Count == 0 && ItemsGrid.SelectedItem is PickableSourceRow highlighted)
        {
            picked.Add(highlighted);
        }

        if (picked.Count == 0)
        {
            MessageBox.Show(this, "请至少勾选或选中一个项目。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        SelectedItems = _allowMultiSelect ? picked : [picked[0]];
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
