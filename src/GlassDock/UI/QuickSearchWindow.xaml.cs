using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using GlassDock.Models;
using GlassDock.Services;

namespace GlassDock.UI;

public sealed record QuickSearchEntry(
    string Title,
    string Subtitle,
    string CategoryBadge,
    ImageSource? Icon,
    int Priority,
    Action Execute);

public partial class QuickSearchWindow : Window
{
    private readonly List<QuickSearchEntry> _allEntries = [];
    private bool _isClosingOrHiding;

    public QuickSearchWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => GlassDock.Native.WindowBackdropHelper.DisableLayeredWindowDwmFrame(this);
    }

    public void OpenWithEntries(IReadOnlyList<QuickSearchEntry> entries)
    {
        _isClosingOrHiding = false;
        _allEntries.Clear();
        _allEntries.AddRange(entries);

        PositionCenterUpper();
        SearchBox.Text = string.Empty;
        ApplyFilter(string.Empty);

        Show();
        Activate();
        SearchBox.Focus();
    }

    private void PositionCenterUpper()
    {
        var wa = SystemParameters.WorkArea;
        Left = wa.Left + (wa.Width - Width) / 2.0;
        Top = wa.Top + Math.Max(48, wa.Height * 0.16);
    }

    private void SearchBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        PlaceholderText.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        ApplyFilter(SearchBox.Text);
    }

    private void ApplyFilter(string rawQuery)
    {
        string q = (rawQuery ?? string.Empty).Trim();
        List<QuickSearchEntry> matched;

        if (string.IsNullOrWhiteSpace(q))
        {
            matched = _allEntries
                .OrderBy(x => x.Priority)
                .Take(12)
                .ToList();
        }
        else
        {
            matched = _allEntries
                .Select(entry => (Entry: entry, Score: ComputeMatchScore(entry, q)))
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.Entry.Priority)
                .Take(18)
                .Select(x => x.Entry)
                .ToList();
        }

        ResultsList.ItemsSource = matched;
        EmptyHintText.Visibility = matched.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ResultCountText.Text = matched.Count > 0 ? $"共 {matched.Count} 项" : "0 项";
        if (matched.Count > 0)
        {
            ResultsList.SelectedIndex = 0;
        }
    }

    public static int ComputeMatchScore(QuickSearchEntry entry, string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return 1;
        string title = entry.Title ?? string.Empty;
        string subtitle = entry.Subtitle ?? string.Empty;
        string badge = entry.CategoryBadge ?? string.Empty;

        if (title.Equals(query, StringComparison.OrdinalIgnoreCase)) return 100;
        if (title.StartsWith(query, StringComparison.OrdinalIgnoreCase)) return 85;
        if (title.Contains(query, StringComparison.OrdinalIgnoreCase)) return 70;
        if (badge.Contains(query, StringComparison.OrdinalIgnoreCase)) return 55;
        if (subtitle.Contains(query, StringComparison.OrdinalIgnoreCase)) return 45;

        // Fuzzy subsequence match on title
        int qi = 0;
        for (int ti = 0; ti < title.Length && qi < query.Length; ti++)
        {
            if (char.ToLowerInvariant(title[ti]) == char.ToLowerInvariant(query[qi]))
                qi++;
        }
        return qi == query.Length ? 30 : 0;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Dismiss();
            return;
        }

        if (e.Key == Key.Down)
        {
            e.Handled = true;
            if (ResultsList.Items.Count > 0)
            {
                int next = (ResultsList.SelectedIndex + 1) % ResultsList.Items.Count;
                ResultsList.SelectedIndex = next;
                ResultsList.ScrollIntoView(ResultsList.SelectedItem);
            }
            return;
        }

        if (e.Key == Key.Up)
        {
            e.Handled = true;
            if (ResultsList.Items.Count > 0)
            {
                int prev = ResultsList.SelectedIndex <= 0 ? ResultsList.Items.Count - 1 : ResultsList.SelectedIndex - 1;
                ResultsList.SelectedIndex = prev;
                ResultsList.ScrollIntoView(ResultsList.SelectedItem);
            }
            return;
        }

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            ExecuteSelected();
        }
    }

    private void ResultsList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        ExecuteSelected();
    }

    private void ResultsList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (ResultsList.SelectedItem is QuickSearchEntry)
        {
            ExecuteSelected();
        }
    }

    private void ExecuteSelected()
    {
        if (ResultsList.SelectedItem is not QuickSearchEntry entry)
            return;

        Dismiss();
        try
        {
            entry.Execute();
        }
        catch { }
    }

    private void Window_Deactivated(object sender, EventArgs e)
    {
        Dismiss();
    }

    public void Dismiss()
    {
        if (_isClosingOrHiding) return;
        _isClosingOrHiding = true;
        Hide();
    }
}
