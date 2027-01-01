using System.IO;
using System.Windows;
using System.Windows.Controls;
using GlassDock.Models;
using GlassDock.Native;
using GlassDock.Services;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace GlassDock.UI.Dialogs;

public partial class ItemEditDialog : Window
{
    private readonly bool _isProfileMode;
    private readonly DockController? _controller;

    public DockItem? ResultDockItem { get; private set; }
    public ProfileLaunchItem? ResultProfileItem { get; private set; }

    public ItemEditDialog(DockItem? existing = null, DockController? controller = null)
    {
        InitializeComponent();
        _isProfileMode = false;
        _controller = controller;
        QuickPickersBar.Visibility = controller is not null ? Visibility.Visible : Visibility.Collapsed;
        HeaderTitle.Text = existing is null ? "添加工具栏快捷项目" : "编辑工具栏快捷项目";
        CustomIconPanel.Visibility = Visibility.Visible;
        ProfileOptionsCard.Visibility = Visibility.Collapsed;

        var item = existing?.Clone() ?? new DockItem();
        PopulateSystemActionPresets();
        PopulateBase(item.Name, item.TargetPath, item.Arguments, item.WorkingDirectory, item.Kind);
        CustomIconBox.Text = item.CustomIconPath;
        ResultDockItem = item;

        SourceInitialized += (_, _) => WindowBackdropHelper.ApplyModernSettingsBackdrop(this);
    }

    public ItemEditDialog(ProfileLaunchItem? existing, int suggestedOrder, DockController? controller = null)
    {
        InitializeComponent();
        _isProfileMode = true;
        _controller = controller;
        QuickPickersBar.Visibility = controller is not null ? Visibility.Visible : Visibility.Collapsed;
        HeaderTitle.Text = existing is null ? "向启动方案添加项目" : "编辑方案启动项目";
        CustomIconPanel.Visibility = Visibility.Collapsed;
        ProfileOptionsCard.Visibility = Visibility.Visible;

        var item = existing?.Clone() ?? new ProfileLaunchItem
        {
            LaunchOrder = Math.Max(1, suggestedOrder),
            FloatingPriority = Math.Max(1, suggestedOrder),
            DelayAfterMs = 350
        };

        PopulateSystemActionPresets();
        PopulateBase(item.Name, item.TargetPath, item.Arguments, item.WorkingDirectory, item.Kind);
        LaunchOrderBox.Text = item.LaunchOrder.ToString();
        FloatingPriorityBox.Text = item.FloatingPriority.ToString();
        DelayMsBox.Text = item.DelayAfterMs.ToString();
        PinTopMostCheck.IsChecked = item.PinTopMost;
        ResultProfileItem = item;

        SourceInitialized += (_, _) => WindowBackdropHelper.ApplyModernSettingsBackdrop(this);
    }

    private void PopulateSystemActionPresets()
    {
        SystemActionPresetCombo.Items.Clear();
        SystemActionPresetCombo.Items.Add(new ComboBoxItem { Content = "⚡ 插入系统快捷动作...", Tag = "" });
        foreach (var (id, name, desc) in ItemLauncherService.BuiltInSystemActions)
        {
            SystemActionPresetCombo.Items.Add(new ComboBoxItem
            {
                Content = $"{name} ({id})",
                Tag = id,
                ToolTip = desc
            });
        }
        SystemActionPresetCombo.SelectedIndex = 0;
    }

    private void SystemActionPresetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        if (SystemActionPresetCombo.SelectedItem is ComboBoxItem ci &&
            ci.Tag is string actionId &&
            !string.IsNullOrWhiteSpace(actionId))
        {
            var found = ItemLauncherService.BuiltInSystemActions.FirstOrDefault(a => a.Id == actionId);
            if (!string.IsNullOrWhiteSpace(found.Id))
            {
                TargetPathBox.Text = found.Id;
                NameBox.Text = found.Name;
                SelectKind(DockItemKind.SystemAction);
            }
            SystemActionPresetCombo.SelectedIndex = 0;
        }
    }

    private void PopulateBase(string name, string target, string args, string workDir, DockItemKind kind)
    {
        TargetPathBox.Text = target;
        NameBox.Text = name;
        ArgsBox.Text = args;
        WorkDirBox.Text = workDir;
        SelectKind(kind);
    }

    private void SelectKind(DockItemKind kind)
    {
        foreach (ComboBoxItem item in KindCombo.Items)
        {
            if (item.Tag?.ToString() == kind.ToString())
            {
                KindCombo.SelectedItem = item;
                return;
            }
        }
        KindCombo.SelectedIndex = 0;
    }

    private DockItemKind ReadSelectedKind()
    {
        if (KindCombo.SelectedItem is ComboBoxItem ci &&
            Enum.TryParse<DockItemKind>(ci.Tag?.ToString(), out var parsed))
        {
            return parsed;
        }
        return DockItem.InferKind(TargetPathBox.Text);
    }

    private void TargetPathBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded) return;
        string path = TargetPathBox.Text.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(path)) return;

        if (string.IsNullOrWhiteSpace(NameBox.Text))
        {
            string derived = Directory.Exists(path)
                ? Path.GetFileName(path.TrimEnd('\\', '/'))
                : Path.GetFileNameWithoutExtension(path);
            if (!string.IsNullOrWhiteSpace(derived))
                NameBox.Text = derived;
        }

        SelectKind(DockItem.InferKind(path));
    }

    private void BrowseFile_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择应用程序、工具或文件",
            Filter = "所有文件 (*.*)|*.*|应用程序 (*.exe;*.lnk;*.bat;*.cmd)|*.exe;*.lnk;*.bat;*.cmd",
            DereferenceLinks = false
        };
        if (dlg.ShowDialog(this) == true)
        {
            string path = dlg.FileName;
            if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                var resolved = ShellLinkResolver.Resolve(path);
                if (resolved is not null && !string.IsNullOrWhiteSpace(resolved.TargetPath))
                {
                    TargetPathBox.Text = resolved.TargetPath;
                    if (string.IsNullOrWhiteSpace(ArgsBox.Text)) ArgsBox.Text = resolved.Arguments;
                    if (string.IsNullOrWhiteSpace(WorkDirBox.Text)) WorkDirBox.Text = resolved.WorkingDirectory;
                    if (string.IsNullOrWhiteSpace(NameBox.Text)) NameBox.Text = Path.GetFileNameWithoutExtension(path);
                    return;
                }
            }

            TargetPathBox.Text = path;
            NameBox.Text = Path.GetFileNameWithoutExtension(path);
        }
    }

    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        using var dlg = new Forms.FolderBrowserDialog
        {
            Description = "选择要添加到工具栏或方案的文件夹",
            UseDescriptionForTitle = true
        };
        if (dlg.ShowDialog() == Forms.DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath))
        {
            TargetPathBox.Text = dlg.SelectedPath;
            string folderName = Path.GetFileName(dlg.SelectedPath.TrimEnd('\\', '/'));
            NameBox.Text = string.IsNullOrWhiteSpace(folderName) ? dlg.SelectedPath : folderName;
            SelectKind(DockItemKind.Folder);
        }
    }

    private void PickInstalledApp_Click(object sender, RoutedEventArgs e) => OpenQuickPicker(PickerInitialTab.InstalledApps);

    private void PickFrequentItem_Click(object sender, RoutedEventArgs e) => OpenQuickPicker(PickerInitialTab.FrequentItems);

    private void OpenQuickPicker(PickerInitialTab initialTab)
    {
        if (_controller is null) return;
        var dlg = new QuickSourcePickerDialog(
            _controller.InstalledAppsService,
            _controller.FrequentItemsService,
            _controller.CurrentSettings,
            initialTab,
            allowMultiSelect: false)
        {
            Owner = this
        };

        if (dlg.ShowDialog() == true && dlg.SelectedItems.Count > 0)
        {
            var picked = dlg.SelectedItems[0];
            TargetPathBox.Text = picked.TargetPath;
            NameBox.Text = picked.Name;
            ArgsBox.Text = picked.Arguments;
            WorkDirBox.Text = picked.WorkingDirectory;
            SelectKind(picked.Kind);
        }
    }

    private void BrowseIcon_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择自定义图标",
            Filter = "图标与图片 (*.ico;*.png;*.jpg;*.exe)|*.ico;*.png;*.jpg;*.jpeg;*.exe|所有文件 (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) == true)
        {
            CustomIconBox.Text = dlg.FileName;
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        string target = TargetPathBox.Text.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(target))
        {
            MessageBox.Show(this, "请先选择或输入目标路径。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        string name = NameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            name = Directory.Exists(target)
                ? Path.GetFileName(target.TrimEnd('\\', '/'))
                : Path.GetFileNameWithoutExtension(target);
            if (string.IsNullOrWhiteSpace(name)) name = target;
        }

        var kind = ReadSelectedKind();
        string args = ArgsBox.Text.Trim();
        string workDir = WorkDirBox.Text.Trim().Trim('"');

        if (_isProfileMode && ResultProfileItem is not null)
        {
            int launchOrder = int.TryParse(LaunchOrderBox.Text.Trim(), out int lo) ? Math.Max(1, lo) : 1;
            int priority = int.TryParse(FloatingPriorityBox.Text.Trim(), out int fp) ? Math.Max(1, fp) : 1;
            int delay = int.TryParse(DelayMsBox.Text.Trim(), out int dl) ? Math.Clamp(dl, 0, 10000) : 350;

            ResultProfileItem.Name = name;
            ResultProfileItem.TargetPath = target;
            ResultProfileItem.Arguments = args;
            ResultProfileItem.WorkingDirectory = workDir;
            ResultProfileItem.Kind = kind;
            ResultProfileItem.LaunchOrder = launchOrder;
            ResultProfileItem.FloatingPriority = priority;
            ResultProfileItem.DelayAfterMs = delay;
            ResultProfileItem.PinTopMost = PinTopMostCheck.IsChecked == true;
        }
        else if (ResultDockItem is not null)
        {
            ResultDockItem.Name = name;
            ResultDockItem.TargetPath = target;
            ResultDockItem.Arguments = args;
            ResultDockItem.WorkingDirectory = workDir;
            ResultDockItem.Kind = kind;
            ResultDockItem.CustomIconPath = CustomIconBox.Text.Trim().Trim('"');
        }

        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
