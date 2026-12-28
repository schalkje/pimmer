using Pimmer.Core;
using Pimmer.Core.Auth;
using Pimmer.Core.Providers;
using Pimmer.Core.Services;
using Pimmer.Core.Storage;

namespace Pimmer.Core.Tests;

/// <summary>Which items the Active view shows while an operation runs (PimService.IsActiveOrActivating).</summary>
public sealed class PimServiceTests : IDisposable
{
    private static readonly AccountRef Account = new("home-1", "me@contoso.com", "oid-1", "tid", "user", "#0f6cbd");
    private static readonly PolicyInfo OpenPolicy = new(TimeSpan.FromHours(8), false, false, false, null, false);
    private static readonly ActivationRequest Request = new(TimeSpan.FromHours(1), null, null, null);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pimmer-test-" + Guid.NewGuid().ToString("n"));
    private readonly FakeProvider _provider = new();
    private readonly FakeClock _clock = new();
    private readonly PimService _pim;

    public PimServiceTests()
    {
        var store = new LocalStore(_dir);
        store.Update(d => d.Accounts.Add(Account));
        _pim = new PimService(new FakeTokens(), store, [_provider], _clock);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public async Task Activating_item_is_shown_from_submit_until_it_takes_effect()
    {
        _provider.Eligible = [Item("a")];
        await _pim.RefreshAsync();
        Assert.Empty(Shown());

        _provider.PolicyResult = new();
        _provider.ActionResult = new();
        var activation = _pim.ActivateAsync(_pim.Items, Request);
        Assert.Equal("Checking policy…", _pim.Operations["a"].Message);
        Assert.Equal(["a"], Shown());

        _provider.PolicyResult.SetResult(OpenPolicy);
        await _provider.ActionStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Activating…", _pim.Operations["a"].Message);
        Assert.Equal(["a"], Shown());

        _provider.ActionResult.SetResult("Provisioned");
        await activation;
        await _pim.RefreshAsync();
        Assert.Equal(PimState.Eligible, _pim.Items.Single().State);
        Assert.Equal(["a"], Shown());
    }

    [Fact]
    public async Task Active_and_activating_items_are_shown_once_and_eligible_items_are_not()
    {
        _provider.Eligible = [Item("active"), Item("activating"), Item("eligible")];
        _provider.Active = [Item("active")];
        await _pim.RefreshAsync();

        await _pim.ActivateAsync([Get("activating")], Request);

        Assert.Equal(["activating", "active"], Shown().Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Confirmed_item_stays_shown_once_as_active_without_operation()
    {
        _provider.Eligible = [Item("a")];
        await _pim.RefreshAsync();
        await _pim.ActivateAsync(_pim.Items, Request);

        _provider.Active = [Item("a")];
        await _pim.RefreshAsync();

        Assert.Equal(["a"], Shown());
        Assert.Equal(PimState.Active, Get("a").State);
        Assert.False(_pim.Operations.ContainsKey("a"));
    }

    [Fact]
    public async Task Failed_activation_is_not_shown()
    {
        _provider.Eligible = [Item("a")];
        await _pim.RefreshAsync();
        _provider.ActionResult = new();
        _provider.ActionResult.SetException(new InvalidOperationException("nope"));

        await _pim.ActivateAsync(_pim.Items, Request);

        Assert.Equal(OperationState.Failed, _pim.Operations["a"].State);
        Assert.Empty(Shown());
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Activation_without_required_input_is_not_shown(bool needsJustification, bool needsTicket)
    {
        _provider.Eligible = [Item("a")];
        _provider.PolicyResult = new();
        _provider.PolicyResult.SetResult(OpenPolicy with { RequiresJustification = needsJustification, RequiresTicket = needsTicket });
        await _pim.RefreshAsync();

        await _pim.ActivateAsync(_pim.Items, Request);

        Assert.Equal(OperationState.Failed, _pim.Operations["a"].State);
        Assert.Empty(Shown());
    }

    [Fact]
    public async Task Activation_that_needs_approval_is_pending_and_not_shown()
    {
        _provider.Eligible = [Item("a")];
        await _pim.RefreshAsync();
        _provider.ActionResult = new();
        _provider.ActionResult.SetResult("PendingApproval");

        await _pim.ActivateAsync(_pim.Items, Request);
        Assert.Empty(Shown());

        _provider.Pending = [Item("a") with { PendingRequestId = "req" }];
        await _pim.RefreshAsync();
        Assert.Equal(PimState.PendingApproval, Get("a").State);
        Assert.Empty(Shown());
    }

    [Fact]
    public async Task Unconfirmed_activation_is_not_shown_after_its_message_expires()
    {
        _provider.Eligible = [Item("a")];
        await _pim.RefreshAsync();
        await _pim.ActivateAsync(_pim.Items, Request);

        _clock.Now += TimeSpan.FromMinutes(4);
        await _pim.RefreshAsync();
        Assert.Equal(["a"], Shown());

        _clock.Now += TimeSpan.FromMinutes(2);
        await _pim.RefreshAsync();
        Assert.Empty(Shown());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Extending_or_deactivating_never_shows_an_item_that_is_not_active(bool extend)
    {
        _provider.Eligible = [Item("a")];
        _provider.Active = [Item("a")];
        await _pim.RefreshAsync();
        _provider.ActionResult = new();
        var operation = extend ? _pim.ExtendAsync(_pim.Items, Request) : _pim.DeactivateAsync(_pim.Items);
        await _provider.ActionStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(["a"], Shown());

        // A copy that is no longer active, while the operation runs and after it succeeded.
        var ended = Item("a");
        Assert.Equal(OperationState.Running, _pim.Operations["a"].State);
        Assert.False(_pim.IsActiveOrActivating(ended));

        _provider.ActionResult.SetResult("Provisioned");
        await operation;
        Assert.Equal(OperationState.Succeeded, _pim.Operations["a"].State);
        Assert.False(_pim.IsActiveOrActivating(ended));

        _provider.Active = [];
        await _pim.RefreshAsync();
        Assert.Empty(Shown());
    }

    private List<string> Shown() => [.. _pim.Items.Where(_pim.IsActiveOrActivating).Select(i => i.Key)];

    private PimItem Get(string key) => _pim.Items.Single(i => i.Key == key);

    private static PimItem Item(string key) => new()
    {
        Key = key, AccountId = Account.HomeAccountId, PrincipalId = Account.ObjectId, Kind = PimKind.EntraRole, DisplayName = key,
        ScopeId = "/", ScopeDisplay = "Directory", RoleDefinitionId = key
    };

    private sealed class FakeClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeTokens : ITokenService
    {
        public Task<AccountRef> SignInNewAccountAsync(CancellationToken ct) => Task.FromResult(Account);
        public Task<string> GetTokenAsync(AccountRef account, Audience audience, string? claims, CancellationToken ct) => Task.FromResult("token");
        public Task SignOutAsync(AccountRef account) => Task.CompletedTask;
    }

    /// <summary>Answers at once, unless a test sets a result it completes itself.</summary>
    private sealed class FakeProvider : IPimProvider
    {
        public IReadOnlyList<PimItem> Eligible { get; set; } = [];
        public IReadOnlyList<PimItem> Active { get; set; } = [];
        public IReadOnlyList<PimItem> Pending { get; set; } = [];
        public TaskCompletionSource<PolicyInfo>? PolicyResult { get; set; }
        public TaskCompletionSource<string>? ActionResult { get; set; }
        public TaskCompletionSource ActionStarted { get; } = new();

        public PimKind Kind => PimKind.EntraRole;
        public Task<PlaneSnapshot> ListAsync(AccountRef account, CancellationToken ct) => Task.FromResult(new PlaneSnapshot(Eligible, Active, Pending));
        public string PolicyKey(PimItem item) => item.Key;
        public Task<PolicyInfo> GetPolicyAsync(AccountRef account, PimItem item, CancellationToken ct) => PolicyResult?.Task ?? Task.FromResult(OpenPolicy);
        public Task<string> ActivateAsync(AccountRef account, PimItem item, ActivationRequest request, CancellationToken ct) => RunAsync();
        public Task<string> ExtendAsync(AccountRef account, PimItem item, ActivationRequest request, CancellationToken ct) => RunAsync();
        public Task<string> DeactivateAsync(AccountRef account, PimItem item, CancellationToken ct) => RunAsync();
        public Task CancelAsync(AccountRef account, PimItem item, CancellationToken ct) => Task.CompletedTask;

        private Task<string> RunAsync()
        {
            ActionStarted.TrySetResult();
            return ActionResult?.Task ?? Task.FromResult("Provisioned");
        }
    }
}
