#if DEBUG
using Pimmer.Core.Auth;
using Pimmer.Core.Providers;

namespace Pimmer.Core.Demo;

/// <summary>
/// Made-up accounts and roles, kept in memory, in place of Microsoft's services: nothing here signs in or uses the
/// network. Only in debug builds; docs/design.md, section 11, says why.
/// </summary>
public sealed class DemoTenant : ITokenService
{
    /// <summary>How long a request takes: the time an item shows "Activating…".</summary>
    public static readonly TimeSpan RequestTime = TimeSpan.FromSeconds(4);

    /// <summary>How long after its request an activation takes effect: the time an item is at least shown as waiting.</summary>
    public static readonly TimeSpan EffectTime = TimeSpan.FromSeconds(4);

    /// <summary>The eligible item to demonstrate an activation with.</summary>
    public const string ActivatedItem = "rg-webshop-test";

    /// <summary>The eligible item whose activation always fails.</summary>
    public const string FailingItem = "kv-payments";

    public const string FailureMessage = "Demo: this role always fails to activate.";

    private static readonly AccountRef User = new("demo-user", "robin@fabrikam.example", "demo-oid-user", "demo-tenant", "user", "#0f6cbd");
    private static readonly AccountRef Admin = new("demo-admin", "robin.admin@fabrikam.example", "demo-oid-admin", "demo-tenant", "admin", "#c50f1f");
    private static readonly AccountRef Added = new("demo-added", "sam@fabrikam.example", "demo-oid-added", "demo-tenant", "added", "#107c10");

    private readonly TimeProvider _clock;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, Role> _roles;

    public DemoTenant(TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        var now = _clock.GetUtcNow();
        _roles = Roles().ToDictionary(r => r.Item.Key);
        Find("Security Reader").Activate(now - TimeSpan.FromMinutes(20), TimeSpan.FromHours(2));
        Find("sg-database-operators").Activate(now - TimeSpan.FromMinutes(5), TimeSpan.FromHours(4));
        Find("Privileged Role Administrator").PendingRequestId = "demo-request";
    }

    /// <summary>The accounts that are signed in from the start.</summary>
    public IReadOnlyList<AccountRef> Accounts { get; } = [User, Admin];

    public IReadOnlyList<IPimProvider> Providers => [.. Enum.GetValues<PimKind>().Select(k => new Provider(this, k))];

    public Task<AccountRef> SignInNewAccountAsync(CancellationToken ct) => Task.FromResult(Added);

    public Task<string> GetTokenAsync(AccountRef account, Audience audience, string? claims, CancellationToken ct) =>
        throw new InvalidOperationException("Demo mode has no tokens.");

    public Task SignOutAsync(AccountRef account) => Task.CompletedTask;

    private Role Find(string name) => _roles.Values.Single(r => (r.Item.ScopeName ?? r.Item.DisplayName) == name);

    private static IEnumerable<Role> Roles()
    {
        var open = new PolicyInfo(TimeSpan.FromHours(8), true, false, false, null, false);
        const string shop = "/subscriptions/demo-shop";
        const string payments = "/subscriptions/demo-payments";

        yield return Entra(User, "Security Reader", open);
        yield return Entra(Admin, "Exchange Administrator", open with { RequiresMfa = true });
        yield return Entra(Admin, "Privileged Role Administrator", open with { MaxDuration = TimeSpan.FromHours(1), RequiresApproval = true });
        yield return Entra(Admin, "User Administrator", open with { MaxDuration = TimeSpan.FromHours(4), RequiresTicket = true });
        yield return Group(User, "sg-database-operators", GroupAccess.Member, open);
        yield return Group(Admin, "sg-release-managers", GroupAccess.Owner, open);
        yield return Azure(User, "Reader", shop, "Fabrikam Webshop", "Fabrikam Webshop", open with { RequiresJustification = false });
        yield return Azure(User, "Contributor", $"{shop}/resourceGroups/{ActivatedItem}", ActivatedItem, $"Fabrikam Webshop / {ActivatedItem}", open);
        yield return Azure(Admin, "Key Vault Administrator", $"{payments}/resourceGroups/rg-payments/providers/Microsoft.KeyVault/vaults/{FailingItem}",
            FailingItem, $"Fabrikam Payments / rg-payments / {FailingItem}", open, fails: true);
    }

    private static Role Entra(AccountRef account, string name, PolicyInfo policy) =>
        New(account, PimKind.EntraRole, name, "/", "Directory", null, null, policy);

    private static Role Group(AccountRef account, string name, GroupAccess access, PolicyInfo policy) =>
        New(account, PimKind.Group, name, name, name, null, access, policy);

    private static Role Azure(AccountRef account, string role, string scope, string scopeName, string scopeDisplay, PolicyInfo policy, bool fails = false) =>
        New(account, PimKind.AzureResource, role, scope, scopeDisplay, scopeName, null, policy, fails);

    private static Role New(AccountRef account, PimKind kind, string name, string scope, string scopeDisplay, string? scopeName,
        GroupAccess? access, PolicyInfo policy, bool fails = false) => new(new PimItem
        {
            Key = PimKeys.For(kind, account.ObjectId, name, scope, access),
            AccountId = account.HomeAccountId,
            PrincipalId = account.ObjectId,
            Kind = kind,
            DisplayName = name,
            ScopeId = scope,
            ScopeDisplay = scopeDisplay,
            ScopeName = scopeName,
            Access = access,
            RoleDefinitionId = name
        }, policy, fails);

    /// <summary>One made-up role and its state. Used only while holding the lock, or while constructing the tenant.</summary>
    private sealed class Role(PimItem item, PolicyInfo policy, bool fails)
    {
        public PimItem Item { get; } = item;
        public PolicyInfo Policy { get; } = policy;
        public bool Fails { get; } = fails;
        public DateTimeOffset? ActiveFrom { get; private set; }
        public DateTimeOffset? ActiveUntil { get; private set; }
        public string? PendingRequestId { get; set; }

        public void Activate(DateTimeOffset from, TimeSpan duration) => (ActiveFrom, ActiveUntil) = (from, from + duration);

        public void Extend(DateTimeOffset now, TimeSpan duration) => ActiveUntil = now + duration;

        public void Deactivate() => (ActiveFrom, ActiveUntil) = (null, null);

        public bool IsActive(DateTimeOffset now) => ActiveFrom <= now && now < ActiveUntil;
    }

    private sealed class Provider(DemoTenant tenant, PimKind kind) : IPimProvider
    {
        public PimKind Kind => kind;

        public Task<PlaneSnapshot> ListAsync(AccountRef account, CancellationToken ct)
        {
            var now = tenant._clock.GetUtcNow();
            lock (tenant._lock)
            {
                var roles = tenant._roles.Values.Where(r => r.Item.Kind == kind && r.Item.AccountId == account.HomeAccountId).ToList();
                return Task.FromResult(new PlaneSnapshot(
                    [.. roles.Select(r => r.Item)],
                    [.. roles.Where(r => r.IsActive(now)).Select(r => r.Item with { ActiveSince = r.ActiveFrom, ActiveUntil = r.ActiveUntil })],
                    [.. roles.Where(r => r.PendingRequestId is not null).Select(r => r.Item with { PendingRequestId = r.PendingRequestId })]));
            }
        }

        public string PolicyKey(PimItem item) => $"demo|{item.Key}";

        public Task<PolicyInfo> GetPolicyAsync(AccountRef account, PimItem item, CancellationToken ct) =>
            Task.FromResult(tenant._roles[item.Key].Policy);

        public Task<string> ActivateAsync(AccountRef account, PimItem item, ActivationRequest request, CancellationToken ct) => RequestAsync(item, (role, now) =>
        {
            if (role.Fails) throw new InvalidOperationException(FailureMessage);
            if (role.Policy.RequiresApproval)
            {
                role.PendingRequestId = "demo-request";
                return "PendingApproval";
            }
            role.Activate(now + EffectTime, request.Duration);
            return "Provisioned";
        }, ct);

        public Task<string> ExtendAsync(AccountRef account, PimItem item, ActivationRequest request, CancellationToken ct) => RequestAsync(item, (role, now) =>
        {
            role.Extend(now, request.Duration);
            return "Provisioned";
        }, ct);

        public Task<string> DeactivateAsync(AccountRef account, PimItem item, CancellationToken ct) => RequestAsync(item, (role, _) =>
        {
            role.Deactivate();
            return "Revoked";
        }, ct);

        public Task CancelAsync(AccountRef account, PimItem item, CancellationToken ct) => RequestAsync(item, (role, _) =>
        {
            role.PendingRequestId = null;
            return "Canceled";
        }, ct);

        private async Task<string> RequestAsync(PimItem item, Func<Role, DateTimeOffset, string> change, CancellationToken ct)
        {
            await Task.Delay(RequestTime, tenant._clock, ct);
            lock (tenant._lock) return change(tenant._roles[item.Key], tenant._clock.GetUtcNow());
        }
    }
}
#endif
