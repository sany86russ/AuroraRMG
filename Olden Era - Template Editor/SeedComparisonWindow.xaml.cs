using System.Windows;
using System.Windows.Controls;
using Olden_Era___Template_Editor.Models;
using Olden_Era___Template_Editor.Services;
using Olden_Era___Template_Editor.Services.Analysis;
using Olden_Era___Template_Editor.Services.Localization;

namespace Olden_Era___Template_Editor;

internal partial class SeedComparisonWindow : Window
{
    private static LocalizationManager L => LocalizationManager.Instance;
    private readonly CancellationTokenSource _stop = new();
    private SeedCandidate? _original;
    private SeedCandidate? _shown;
    private IReadOnlyList<SeedCandidate> _all = [];
    internal SeedCandidate? Selection { get; private set; }
    internal Task Loading { get; }

    internal SeedComparisonWindow(QuickGenerateOptions options, TemplateReferenceCatalog catalog)
    {
        InitializeComponent();
        OriginalButton.Content = L.Get("S.Seeds.Original", options.Seed.ToString("X8"));
        Status.Text = L.Get("S.Seeds.Loading", QuickSeedComparison.Count);
        Loading = LoadChoices(options, catalog, _stop.Token);
    }

    protected override void OnClosed(EventArgs e)
    {
        _stop.Cancel();
        _stop.Dispose();
        base.OnClosed(e);
    }

    private async Task LoadChoices(QuickGenerateOptions options, TemplateReferenceCatalog catalog, CancellationToken token)
    {
        try
        {
            var result = await QuickSeedComparison.CompareAsync(options, catalog, token);
            if (token.IsCancellationRequested) return;
            _all = result.Choices;
            _original = _all.FirstOrDefault(c => c.IsOriginal);
            OriginalButton.IsEnabled = _original != null;
            SameSize.IsEnabled = _original != null && _all.Any(c => c.Settings.MapSize != _original.Settings.MapSize);
            SameLayout.IsEnabled = _original != null && _all.Any(c => !c.HasSameLayout(_original));
            Status.Text = L.Get(result.Choices.Any(c => c.Score.HasValue) ? "S.Seeds.Ranked" : "S.Seeds.Unranked",
                result.Choices.Count, QuickSeedComparison.Count);
            if (result.Rejected.Count > 0)
            {
                Status.Text += "  " + L.Get("S.Seeds.Skipped", result.Rejected.Count);
                Status.ToolTip = string.Join("\n", result.Rejected);
                if (result.Choices.Count == 0) { ShowError(result.Rejected[0]); return; }
            }
            RefreshChoices();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested) ShowError(ex.Message);
        }
    }

    private void ShowError(string reason)
    {
        _shown = null;
        Preview.Source = null;
        ApplyButton.IsEnabled = false;
        PlayerPanel.Visibility = Visibility.Collapsed;
        Metrics.Text = "";
        LayoutName.Text = L.Get("S.Seeds.Unavailable");
        Details.Foreground = (System.Windows.Media.Brush)FindResource("BrushError");
        Details.Text = reason;
    }

    private void Filter_Changed(object sender, RoutedEventArgs e) => RefreshChoices();

    private void RefreshChoices()
    {
        var candidates = _all.Where(c => _original == null ||
            ((SameSize.IsChecked != true || c.Settings.MapSize == _original.Settings.MapSize)
            && (SameLayout.IsChecked != true || c.HasSameLayout(_original)))).ToArray();
        var selected = Choices.SelectedItem as SeedCandidate;
        Choices.ItemsSource = candidates;
        Choices.SelectedItem = candidates.FirstOrDefault(c => ReferenceEquals(c, selected)) ?? candidates.FirstOrDefault();
    }

    private void Choices_Changed(object sender, SelectionChangedEventArgs e)
    {
        _shown = null;
        ApplyButton.IsEnabled = false;
        if (Choices.SelectedItem is not SeedCandidate candidate) return;
        Choices.ScrollIntoView(candidate);
        try
        {
            var balance = candidate.Balance;
            var content = candidate.Content;
            var layout = MainWindow.DescribeLayout(candidate.Settings, candidate.Topology);
            LayoutName.Text = $"{candidate.Hex}   ·   {layout}   ·   {candidate.Settings.MapSize} × {candidate.Settings.MapSize}";
            LayoutName.ToolTip = LayoutName.Text;
            Metrics.Text = L.Get("S.Seeds.Metrics", content.ZoneCount, content.NeutralTowns, content.ConnectionCount, content.PortalCount);
            Preview.Source = TemplatePreviewPngWriter.Render(candidate.Template, candidate.Topology);
            bool teams = balance.Teams.Any(t => t.Players.Count > 1);
            PlayerRows.ItemsSource = balance.Players.OrderBy(p => p.PlayerNumber).Select(p => new
            {
                Player = teams && p.AllianceKey.StartsWith("team", StringComparison.Ordinal)
                    ? $"{p.PlayerNumber}  ·  A{p.AllianceKey[4..]}" : p.PlayerNumber.ToString(),
                Enemy = p.NearestOpponentHops > 0 ? p.NearestOpponentHops.ToString() : "—",
                Castle = p.CastleHops?.ToString() ?? "—",
                Goal = p.ObjectiveHops?.ToString() ?? "—",
                Guards = (balance.HasHoldObjective ? p.ObjectiveGuardBudget : p.ClosestCastleGuardBudget)?.ToString("N0", L.Culture) ?? "—"
            }).ToArray();
            PlayerPanel.Visibility = balance.Applicable ? Visibility.Visible : Visibility.Collapsed;
            var details = new List<string>();
            if (balance.Applicable)
            {
                var score = L.Get("S.Seeds.PlayersScore", balance.Score);
                if (teams) score += "   ·   " + L.Get("S.Seeds.TeamsScore", balance.TeamScore);
                if (!candidate.IsOriginal && _original?.Score is int baseline && candidate.Score is int current)
                    score += "\n" + L.Get("S.Seeds.Change", baseline, (current - baseline).ToString("+0;-0;0", L.Culture));
                details.Add(score);
            }
            else details.Add(L.Get("S.Seeds.NoMatchup"));
            details.AddRange(balance.Findings.Where(f => f.Severity == BalanceSeverity.Warning).Select(f => L.Get(f.Key, f.Args)));
            details.AddRange(candidate.Warnings);
            Details.Foreground = (System.Windows.Media.Brush)FindResource(details.Count > 1 ? "BrushWarnText" : "BrushTextDim");
            Details.Text = string.Join("\n", details);
            _shown = candidate;
            ApplyButton.IsEnabled = true;
        }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    private void Original_Click(object sender, RoutedEventArgs e)
    {
        if (_original is null) return;
        Choices.SelectedItem = _original;
        Choices.ScrollIntoView(_original);
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (_shown is null) return;
        Selection = _shown;
        DialogResult = true;
    }
}
