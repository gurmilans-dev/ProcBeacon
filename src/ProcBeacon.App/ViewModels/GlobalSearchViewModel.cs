using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProcBeacon.App.Models;
using ProcBeacon.App.Services;

namespace ProcBeacon.App.ViewModels;

/// <summary>Ephemeral search of captured facts. No monitor subscription, timer or persistent query/index.</summary>
public sealed class GlobalSearchViewModel : ObservableObject
{
    private readonly IGlobalSearchService _service;
    private readonly Func<GlobalSearchSource> _capture;
    private readonly Func<GlobalSearchResult, string?> _navigate;
    private readonly IUiDispatcher _dispatcher;
    private readonly ConcurrentDictionary<long, Task> _running = new();
    private readonly object _requestGate = new();
    private CancellationTokenSource? _request;
    private GlobalSearchSource? _source;
    private readonly ObservableCollection<GlobalSearchResult> _results = [];
    private GlobalSearchResult? _selected;
    private string _query = "", _status = "", _sourceSummary = "", _navigationNotice = "";
    private bool _open, _searching, _stopped, _applying, _autoSelect, _selectionUnavailable;
    private long _version;

    public GlobalSearchViewModel(IGlobalSearchService service, Func<GlobalSearchSource> capture,
        Func<GlobalSearchResult, string?> navigate, IUiDispatcher dispatcher)
    {
        _service = service; _capture = capture; _navigate = navigate; _dispatcher = dispatcher;
        OpenCommand = new RelayCommand(Open, () => !_stopped);
        CloseCommand = new RelayCommand(() => Close(false));
        OpenSelectedCommand = new RelayCommand(OpenSelected, () => CanSelect && Selected is not null);
    }
    public IRelayCommand OpenCommand { get; }
    public IRelayCommand CloseCommand { get; }
    public IRelayCommand OpenSelectedCommand { get; }
    public bool IsOpen
    {
        get => _open;
        private set { if (_open == value) return; _open = value; OnPropertyChanged(nameof(IsClosed)); OnPropertyChanged(nameof(IsOpen)); OnPropertyChanged(nameof(CanSelect)); }
    }
    public bool IsClosed => !IsOpen;
    public bool IsSearching { get => _searching; private set { if (SetProperty(ref _searching, value)) { OnPropertyChanged(nameof(CanSelect)); OpenSelectedCommand.NotifyCanExecuteChanged(); } } }
    public bool CanSelect => IsOpen && !_stopped && Results.Count > 0;
    public bool NavigationCommitted { get; private set; }
    public string Query
    {
        get => _query;
        set
        {
            if (!SetProperty(ref _query, value)) return;
            NavigationNotice = "";
            _autoSelect = true; _selectionUnavailable = false; SetResults([], null);
            if (IsOpen && _source is not null) QueueSearch();
        }
    }
    public IReadOnlyList<GlobalSearchResult> Results => _results;
    public GlobalSearchResult? Selected
    {
        get => _selected;
        set { if (!_applying && SetProperty(ref _selected, value)) { if (value is not null) _selectionUnavailable = false; OnPropertyChanged(nameof(SelectedInformation)); OpenSelectedCommand.NotifyCanExecuteChanged(); } }
    }
    public string SelectedInformation => Selected is { } selected ? selected.Group + ": " + selected.Title + "\n" + selected.Information : "Scegli un risultato. La palette consente soltanto navigazione.";
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public string SourceSummary { get => _sourceSummary; private set => SetProperty(ref _sourceSummary, value); }
    public string NavigationNotice { get => _navigationNotice; private set => SetProperty(ref _navigationNotice, value); }
    public void ReportUnavailable(string message) => NavigationNotice = message;
    public Task PendingSearch { get; private set; } = Task.CompletedTask;

    public void Open()
    {
        if (_stopped || IsOpen) return;
        NavigationCommitted = false; NavigationNotice = ""; _query = ""; OnPropertyChanged(nameof(Query));
        _autoSelect = true; _selectionUnavailable = false; IsOpen = true; RefreshSource();
    }
    public void RefreshSource()
    {
        if (!IsOpen || _stopped) return;
        try { _source = _capture(); SourceSummary = _source.Summary; QueueSearch(); }
        catch { CancelPending(); _version++; _source = null; SourceSummary = "Sorgenti non disponibili"; SetResults([], null); IsSearching = false; Status = "Dati di ricerca non disponibili. Riprova riaprendo Vai a…."; }
    }
    public void MoveSelection(int delta)
    {
        if (!CanSelect || Results.Count == 0) return;
        int current = Selected is null ? -1 : Results.ToList().FindIndex(r => r.Key == Selected.Key);
        int next = current < 0 ? delta < 0 ? Results.Count - 1 : 0 : Math.Clamp(current + delta, 0, Results.Count - 1);
        Selected = Results[next];
    }
    private void OpenSelected()
    {
        if (!CanSelect || Selected is not { } result) return;
        if (!Results.Any(r => r.Key == result.Key)) { ReportUnavailable("Risultato non più disponibile. Scegli una destinazione aggiornata."); Selected = null; return; }
        string? failure = _navigate(result); // Main revalidates keys against current facts before changing any view.
        if (failure is not null) { ReportUnavailable(failure); Selected = null; return; }
        Close(true);
    }
    private void Close(bool navigated)
    {
        CancelPending(); _version++; NavigationCommitted = navigated; IsSearching = false; IsOpen = false;
        _source = null; _query = ""; SourceSummary = ""; SetResults([], null); OnPropertyChanged(nameof(Query));
    }
    private void CancelPending()
    { lock (_requestGate) { _request?.Cancel(); _request = null; } }
    private void QueueSearch()
    {
        CancelPending(); var request = new CancellationTokenSource(); lock (_requestGate) _request = request;
        var token = request.Token;
        long version = ++_version; var source = _source!; string query = Query;
        // A snapshot refresh keeps the current rows usable. Main still validates
        // the destination against the latest inventory before every navigation.
        IsSearching = true; if (Results.Count == 0) Status = "Ricerca in corso…";
        PendingSearch = RunAsync(); _running[version] = PendingSearch;
        _ = PendingSearch.ContinueWith(_ => _running.TryRemove(version, out var ignored), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

        async Task RunAsync()
        {
            try
            {
                var response = await _service.SearchAsync(source, query, token).ConfigureAwait(false);
                _dispatcher.Post(() =>
                {
                    if (_stopped || !IsOpen || version != _version || token.IsCancellationRequested) return;
                    string? selectedKey = Selected?.Key; // The user may have moved while this request was pending.
                    var selected = _autoSelect ? response.Results.FirstOrDefault() : response.Results.FirstOrDefault(r => r.Key == selectedKey);
                    SetResults(response.Results, selected); IsSearching = false;
                    _selectionUnavailable |= selectedKey is not null && selected is null && !_autoSelect;
                    Status = (_selectionUnavailable ? "Il risultato selezionato non è più disponibile. Scegli un risultato aggiornato. " : "") + response.Status;
                    _autoSelect = false;
                });
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch
            {
                _dispatcher.Post(() => { if (!_stopped && IsOpen && version == _version) { SetResults([], null); IsSearching = false; Status = "Ricerca non riuscita. Modifica la query o riapri Vai a…."; } });
            }
            finally { lock (_requestGate) { if (ReferenceEquals(_request, request)) _request = null; request.Dispose(); } }
        }
    }
    private void SetResults(IReadOnlyList<GlobalSearchResult> results, GlobalSearchResult? selected)
    {
        _applying = true;
        try
        {
            // Keep ItemsSource and matching containers instead of rebuilding the
            // entire ListBox on every monitor tick. Equal rows are left alone.
            for (int index = 0; index < results.Count; index++)
            {
                var next = results[index];
                if (index >= _results.Count || _results[index].Key != next.Key)
                {
                    int previous = -1;
                    for (int candidate = index + 1; candidate < _results.Count; candidate++)
                        if (_results[candidate].Key == next.Key) { previous = candidate; break; }
                    if (previous >= 0) _results.Move(previous, index); else _results.Insert(index, next);
                }
                if (_results[index] != next) _results[index] = next;
            }
            while (_results.Count > results.Count) _results.RemoveAt(_results.Count - 1);
            var current = selected is null ? null : _results.FirstOrDefault(r => r.Key == selected.Key);
            if (!ReferenceEquals(_selected, current))
            { _selected = current; OnPropertyChanged(nameof(Selected)); OnPropertyChanged(nameof(SelectedInformation)); }
        }
        finally { _applying = false; }
        OnPropertyChanged(nameof(CanSelect));
        OpenSelectedCommand.NotifyCanExecuteChanged();
    }
    public void Resume() { _stopped = false; OpenCommand.NotifyCanExecuteChanged(); }
    public async Task StopAsync()
    {
        _stopped = true; Close(false); OpenCommand.NotifyCanExecuteChanged();
        await Task.WhenAll(_running.Values.ToArray()).ConfigureAwait(false);
    }
}
