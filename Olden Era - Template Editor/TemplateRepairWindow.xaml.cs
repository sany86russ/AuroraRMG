using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using Olden_Era___Template_Editor.Services.Analysis;
using Olden_Era___Template_Editor.Services.Export;
using Olden_Era___Template_Editor.Services.GameData;
using Olden_Era___Template_Editor.Services.Localization;

namespace Olden_Era___Template_Editor;

internal partial class TemplateRepairWindow : Window
{
    private sealed record Row(RepairReview Review, Brush Color, string Counts, string Name);
    private static LocalizationManager L => LocalizationManager.Instance;
    private readonly CancellationTokenSource _stop = new();
    private readonly GameInstallation? _source;
    private readonly TemplateReferenceCatalog _catalog;
    private string[]? _paths;
    private bool _busy;
    private bool _closed;
    private string? _selected;
    internal RepairBatch? Batch { get; private set; }
    internal Task Loading { get; private set; }

    internal TemplateRepairWindow(GameCatalog catalog, string[]? paths = null)
    {
        _source = catalog.Source;
        _catalog = catalog.GetReferenceCatalog();
        _paths = paths;
        InitializeComponent();
        ScanGame.IsEnabled = _source != null;
        Loading = ScanAsync();
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _stop.Cancel();
        _stop.Dispose();
        base.OnClosed(e);
    }

    private RepairOptions ReadOptions() => new(Capitals.IsChecked == true, HeroLimit.IsChecked == true,
        Objectives.IsChecked == true, ContentFix.IsChecked == true, PoolVersion.SelectedIndex + 1, RelatedLimits.IsChecked == true);

    private Brush Color(string key) => (Brush)FindResource(key);
    private void Busy(bool busy)
    {
        _busy = busy;
        SourceActions.IsEnabled = Settings.IsEnabled = !busy;
        UpdateSave();
    }

    private void UpdateSave()
    {
        int ready = Files.Items.Cast<Row>().Count(r => r.Review.Ready);
        SaveAll.Content = L.Get("S.Repair.Save", ready);
        SaveAll.IsEnabled = !_busy && Batch != null && ready > 0;
        SaveOne.IsEnabled = SaveAll.IsEnabled && Files.SelectedItem is Row { Review.Ready: true };
    }

    private void Option_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _busy) return;
        ResetReview();
        Status.Text = L.Get("S.Repair.Pending");
    }

    private void ResetReview()
    {
        Batch = null;
        Files.ItemsSource = null;
        ShowDetails(null);
        Status.Foreground = Color("BrushText");
        UpdateSave();
    }

    private void Recheck_Click(object sender, RoutedEventArgs e) => Loading = ScanAsync();
    private void Game_Click(object sender, RoutedEventArgs e)
    {
        _paths = null;
        Search.Clear();
        Loading = ScanAsync();
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Olden Era (*.rmg.json)|*.rmg.json", Multiselect = true };
        if (dialog.ShowDialog(this) != true) return;
        _paths = dialog.FileNames;
        Search.Clear();
        Loading = ScanAsync();
    }

    private async Task ScanAsync()
    {
        if (_busy || _closed) return;
        ResetReview();
        if (!_catalog.IsComplete || _paths == null && _source == null)
        {
            Status.Text = L.Get("S.Repair.MissingCatalog");
            return;
        }
        Busy(true);
        var token = _stop.Token;
        try
        {
            var paths = _paths ?? await Task.Run(() => PatchAcceptanceSuite.EnumerateCorpus(_source!.TemplatesPath), token);
            if (_closed) return;
            Status.Text = L.Get("S.Repair.Running", 0, paths.Length);
            var progress = new Progress<(int Done, int Total)>(p =>
            {
                if (!_closed && _busy && Batch == null) Status.Text = L.Get("S.Repair.Running", p.Done, p.Total);
            });
            Batch = await TemplateRepairBatch.InspectAsync(paths, _catalog, ReadOptions(), token, progress);
            if (_closed) return;
            Status.Text = L.Get("S.Repair.Total", Batch.Files.Count, Batch.Initial, Batch.Remaining, Batch.Skipped);
            if (Batch.Files.All(f => f.InitialCount == 0 && f.Error == null)) Affected.IsChecked = false;
            Filter();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { if (!_closed) ShowError(ex); }
        finally { if (!_closed) Busy(false); }
    }

    private void ShowError(Exception ex)
    {
        Status.Foreground = Color("BrushError");
        Status.Text = L.Get("S.Patch.OperationFailed", ex.Message);
    }

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (IsInitialized) Filter();
    }

    private void Filter()
    {
        if (Batch == null) return;
        string search = Search.Text.Trim();
        var rows = Batch.Files.Where(f => (Affected.IsChecked != true || f.InitialCount > 0 || f.Error != null)
                && f.FileName.Contains(search, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.Error != null).ThenByDescending(f => f.RemainingCount).ThenByDescending(f => f.InitialCount)
            .Select(f => new Row(f, Color(f.Error != null ? "BrushError" : f.RemainingCount > 0 ? "BrushWarnText"
                    : f.ChangesGameplay ? "BrushGold" : f.Ready ? "BrushCyan" : "BrushTextDim"),
                f.Error != null ? "!" : $"{f.InitialCount} → {f.RemainingCount}",
                f.FileName.EndsWith(".rmg.json", StringComparison.OrdinalIgnoreCase) ? f.FileName[..^9] : f.FileName))
            .ToArray();
        Files.ItemsSource = rows;
        Files.SelectedItem = rows.FirstOrDefault(r => r.Review.SourcePath == _selected) ?? rows.FirstOrDefault();
        if (rows.Length == 0) ShowDetails(null);
        UpdateSave();
    }

    private void Files_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e) =>
        ShowDetails(Files.SelectedItem as Row);

    private void ShowDetails(Row? row)
    {
        var file = row?.Review;
        if (file != null)
        {
            _selected = file.SourcePath;
            Files.ScrollIntoView(row!);
        }
        FileTitle.Text = file?.FileName ?? L.Get("S.Repair.Empty");
        FileTitle.ToolTip = file?.FileName;
        State.Text = file == null ? "" : L.Get(file.Error != null ? "S.Repair.Skipped" :
            file.RemainingCount > 0 ? "S.Repair.Excluded" : file.ChangesGameplay ? "S.Repair.Review"
            : file.Ready ? "S.Repair.Technical" : "S.Repair.NoIssues");
        State.Foreground = row?.Color ?? Color("BrushTextDim");
        Warning.Text = file?.Error ?? (file?.RemainingCount > 0 ? Summarize(file.After) + "\n" : "");
        Warning.Visibility = Warning.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Edits.ItemsSource = file?.Changes.Select(c => new
        {
            Label = L.Get("S.Repair.Change." + c.Kind), Description = $"{c.Before}  →  {c.After}",
            c.Path, Color = Color(c.Gameplay ? "BrushGold" : "BrushCyan")
        }).ToArray();
        int markers = file?.Before.Count(i => i.Code is "guard.nativeValue" or "guard.nativeCenter") ?? 0;
        Notice.Text = markers > 0 ? L.Get("S.Repair.Notice", markers) : "";
        Original.IsExpanded = false;
        Original.Visibility = file?.InitialCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        Raw.Text = file == null ? "" : string.Join("\n\n", file.Before.Where(i => i.Severity != TemplateIssueSeverity.Information)
            .Select(i => $"{i.Path} · {i.Message}"));
        DetailScroll.ScrollToTop();
        UpdateSave();
    }

    private static string Summarize(IEnumerable<TemplateValidationIssue> issues) =>
        string.Join("\n", issues.Where(i => i.Severity != TemplateIssueSeverity.Information).GroupBy(i => i.Code)
            .Select(g => $"{g.Count()} × " + (g.Key switch
            {
                "win.capitalUnverified" or "win.capitalIncomplete" => L.Get("S.Repair.NeedCapital"),
                "win.cityHoldTarget" or "win.holdNonCity" => L.Get("S.Repair.NeedHold"),
                "heroes.extendedLimit" => L.Get("S.Repair.NeedLimit"),
                "reference.missing" => L.Get("S.Repair.NeedIDs"),
                "mainObject.defaultType" => L.Get("S.Repair.NeedType"),
                _ => g.First().Message
            })));

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || Batch == null) return;
        if (ReadOptions() != Batch.Options) { Option_Changed(sender, e); return; }
        var batch = Batch with { Files = Files.Items.Cast<Row>().Select(row => row.Review).ToList() };
        if (ReferenceEquals(sender, SaveOne))
        {
            if (Files.SelectedItem is not Row { Review.Ready: true } row) return;
            batch = batch with { Files = [row.Review] };
        }
        var dialog = new SaveFileDialog { Filter = "ZIP (*.zip)|*.zip", FileName = "AuroraRMG-repaired.zip", DefaultExt = ".zip" };
        if (dialog.ShowDialog(this) != true) return;
        Busy(true);
        var token = _stop.Token;
        try
        {
            Status.Text = L.Get("S.Repair.Writing");
            Status.Foreground = Color("BrushText");
            await TemplateRepairBatch.SaveAsync(dialog.FileName, batch, _catalog, token);
            if (!_closed) Status.Text = L.Get("S.Repair.Saved", batch.Copies, dialog.FileName);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { if (!_closed) ShowError(ex); }
        finally { if (!_closed) Busy(false); }
    }
}
