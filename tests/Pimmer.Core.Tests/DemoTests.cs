#if DEBUG
using Pimmer.Core;
using Pimmer.Core.Demo;
using Pimmer.Core.Services;
using Pimmer.Core.Storage;

namespace Pimmer.Core.Tests;

/// <summary>Demo mode's made-up roles, used through PimService as the app does.</summary>
public sealed class DemoTests : IDisposable
{
    private static readonly ActivationRequest Request = new(TimeSpan.FromHours(1), "Demo", null, null);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pimmer-test-" + Guid.NewGuid().ToString("n"));
    private readonly ManualClock _clock = new();
    private readonly PimService _pim;

    public DemoTests()
    {
        var tenant = new DemoTenant(_clock);
        var store = new LocalStore(_dir);
        store.Update(d => d.Accounts.AddRange(tenant.Accounts));
        _pim = new PimService(tenant, store, tenant.Providers, _clock);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public async Task Starts_with_roles_of_every_kind_and_in_every_state_without_a_sign_in()
    {
        await _pim.RefreshAsync();

        Assert.Empty(_pim.SourceErrors);
        Assert.Equal(Enum.GetValues<PimState>(), _pim.Items.Select(i => i.State).Distinct().Order());
        Assert.Equal(Enum.GetValues<PimKind>(), _pim.Items.Select(i => i.Kind).Distinct().Order());
        Assert.Equal(PimState.Eligible, Get(DemoTenant.ActivatedItem).State);
        Assert.Equal(PimState.Eligible, Get(DemoTenant.FailingItem).State);
    }

    [Fact]
    public async Task Activation_goes_through_activating_and_waiting_to_active()
    {
        await _pim.RefreshAsync();
        var key = Get(DemoTenant.ActivatedItem).Key;

        var activation = _pim.ActivateAsync([Get(DemoTenant.ActivatedItem)], Request);
        Assert.Equal((OperationState.Running, "Activating…"), (_pim.Operations[key].State, _pim.Operations[key].Message));

        _clock.Advance(DemoTenant.RequestTime);
        await activation;
        await _pim.RefreshAsync();
        Assert.Equal(OperationState.Succeeded, _pim.Operations[key].State);
        Assert.Contains("waiting for it to take effect", _pim.Operations[key].Message);
        Assert.Equal(PimState.Eligible, Get(DemoTenant.ActivatedItem).State);

        _clock.Advance(DemoTenant.EffectTime);
        await _pim.RefreshAsync();
        Assert.False(_pim.Operations.ContainsKey(key));
        Assert.Equal(PimState.Active, Get(DemoTenant.ActivatedItem).State);
        Assert.Equal(_clock.GetUtcNow() + Request.Duration, Get(DemoTenant.ActivatedItem).ActiveUntil);
    }

    [Fact]
    public async Task Designated_role_fails_to_activate_with_its_message()
    {
        await _pim.RefreshAsync();

        var activation = _pim.ActivateAsync([Get(DemoTenant.FailingItem)], Request);
        _clock.Advance(DemoTenant.RequestTime);
        var result = Assert.Single(await activation);

        Assert.Equal((OperationState.Failed, DemoTenant.FailureMessage), (result.State, result.Message));
        await _pim.RefreshAsync();
        Assert.Equal(PimState.Eligible, Get(DemoTenant.FailingItem).State);
    }

    [Fact]
    public async Task Extending_deactivating_and_cancelling_change_the_role()
    {
        await _pim.RefreshAsync();
        var active = _pim.Items.First(i => i.State == PimState.Active);
        var pending = _pim.Items.Single(i => i.State == PimState.PendingApproval);

        await RunAsync(_pim.ExtendAsync([active], Request with { Duration = TimeSpan.FromHours(7) }));
        Assert.Equal(_clock.GetUtcNow() + TimeSpan.FromHours(7), _pim.WithLatest(active).ActiveUntil);

        await RunAsync(_pim.DeactivateAsync([_pim.WithLatest(active)]));
        Assert.Equal(PimState.Eligible, _pim.WithLatest(active).State);

        await RunAsync(_pim.CancelRequestAsync(pending));
        Assert.Equal(PimState.Eligible, _pim.WithLatest(pending).State);
    }

    [Fact]
    public async Task Adding_an_account_needs_no_sign_in()
    {
        var account = await _pim.AddAccountAsync();

        Assert.Contains(account, _pim.Accounts);
        Assert.Equal(3, _pim.Accounts.Count);
    }

    private async Task RunAsync(Task operation)
    {
        _clock.Advance(DemoTenant.RequestTime);
        await operation;
        await _pim.RefreshAsync();
    }

    private PimItem Get(string name) => _pim.Items.Single(i => i.ScopeName == name);

    /// <summary>A clock that only moves, and only fires its timers, when a test says so.</summary>
    private sealed class ManualClock : TimeProvider
    {
        private readonly List<ManualTimer> _timers = [];
        private DateTimeOffset _now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, () => callback(state));
            timer.Change(dueTime, period);
            _timers.Add(timer);
            return timer;
        }

        public void Advance(TimeSpan time)
        {
            _now += time;
            foreach (var timer in _timers.Where(t => t.Due <= _now).ToList()) timer.Fire();
        }

        private sealed class ManualTimer(ManualClock clock, Action fire) : ITimer
        {
            public DateTimeOffset? Due { get; private set; }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                Due = dueTime == Timeout.InfiniteTimeSpan ? null : clock._now + dueTime;
                return true;
            }

            public void Fire()
            {
                Due = null;
                fire();
            }

            public void Dispose() => Due = null;

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
#endif
