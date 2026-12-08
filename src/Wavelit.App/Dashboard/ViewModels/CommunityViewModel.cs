using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Wavelit.App.Services;
using Wavelit.Core.Sharing;

namespace Wavelit.App.Dashboard.ViewModels;

/// <summary>One setup card (Community page and the Home page's "Try a setup" row).</summary>
public sealed partial class SetupCard(CommunityEntry entry, Func<SetupCard, Task> use) : ObservableObject
{
    public CommunityEntry Entry { get; } = entry;
    public string Name => Entry.Name;
    public string? Description => Entry.Description;
    public string Byline => Entry.Author is { } a ? "by " + a : "";
    public IReadOnlyList<string> Tags => Entry.Tags;
    [ObservableProperty] private ImageSource? _preview;
    [ObservableProperty] private bool _isApplying;

    [RelayCommand]
    private async Task UseAsync()
    {
        if (IsApplying) return;
        IsApplying = true;
        try { await use(this); }
        finally { IsApplying = false; }
    }

    public override string ToString() => Name;
}

/// <summary>
/// Community (round 11): setups people share. Wavelit's starter setups ship with the app; shared ones arrive through
/// the project's GitHub repository after review. "Use" downloads, validates and applies a setup (undoable).
/// </summary>
public sealed partial class CommunityViewModel(DashboardContext context, CommunityService community, SetupActions setups) : ObservableObject, IDisposable
{
    private CancellationTokenSource? _cts;
    private bool _online;
    private bool _loaded;
    private List<SetupCard> _all = [];

    public SetupActions Setups { get; } = setups;
    public ObservableCollection<SetupCard> Cards { get; } = [];
    public ObservableCollection<string> Filters { get; } = ["All"];
    [ObservableProperty] private string _selectedFilter = "All";
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _status = "";

    /// <summary>Loads the gallery the first time the page (or Home) needs it.</summary>
    public async Task EnsureLoadedAsync()
    {
        if (_loaded || IsLoading) return;
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        IsLoading = true;
        try
        {
            var (entries, online) = await community.LoadAsync(ct);
            _online = online;
            _all = entries.Select(e => new SetupCard(e, UseAsync)).ToList();
            foreach (var tag in _all.SelectMany(c => c.Tags).Distinct(StringComparer.OrdinalIgnoreCase).Order().Take(10))
                Filters.Add(tag);
            ApplyFilter();
            Status = online ? "" : "Showing the setups included with Wavelit. Shared setups appear here when you're online.";
            _loaded = true;
            foreach (var card in _all)
            {
                if (ct.IsCancellationRequested) break;
                card.Preview = await community.LoadPreviewAsync(card.Entry, _online, ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = "The community gallery couldn't be loaded. Try again later.";
        }
        finally
        {
            IsLoading = false;
        }
    }

    public IReadOnlyList<SetupCard> All => _all;

    partial void OnSelectedFilterChanged(string value) => ApplyFilter();

    private void ApplyFilter()
    {
        Cards.Clear();
        foreach (var c in _all.Where(c => SelectedFilter == "All" || c.Tags.Contains(SelectedFilter, StringComparer.OrdinalIgnoreCase)))
            Cards.Add(c);
    }

    private async Task UseAsync(SetupCard card)
    {
        SetupFile.Contents contents;
        try
        {
            contents = await community.GetAsync(card.Entry, _online, CancellationToken.None);
        }
        catch (SetupException ex)
        {
            context.Notify("Couldn't open the setup", ex.Message, NoticeLevel.Error);
            return;
        }
        await Setups.ApplyAsync(contents);
    }

    /// <summary>Saves the current setup, then opens the submission form so it can be shared with everyone.</summary>
    [RelayCommand]
    private async Task ShareAsync()
    {
        if (!await Setups.SaveAsync()) return;
        try { Process.Start(new ProcessStartInfo(CommunityService.SubmitUrl) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    public void Dispose() => _cts?.Cancel();
}
