using ProcBeacon.App.Models;
using ProcBeacon.App.Services;
using ProcBeacon.App.ViewModels;

namespace ProcBeacon.App.Tests;

public sealed class GlobalSearchViewModelTests
{
    private sealed class Request(GlobalSearchSource source, string query, CancellationToken token)
    {
        internal GlobalSearchSource Source = source; internal string Query = query; internal CancellationToken Token = token;
        internal readonly TaskCompletionSource<GlobalSearchResponse> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private sealed class Delayed : IGlobalSearchService
    {
        internal readonly List<Request> Requests = [];
        public Task<GlobalSearchResponse> SearchAsync(GlobalSearchSource source, string query, CancellationToken token)
        { var request = new Request(source, query, token); Requests.Add(request); return request.Completion.Task; }
    }
    private static GlobalSearchResponse Response(string key) => new([new(key, "Workspace", key, "Fixture", "Fixture", new(SearchTargetKind.Workspace, Guid.NewGuid()))], "Fixture " + key);

    [Fact]
    public async Task LatestQueryWinsEvenWhenTheOldServiceIgnoresCancellation()
    {
        var service = new Delayed(); int captures = 0;
        var vm = new GlobalSearchViewModel(service, () => { captures++; return GlobalSearchServiceTests.Source(); }, _ => null, new TestDispatcher());
        vm.Open(); var initial = vm.PendingSearch; vm.Query = "node"; var old = vm.PendingSearch; vm.Query = "Atlas"; var latest = vm.PendingSearch;
        Assert.True(service.Requests[0].Token.IsCancellationRequested); Assert.True(service.Requests[1].Token.IsCancellationRequested);
        Assert.False(vm.OpenSelectedCommand.CanExecute(null));
        service.Requests[2].Completion.SetResult(Response("current")); await latest;
        service.Requests[1].Completion.SetResult(Response("old")); await old;
        service.Requests[0].Completion.SetResult(Response("initial")); await initial;
        Assert.Equal("current", Assert.Single(vm.Results).Key); Assert.Equal(1, captures);
        await vm.StopAsync();
    }
    [Fact]
    public async Task SourceChangesDoNotTransferSelectionToAnotherIdentityAndEscapeNeverNavigates()
    {
        var service = new Delayed(); int navigations = 0;
        var vm = new GlobalSearchViewModel(service, GlobalSearchServiceTests.Source, _ => { navigations++; return null; }, new TestDispatcher());
        vm.Open(); service.Requests[0].Completion.SetResult(Response("pid-old")); await vm.PendingSearch;
        Assert.NotNull(vm.Selected); vm.RefreshSource(); Assert.True(vm.CanSelect); // Navigation still revalidates in Main.
        service.Requests[1].Completion.SetResult(Response("pid-new")); await vm.PendingSearch;
        Assert.Null(vm.Selected); Assert.Contains("non è più disponibile", vm.Status); Assert.False(vm.OpenSelectedCommand.CanExecute(null));
        vm.MoveSelection(1); Assert.Equal("pid-new", vm.Selected?.Key);
        vm.CloseCommand.Execute(null); Assert.Equal(0, navigations); Assert.Empty(vm.Results); Assert.Empty(vm.Query); Assert.False(vm.IsOpen);
        await vm.StopAsync();
    }
    [Fact]
    public async Task ClosingAndStoppingCancelWorkAndDiscardAllLateResults()
    {
        var service = new Delayed(); var vm = new GlobalSearchViewModel(service, GlobalSearchServiceTests.Source, _ => null, new TestDispatcher());
        vm.Open(); var pending = vm.PendingSearch; vm.CloseCommand.Execute(null); Assert.True(service.Requests[0].Token.IsCancellationRequested);
        service.Requests[0].Completion.SetResult(Response("late")); await pending; Assert.Empty(vm.Results); Assert.False(vm.IsOpen);
        vm.Open(); var stop = vm.StopAsync(); Assert.True(service.Requests[1].Token.IsCancellationRequested);
        service.Requests[1].Completion.SetResult(Response("stopped")); await stop;
        Assert.Empty(vm.Results); Assert.False(vm.OpenCommand.CanExecute(null)); vm.Resume(); Assert.True(vm.OpenCommand.CanExecute(null));
    }
    [Fact]
    public async Task CaptureFailureDoesNotReuseTheOldSourceWhileTyping()
    {
        var service = new Delayed(); bool fail = false;
        var vm = new GlobalSearchViewModel(service, () => fail ? throw new InvalidOperationException("fixture") : GlobalSearchServiceTests.Source(), _ => null, new TestDispatcher());
        vm.Open(); service.Requests[0].Completion.SetResult(Response("old")); await vm.PendingSearch;
        fail = true; vm.RefreshSource(); vm.Query = "node";
        Assert.Single(service.Requests); Assert.Empty(vm.Results); Assert.Contains("non disponibili", vm.SourceSummary); Assert.False(vm.IsSearching);
        await vm.StopAsync();
    }
    [Fact]
    public async Task DispatcherReorderingCannotApplyAnOldCompletedRequest()
    {
        var dispatcher = new TestDispatcher { Queue = true };
        var vm = new GlobalSearchViewModel(new GlobalSearchNavigationTests.InlineSearch(), GlobalSearchServiceTests.Source, _ => null, dispatcher);
        vm.Open(); vm.Query = "node"; vm.Query = "port:3000";
        dispatcher.Drain(reverse: true);
        Assert.Equal("port:3000", Assert.Single(vm.Results).Key); Assert.False(vm.IsSearching);
        vm.RefreshSource(); vm.CloseCommand.Execute(null); dispatcher.Drain(); Assert.Empty(vm.Results);
        await vm.StopAsync();
    }
    [Fact]
    public async Task BackgroundRefreshRetainsTheListAndTheUsersLatestSelection()
    {
        var service = new Delayed();
        var first = Response("first").Results[0]; var second = Response("second").Results[0];
        var response = new GlobalSearchResponse([first, second], "Due risultati");
        var vm = new GlobalSearchViewModel(service, GlobalSearchServiceTests.Source, _ => null, new TestDispatcher());
        vm.Open(); service.Requests[0].Completion.SetResult(response); await vm.PendingSearch;
        var list = vm.Results;
        string status = vm.Status;
        vm.RefreshSource();
        bool selectableDuringRefresh = vm.CanSelect;
        Assert.Equal(status, vm.Status);
        vm.Selected = second; // Selection changed after the request started.
        service.Requests[1].Completion.SetResult(response with { Results = [first with { }, second with { }] }); await vm.PendingSearch;
        Assert.True(selectableDuringRefresh);
        Assert.Same(list, vm.Results); Assert.Same(second, vm.Selected);
        var third = Response("third").Results[0];
        vm.RefreshSource(); service.Requests[2].Completion.SetResult(new([third, second with { Detail = "Updated metadata" }], "Updated")); await vm.PendingSearch;
        Assert.Same(list, vm.Results); Assert.Equal(new[] { "third", "second" }, vm.Results.Select(r => r.Key));
        Assert.Equal("second", vm.Selected?.Key); Assert.Equal("Updated metadata", vm.Selected?.Detail);
        vm.RefreshSource(); service.Requests[3].Completion.SetResult(new([third], "Removed")); await vm.PendingSearch;
        Assert.Null(vm.Selected); Assert.Contains("non è più disponibile", vm.Status);
        await vm.StopAsync();
    }
}
