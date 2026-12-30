using System.Collections.Immutable;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MySql.Data.MySqlClient;
using Xunit;

namespace Wes.Persistence.Tests;

[Collection("PlatformPersistence")]
[Trait("Provider", "MySQL")]
public sealed partial class RouteReservationTests
{
    private static readonly DateTimeOffset FixtureNow = new(2026, 11, 17, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid ActorId = new("00000000-0000-0000-0000-000000000101");
    private static readonly string WriterId = "virtual-writer-1";

    private static async Task<Outcome> AcquireAsync(
        TestScope scope, Harness harness, string writer = "virtual-writer-1", Guid? actor = null,
        FixtureConfiguration? config = null, params IInterceptor[] interceptors)
    {
        await using var database = scope.Open(interceptors);
        var owner = harness.OpenOwner(database, config ?? scope.Config, actor ?? ActorId, writer, scope.Clock);
        return await harness.Acquire(owner, Guid.NewGuid());
    }

    private static async Task<Outcome> GrantAsync(
        TestScope scope, Harness harness, Candidate candidate, long epoch, Guid requestId,
        ImmutableArray<Window>? windows = null, string writer = "virtual-writer-1", Guid? actor = null,
        FixtureConfiguration? config = null, ImmutableArray<object>? lineage = null, bool compatibleContinue = false,
        IInterceptor[]? interceptors = null)
    {
        await using var database = scope.Open(interceptors ?? []);
        var owner = harness.OpenOwner(database, config ?? scope.Config, actor ?? ActorId, writer, scope.Clock);
        return await harness.Grant(owner, Guid.NewGuid(), requestId, epoch, candidate,
            windows ?? candidate.Windows(FixtureNow.AddSeconds(10), FixtureNow.AddSeconds(20)), lineage, compatibleContinue);
    }

    [Theory]
    [InlineData("Stacker", "missing-writer")]
    [InlineData("Stacker", "invalid-writer")]
    [InlineData("Stacker", "missing-expiry")]
    [InlineData("Stacker", "zero-expiry")]
    [InlineData("Stacker", "overflow-expiry")]
    [InlineData("Stacker", "both-ready-and-recovering")]
    [InlineData("Stacker", "neither-ready-nor-recovering")]
    [InlineData("Stacker", "exhausted-epoch")]
    [InlineData("FourWay", "missing-writer")]
    [InlineData("FourWay", "invalid-writer")]
    [InlineData("FourWay", "missing-expiry")]
    [InlineData("FourWay", "zero-expiry")]
    [InlineData("FourWay", "overflow-expiry")]
    [InlineData("FourWay", "both-ready-and-recovering")]
    [InlineData("FourWay", "neither-ready-nor-recovering")]
    [InlineData("FourWay", "exhausted-epoch")]
    [Trait("CaseId", "TC-T18-RES-06")]
    public async Task InvalidPersistedAuthorityCannotRenewOrTakeOver(string packName, string fault)
    {
        var harness = Harness.Create(packName);
        await using var scope = await TestScope.OpenAsync(harness);
        Assert.Equal("Acquired", (await AcquireAsync(scope, harness)).Decision);
        var assignment = fault switch
        {
            "missing-writer" => "WriterId = NULL",
            "invalid-writer" => "WriterId = ' invalid'",
            "missing-expiry" => "LeaseExpiresUtcTicks = NULL",
            "zero-expiry" => "LeaseExpiresUtcTicks = 0",
            "overflow-expiry" => "LeaseExpiresUtcTicks = 9223372036854775807",
            "both-ready-and-recovering" => "RecoveryRequired = 1",
            "neither-ready-nor-recovering" => "Ready = 0",
            "exhausted-epoch" => "Epoch = 9223372036854775807",
            _ => throw new ArgumentOutOfRangeException(nameof(fault))
        };
        await using (var connection = new MySqlConnection(scope.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"UPDATE {harness.AuthorityTable} SET {assignment} WHERE TenantId = @tenant AND PackId = @pack";
            command.Parameters.AddWithValue("@tenant", scope.TenantId.ToByteArray());
            command.Parameters.AddWithValue("@pack", harness.PackId);
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
        }
        var before = await ReadState(scope, harness);
        if (fault == "exhausted-epoch") scope.Clock.Advance(scope.Config.LeaseDuration);
        var result = await AcquireAsync(scope, harness);
        Assert.Equal("Rejected", result.Decision);
        Assert.Equal(fault == "exhausted-epoch" ? "EpochExhausted" : "InvalidAuthorityHistory", result.Failure);
        var after = await ReadState(scope, harness);
        Assert.Equal(before.Authority, after.Authority);
        Assert.Equal(before.Receipts, after.Receipts);
        Assert.Equal(before.Audits, after.Audits);
        Assert.Equal(0, after.Grants);
    }

    [Theory]
    [InlineData("Stacker", false)]
    [InlineData("Stacker", true)]
    [InlineData("FourWay", false)]
    [InlineData("FourWay", true)]
    [Trait("CaseId", "TC-T18-RES-06")]
    public async Task MissingAuthorityCannotReuseEpochOrCommitBootstrapOnReplay(string packName, bool replay)
    {
        var harness = Harness.Create(packName);
        await using var scope = await TestScope.OpenAsync(harness);
        var operation = Guid.NewGuid();
        await using (var database = scope.Open())
        {
            var owner = harness.OpenOwner(database, scope.Config, ActorId, WriterId, scope.Clock);
            Assert.Equal("Acquired", (await harness.Acquire(owner, operation)).Decision);
        }
        var before = await ReadState(scope, harness);
        // Simulate loss of just the authority row in this isolated tenant.
        var sql = packName == "Stacker"
            ? "DELETE FROM stk_route_authorities WHERE TenantId = {0} AND PackId = {1}"
            : "DELETE FROM fw_route_authorities WHERE TenantId = {0} AND PackId = {1}";
        await using (var database = scope.Open())
            Assert.Equal(1, await database.Database.ExecuteSqlRawAsync(sql, [scope.TenantId.ToByteArray(), harness.PackId]));

        await using (var database = scope.Open())
        {
            var owner = harness.OpenOwner(database, scope.Config, ActorId, WriterId, scope.Clock);
            var result = await harness.Acquire(owner, replay ? operation : Guid.NewGuid());
            Assert.Equal("Rejected", result.Decision);
            Assert.Equal("InvalidAuthorityHistory", result.Failure);
        }
        var after = await ReadState(scope, harness);
        Assert.Null(after.Authority);
        Assert.Equal(before.Receipts, after.Receipts);
        Assert.Equal(before.Audits, after.Audits);
        Assert.Equal(0, after.Grants);
    }

    [Theory]
    [InlineData("Stacker")]
    [InlineData("FourWay")]
    [Trait("CaseId", "TC-T18-RES-05")]
    public async Task MySqlAuthorityLeaseIsAcquiredAndRenewalReplayDoesNotExtendIt(string packName)
    {
        var harness = Harness.Create(packName);
        await using var scope = await TestScope.OpenAsync(harness);
        var firstOperation = Guid.NewGuid();
        Outcome acquired;
        await using (var database = scope.Open())
            acquired = await harness.Acquire(harness.OpenOwner(database, scope.Config, ActorId, WriterId, scope.Clock), firstOperation);

        Assert.Equal("Acquired", acquired.Decision);
        Assert.Equal(1L, acquired.Epoch);
        Assert.Equal("Ready", acquired.Status);
        var nonvirtual = await AcquireAsync(scope, harness, config: scope.Config with { IsVirtual = false });
        Assert.Equal("InvalidConfigurationOrOperation", nonvirtual.Failure);
        var initial = await ReadState(scope, harness);

        scope.Clock.Advance(TimeSpan.FromSeconds(5));
        var renewalOperation = Guid.NewGuid();
        Outcome renewed;
        await using (var database = scope.Open())
            renewed = await harness.Acquire(harness.OpenOwner(database, scope.Config, ActorId, WriterId, scope.Clock), renewalOperation);
        Assert.Equal("Renewed", renewed.Decision);
        var afterRenewal = await ReadState(scope, harness);
        Assert.True(afterRenewal.Authority!.LeaseExpiresUtcTicks > initial.Authority!.LeaseExpiresUtcTicks);
        var expiry = afterRenewal.Authority.LeaseExpiresUtcTicks;

        Outcome competing;
        await using (var database = scope.Open())
            competing = await harness.Acquire(harness.OpenOwner(database, scope.Config, Guid.NewGuid(), "writer-other", scope.Clock), Guid.NewGuid());
        Assert.Equal("LiveWriter", competing.Failure);

        scope.Clock.Advance(TimeSpan.FromSeconds(1));
        Outcome replay;
        await using (var database = scope.Open())
            replay = await harness.Acquire(harness.OpenOwner(database, scope.Config, ActorId, WriterId, scope.Clock), renewalOperation);
        Assert.Equal("Replayed", replay.Decision);
        var afterReplay = await ReadState(scope, harness);
        Assert.Equal(expiry, afterReplay.Authority!.LeaseExpiresUtcTicks);
        Assert.Equal(afterRenewal.Receipts, afterReplay.Receipts);
        Assert.Equal(afterRenewal.Audits, afterReplay.Audits);
    }

    [Theory]
    [InlineData("Stacker")]
    [InlineData("FourWay")]
    [Trait("CaseId", "TC-T18-RES-10")]
    public async Task ProviderLockTimeoutRollsBackAndExactOperationRetryPersistsOnce(string packName)
    {
        var harness = Harness.Create(packName);
        await using var scope = await TestScope.OpenAsync(harness);
        var lease = await AcquireAsync(scope, harness);
        var before = await ReadState(scope, harness);
        var operation = Guid.NewGuid();
        var limitedConnection = new MySqlConnectionStringBuilder(scope.ConnectionString)
        {
            DefaultCommandTimeout = 10,
            Pooling = false
        }.ConnectionString;

        await using var blocker = new MySqlConnection(limitedConnection);
        await blocker.OpenAsync();
        await using var blockerTransaction = await blocker.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted);
        await using (var command = blocker.CreateCommand())
        {
            command.Transaction = (MySqlTransaction)blockerTransaction;
            command.CommandText = $"SELECT TenantId FROM {harness.AuthorityTable} WHERE TenantId = @tenant AND PackId = @pack FOR UPDATE";
            command.Parameters.AddWithValue("@tenant", scope.TenantId.ToByteArray());
            command.Parameters.AddWithValue("@pack", harness.PackId);
            Assert.NotNull(await command.ExecuteScalarAsync());
        }

        scope.Clock.Advance(TimeSpan.FromSeconds(1));
        MySqlException? lockFailure;
        await using (var blocked = harness.Open(limitedConnection, scope.TenantId, harness.PackId, []))
        {
            await blocked.Database.OpenConnectionAsync();
            await blocked.Database.ExecuteSqlRawAsync("SET SESSION innodb_lock_wait_timeout = 1");
            var owner = harness.OpenOwner(blocked, scope.Config, ActorId, WriterId, scope.Clock);
            var failure = await Record.ExceptionAsync(() => harness.Acquire(owner, operation));
            lockFailure = FindMySqlException(failure);
        }

        Assert.NotNull(lockFailure);
        Assert.Equal(1205, lockFailure.Number);
        var afterFailure = await ReadState(scope, harness);
        Assert.Equal(before.Receipts, afterFailure.Receipts);
        Assert.Equal(before.Audits, afterFailure.Audits);
        Assert.Equal(lease.Epoch, afterFailure.Authority!.Epoch);
        Assert.Equal(before.Authority!.LeaseExpiresUtcTicks, afterFailure.Authority.LeaseExpiresUtcTicks);

        await blockerTransaction.CommitAsync();
        scope.Clock.Advance(TimeSpan.FromSeconds(1));
        Outcome retried;
        await using (var database = scope.Open())
            retried = await harness.Acquire(harness.OpenOwner(database, scope.Config, ActorId, WriterId, scope.Clock), operation);
        Assert.Equal("Renewed", retried.Decision);
        var afterRetry = await ReadState(scope, harness);
        Assert.Equal(before.Receipts + 1, afterRetry.Receipts);
        Assert.Equal(before.Audits + 1, afterRetry.Audits);
        Assert.Equal(lease.Epoch, afterRetry.Authority!.Epoch);
        var renewedExpiry = afterRetry.Authority.LeaseExpiresUtcTicks;

        Outcome replay;
        await using (var database = scope.Open())
            replay = await harness.Acquire(harness.OpenOwner(database, scope.Config, ActorId, WriterId, scope.Clock), operation);
        Assert.Equal("Replayed", replay.Decision);
        var afterReplay = await ReadState(scope, harness);
        Assert.Equal(before.Receipts + 1, afterReplay.Receipts);
        Assert.Equal(before.Audits + 1, afterReplay.Audits);
        Assert.Equal(renewedExpiry, afterReplay.Authority!.LeaseExpiresUtcTicks);
    }

    [Theory]
    [InlineData("Stacker")]
    [InlineData("FourWay")]
    [Trait("CaseId", "TC-T18-RES-01")]
    public async Task GenuinePlannerCandidateCommitsAllOccurrencesAndReplaysOriginalGrant(string packName)
    {
        var harness = Harness.Create(packName);
        await using var scope = await TestScope.OpenAsync(harness);
        Outcome lease;
        await using (var database = scope.Open())
            lease = await harness.Acquire(harness.OpenOwner(database, scope.Config, ActorId, WriterId, scope.Clock), Guid.NewGuid());
        var candidate = harness.BuildCandidate("MV1", FixtureNow);
        var operation = Guid.NewGuid();
        var request = Guid.NewGuid();
        var windows = candidate.Windows(FixtureNow.AddSeconds(10), FixtureNow.AddSeconds(20));

        Outcome granted;
        await using (var database = scope.Open())
            granted = await harness.Grant(harness.OpenOwner(database, scope.Config, ActorId, WriterId, scope.Clock),
                operation, request, lease.Epoch!.Value, candidate, windows);
        Outcome replay;
        await using (var database = scope.Open())
            replay = await harness.Grant(harness.OpenOwner(database, scope.Config, ActorId, WriterId, scope.Clock),
                operation, request, lease.Epoch.Value, candidate, windows);

        Assert.Equal("Granted", granted.Decision);
        Assert.NotEqual(Guid.Empty, granted.TokenId);
        Assert.Equal("Replayed", replay.Decision);
        Assert.Equal(granted.TokenId, replay.TokenId);
        State state;
        await using (var database = scope.Open()) state = await harness.Read(database);
        Assert.Equal(1, state.Grants);
        Assert.Equal(candidate.OccurrenceCount, state.Occurrences);
        Assert.Equal(2, state.Receipts);
        Assert.Equal(2, state.Audits);
    }

    [Theory]
    [InlineData("Stacker")]
    [InlineData("FourWay")]
    [Trait("CaseId", "TC-T18-RES-01")]
    public async Task InvalidVirtualConfigurationRejectsWithoutCreatingAuthorityOrGrant(string packName)
    {
        var harness = Harness.Create(packName);
        await using var scope = await TestScope.OpenAsync(harness);
        var disabled = scope.Config with { Enabled = false };
        Outcome lease;
        State state;
        await using (var database = scope.Open())
        {
            lease = await harness.Acquire(harness.OpenOwner(database, disabled, ActorId, WriterId, scope.Clock), Guid.NewGuid());
        }
        await using (var database = scope.Open()) state = await harness.Read(database);

        Assert.Equal("Rejected", lease.Decision);
        Assert.Equal(0, state.Grants);
        Assert.Equal(0, state.Maps);
        Assert.Equal(0, state.Receipts);
        Assert.Equal(0, state.Audits);
    }

    [Theory]
    [InlineData("Stacker")]
    [InlineData("FourWay")]
    [Trait("CaseId", "TC-T18-RES-04")]
    public async Task SaveAfterSqlBeforeCommitFailureRollsBackAndExactRetrySucceeds(string packName)
    {
        var harness = Harness.Create(packName);
        await using var scope = await TestScope.OpenAsync(harness);
        Outcome lease;
        await using (var database = scope.Open())
            lease = await harness.Acquire(harness.OpenOwner(database, scope.Config, ActorId, WriterId, scope.Clock), Guid.NewGuid());
        var candidate = harness.BuildCandidate("MV1", FixtureNow);
        var operation = Guid.NewGuid();
        var request = Guid.NewGuid();
        var windows = candidate.Windows(FixtureNow.AddSeconds(10), FixtureNow.AddSeconds(20));
        await using (var faulted = scope.Open(new ThrowAfterSaveInterceptor()))
        {
            var owner = harness.OpenOwner(faulted, scope.Config, ActorId, WriterId, scope.Clock);
            await Assert.ThrowsAsync<InjectedAfterSaveException>(() =>
                harness.Grant(owner, operation, request, lease.Epoch!.Value, candidate, windows));
        }

        State rolledBack;
        await using (var database = scope.Open()) rolledBack = await harness.Read(database);
        Assert.Equal(0, rolledBack.Grants);
        Assert.Equal(0, rolledBack.Occurrences);
        Assert.DoesNotContain("Grant", rolledBack.Actions);

        Outcome retried;
        await using (var database = scope.Open())
            retried = await harness.Grant(harness.OpenOwner(database, scope.Config, ActorId, WriterId, scope.Clock),
                operation, request, lease.Epoch!.Value, candidate, windows);
        Assert.Equal("Granted", retried.Decision);
        State committed;
        await using (var database = scope.Open()) committed = await harness.Read(database);
        Assert.Equal(1, committed.Grants);
        Assert.Equal(candidate.OccurrenceCount, committed.Occurrences);
        Assert.Single(committed.Actions, action => action == "Grant");
    }

    [Theory]
    [InlineData("Stacker")]
    [InlineData("FourWay")]
    [Trait("CaseId", "TC-T18-RES-01")]
    public async Task TamperedOrIncompleteCandidatesAndReboundMapVersionsFailBeforeAnyNewGrant(string packName)
    {
        var harness = Harness.Create(packName);
        await using var scope = await TestScope.OpenAsync(harness);
        var lease = await AcquireAsync(scope, harness, config: scope.Config with { LeaseDuration = TimeSpan.FromMinutes(10) });
        Assert.Equal("Acquired", lease.Decision);
        var candidate = harness.BuildCandidate("MV1", FixtureNow);

        var missing = await GrantAsync(scope, harness, candidate, lease.Epoch!.Value, Guid.NewGuid(), []);
        var forged = await GrantAsync(scope, harness, candidate.WithoutResources(), lease.Epoch.Value, Guid.NewGuid());
        var invalidIdentity = await GrantAsync(scope, harness, candidate with { LegId = "" }, lease.Epoch.Value, Guid.NewGuid());
        var missingRequest = await GrantAsync(scope, harness, candidate, lease.Epoch.Value, Guid.Empty);
        var reordered = await GrantAsync(scope, harness, candidate, lease.Epoch.Value, Guid.NewGuid(),
            candidate.Windows(FixtureNow.AddSeconds(10), FixtureNow.AddSeconds(20))
                .SetItem(0, candidate.Windows(FixtureNow.AddSeconds(10), FixtureNow.AddSeconds(20))[0] with { Index = 99 }));
        Assert.Equal("Rejected", missing.Decision);
        Assert.Equal("Rejected", forged.Decision);
        Assert.Equal("Rejected", invalidIdentity.Decision);
        Assert.Equal("Rejected", missingRequest.Decision);
        Assert.Equal("Rejected", reordered.Decision);

        var valid = await GrantAsync(scope, harness, candidate, lease.Epoch.Value, Guid.NewGuid());
        Assert.Equal("Granted", valid.Decision);
        var rebound = harness.BuildCandidate("MV1", FixtureNow, resourceCapacity: 2);
        var mismatch = await GrantAsync(scope, harness, rebound, lease.Epoch.Value, Guid.NewGuid());
        Assert.Equal("Rejected", mismatch.Decision);
        Assert.Equal("MapVersionRebound", mismatch.Failure);

        scope.Clock.Advance(TimeSpan.FromMinutes(6));
        var renewed = await AcquireAsync(scope, harness);
        Assert.Equal("Renewed", renewed.Decision);
        var stale = await GrantAsync(scope, harness, harness.BuildCandidate("MV2", FixtureNow),
            renewed.Epoch!.Value, Guid.NewGuid());
        Assert.Equal("Rejected", stale.Decision);
        Assert.Equal("StaleSnapshot", stale.Failure);

        State state;
        await using (var database = scope.Open()) state = await harness.Read(database);
        Assert.Equal(1, state.Grants);
        Assert.Equal(candidate.OccurrenceCount, state.Occurrences);
        Assert.Equal(1, state.Maps);
    }

    [Theory]
    [InlineData("Stacker")]
    [InlineData("FourWay")]
    [Trait("CaseId", "TC-T18-RES-02")]
    public async Task SharedPhysicalDomainsUseHalfOpenBufferedWindowsAcrossDifferentEdges(string packName)
    {
        var harness = Harness.Create(packName);
        await using (var scope = await TestScope.OpenAsync(harness))
        {
            var lease = await AcquireAsync(scope, harness);
            var forward = harness.BuildCandidate("MV1", FixtureNow, taskId: "task-forward", start: "A", goal: "B");
            var reverse = harness.BuildCandidate("MV1", FixtureNow, taskId: "task-reverse", start: "B", goal: "A");
            var first = await GrantAsync(scope, harness, forward, lease.Epoch!.Value, Guid.NewGuid(),
                forward.Windows(FixtureNow.AddSeconds(10), FixtureNow.AddSeconds(20)));
            var adjacent = await GrantAsync(scope, harness, reverse, lease.Epoch.Value, Guid.NewGuid(),
                reverse.Windows(FixtureNow.AddSeconds(20), FixtureNow.AddSeconds(30)));
            Assert.Equal("Granted", first.Decision);
            Assert.Equal("Granted", adjacent.Decision);
        }

        await using (var scope = await TestScope.OpenAsync(harness))
        {
            var bufferedConfig = scope.Config with { Buffer = TimeSpan.FromSeconds(1) };
            Outcome lease;
            await using (var database = scope.Open())
                lease = await harness.Acquire(harness.OpenOwner(database, bufferedConfig, ActorId, WriterId, scope.Clock), Guid.NewGuid());
            var forward = harness.BuildCandidate("MV1", FixtureNow, taskId: "buffer-forward", start: "A", goal: "B");
            var reverse = harness.BuildCandidate("MV1", FixtureNow, taskId: "buffer-reverse", start: "B", goal: "A");
            var first = await GrantAsync(scope, harness, forward, lease.Epoch!.Value, Guid.NewGuid(),
                forward.Windows(FixtureNow.AddSeconds(10), FixtureNow.AddSeconds(20)), config: bufferedConfig);
            var overlap = await GrantAsync(scope, harness, reverse, lease.Epoch.Value, Guid.NewGuid(),
                reverse.Windows(FixtureNow.AddSeconds(20), FixtureNow.AddSeconds(30)), config: bufferedConfig);
            Assert.Equal("Granted", first.Decision);
            Assert.Equal("ResourceConflict", overlap.Failure);
        }

        await using (var scope = await TestScope.OpenAsync(harness))
        {
            var lease = await AcquireAsync(scope, harness);
            var crossingA = harness.BuildCandidate("MV1", FixtureNow, taskId: "crossing-a", goal: "D");
            var crossingB = harness.BuildCandidate("MV1", FixtureNow, taskId: "crossing-b", goal: "D");
            var granted = await GrantAsync(scope, harness, crossingA, lease.Epoch!.Value, Guid.NewGuid());
            var conflict = await GrantAsync(scope, harness, crossingB, lease.Epoch.Value, Guid.NewGuid());
            Assert.Equal("Granted", granted.Decision);
            Assert.Equal("ResourceConflict", conflict.Failure);
        }
    }

    [Theory]
    [InlineData("Stacker")]
    [InlineData("FourWay")]
    [Trait("CaseId", "TC-T18-RES-02")]
    public async Task IntersectionAloneBlocksOverlappingRoutesWithDisjointEndpoints(string packName)
    {
        var harness = Harness.Create(packName);
        await using var scope = await TestScope.OpenAsync(harness);
        var lease = await AcquireAsync(scope, harness);
        var first = harness.BuildCandidate("MV1", FixtureNow, taskId: "cross-ad", start: "A", goal: "D");
        var second = harness.BuildCandidate("MV1", FixtureNow, taskId: "cross-cb", start: "C", goal: "B");
        var start = FixtureNow.AddSeconds(10);
        var end = FixtureNow.AddSeconds(20);
        var held = await GrantAsync(scope, harness, first, lease.Epoch!.Value, Guid.NewGuid(), first.Windows(start, end));
        Assert.Equal("Granted", held.Decision);
        var before = await ReadState(scope, harness);
        var conflict = await GrantAsync(scope, harness, second, lease.Epoch.Value, Guid.NewGuid(), second.Windows(start, end));
        Assert.Equal("ResourceConflict", conflict.Failure);
        var after = await ReadState(scope, harness);
        Assert.Equal(before.Grants, after.Grants);
        Assert.Equal(before.Occurrences, after.Occurrences);
        Assert.Equal(before.Receipts, after.Receipts);
        Assert.Equal(before.Audits, after.Audits);

        var adjacent = await GrantAsync(scope, harness, second, lease.Epoch.Value, Guid.NewGuid(),
            second.Windows(end, end.AddSeconds(10)));
        Assert.Equal("Granted", adjacent.Decision);
    }

    [Theory]
    [InlineData("Stacker")]
    [InlineData("FourWay")]
    [Trait("CaseId", "TC-T18-RES-03")]
    public async Task CapacityUsesActualPeakAndDirectionSemanticsRegardlessOfSpareCapacity(string packName)
    {
        var harness = Harness.Create(packName);
        await using (var scope = await TestScope.OpenAsync(harness))
        {
            var lease = await AcquireAsync(scope, harness);
            var a = harness.BuildCandidate("MV1", FixtureNow, taskId: "cap-a", resourceCapacity: 2);
            var b = harness.BuildCandidate("MV1", FixtureNow, taskId: "cap-b", resourceCapacity: 2);
            var c = harness.BuildCandidate("MV1", FixtureNow, taskId: "cap-c", resourceCapacity: 2);
            var d = harness.BuildCandidate("MV1", FixtureNow, taskId: "cap-d", resourceCapacity: 2);
            Assert.Equal("Granted", (await GrantAsync(scope, harness, a, lease.Epoch!.Value, Guid.NewGuid(),
                a.Windows(FixtureNow.AddSeconds(10), FixtureNow.AddSeconds(30)))).Decision);
            Assert.Equal("Granted", (await GrantAsync(scope, harness, b, lease.Epoch.Value, Guid.NewGuid(),
                b.Windows(FixtureNow.AddSeconds(20), FixtureNow.AddSeconds(40)))).Decision);
            Assert.Equal("Granted", (await GrantAsync(scope, harness, c, lease.Epoch.Value, Guid.NewGuid(),
                c.Windows(FixtureNow.AddSeconds(10), FixtureNow.AddSeconds(20)))).Decision);
            var overcapacity = await GrantAsync(scope, harness, d, lease.Epoch.Value, Guid.NewGuid(),
                d.Windows(FixtureNow.AddSeconds(19), FixtureNow.AddSeconds(21)));
            Assert.Equal("ResourceConflict", overcapacity.Failure);
        }

        await using (var scope = await TestScope.OpenAsync(harness))
        {
            var lease = await AcquireAsync(scope, harness);
            var forward = harness.BuildCandidate("MV1", FixtureNow, taskId: "dir-fwd", resourceCapacity: 2, opposingSharing: false);
            var reverse = harness.BuildCandidate("MV1", FixtureNow, taskId: "dir-rev", start: "B", goal: "A",
                resourceCapacity: 2, opposingSharing: false);
            Assert.Equal("Granted", (await GrantAsync(scope, harness, forward, lease.Epoch!.Value, Guid.NewGuid())).Decision);
            var conflict = await GrantAsync(scope, harness, reverse, lease.Epoch.Value, Guid.NewGuid());
            Assert.Equal("ResourceConflict", conflict.Failure);
        }

        await using (var scope = await TestScope.OpenAsync(harness))
        {
            var lease = await AcquireAsync(scope, harness);
            var duplicate = harness.BuildCandidate("MV1", FixtureNow, taskId: "duplicate-domain", duplicateDomainReference: true);
            var granted = await GrantAsync(scope, harness, duplicate, lease.Epoch!.Value, Guid.NewGuid());
            Assert.Equal("Granted", granted.Decision);
            Assert.Equal(duplicate.OccurrenceCount, (await ReadState(scope, harness)).Occurrences);
        }
    }

    [Theory]
    [InlineData("Stacker")]
    [InlineData("FourWay")]
    [Trait("CaseId", "TC-T18-RES-04")]
    public async Task SecondResourceConflictLeavesNoPartialFirstResourceOrReceipt(string packName)
    {
        var harness = Harness.Create(packName);
        await using var scope = await TestScope.OpenAsync(harness);
        var lease = await AcquireAsync(scope, harness);
        var secondOnly = harness.BuildCandidate("MV1", FixtureNow, taskId: "task-holds-r2", start: "C", goal: "D");
        var multi = harness.BuildCandidate("MV1", FixtureNow, taskId: "task-needs-r1-r2");
        var held = await GrantAsync(scope, harness, secondOnly, lease.Epoch!.Value, Guid.NewGuid());
        Assert.Equal("Granted", held.Decision);
        var before = await ReadState(scope, harness);
        var rejected = await GrantAsync(scope, harness, multi, lease.Epoch.Value, Guid.NewGuid());
        var after = await ReadState(scope, harness);

        Assert.Equal("ResourceConflict", rejected.Failure);
        Assert.Equal(before.Grants, after.Grants);
        Assert.Equal(before.Occurrences, after.Occurrences);
        Assert.Equal(before.Receipts, after.Receipts);
        Assert.Equal(before.Audits, after.Audits);
    }

    [Theory]
    [InlineData("Stacker")]
    [InlineData("FourWay")]
    [Trait("CaseId", "TC-T18-RES-05")]
    public async Task ConcurrentMysqlWriterAndGrantRacesSerializeOnPackAuthority(string packName)
    {
        var harness = Harness.Create(packName);
        await using (var scope = await TestScope.OpenAsync(harness))
        {
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task<Outcome> Compete(string writer)
            {
                await using var database = scope.Open();
                var owner = harness.OpenOwner(database, scope.Config, Guid.NewGuid(), writer, scope.Clock);
                await start.Task;
                return await harness.Acquire(owner, Guid.NewGuid());
            }
            var a = Compete("writer-a");
            var b = Compete("writer-b");
            start.SetResult();
            var leases = await Task.WhenAll(a, b);
            Assert.Single(leases, value => value.Decision == "Acquired");
            Assert.Single(leases, value => value.Decision == "Rejected");
        }

        await using (var scope = await TestScope.OpenAsync(harness))
        {
            var lease = await AcquireAsync(scope, harness);
            var first = harness.BuildCandidate("MV1", FixtureNow, taskId: "concurrent-a");
            var second = harness.BuildCandidate("MV1", FixtureNow, taskId: "concurrent-b");
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task<Outcome> Compete(Candidate candidate)
            {
                await using var database = scope.Open();
                var owner = harness.OpenOwner(database, scope.Config, ActorId, WriterId, scope.Clock);
                await gate.Task;
                return await harness.Grant(owner, Guid.NewGuid(), Guid.NewGuid(), lease.Epoch!.Value, candidate,
                    candidate.Windows(FixtureNow.AddSeconds(10), FixtureNow.AddSeconds(20)));
            }
            var a = Compete(first);
            var b = Compete(second);
            gate.SetResult();
            var grants = await Task.WhenAll(a, b);
            Assert.Single(grants, value => value.Decision == "Granted");
            Assert.Single(grants, value => value.Failure == "ResourceConflict");
            var state = await ReadState(scope, harness);
            Assert.Equal(1, state.Grants);
            Assert.Equal(first.OccurrenceCount, state.Occurrences);
        }
    }

    [Theory]
    [InlineData("Stacker")]
    [InlineData("FourWay")]
    [Trait("CaseId", "TC-T18-RES-06")]
    public async Task LeaseExpiryFencesOldEpochAndRecoveryWaitsForDurableUnknownResolution(string packName)
    {
        var harness = Harness.Create(packName);
        await using var scope = await TestScope.OpenAsync(harness);
        var lease = await AcquireAsync(scope, harness);
        var candidate = harness.BuildCandidate("MV1", FixtureNow, taskId: "protected-task");
        var grant = await GrantAsync(scope, harness, candidate, lease.Epoch!.Value, Guid.NewGuid(),
            candidate.Windows(FixtureNow.AddSeconds(10), FixtureNow.AddSeconds(20)));
        Assert.Equal("Granted", grant.Decision);

        scope.Clock.Advance(TimeSpan.FromSeconds(30));

        var takeover = await AcquireAsync(scope, harness, writer: "writer-after-expiry", actor: Guid.NewGuid());
        Assert.Equal("RecoveryRequired", takeover.Decision);
        Assert.Equal(2L, takeover.Epoch);
        var recoveredState = await ReadState(scope, harness);
        Assert.Contains("Reserved", recoveredState.Statuses);
        Assert.True(recoveredState.Authority!.RecoveryRequired);
        Assert.False(recoveredState.Authority.Ready);

        var staleGrant = await GrantAsync(scope, harness,
            harness.BuildCandidate("MV1", scope.Clock.GetUtcNow(), taskId: "stale-task"),
            lease.Epoch.Value, Guid.NewGuid());
        Assert.Equal("RecoveryRequired", staleGrant.Failure);
        Outcome staleRelease;
        await using (var database = scope.Open())
            staleRelease = await harness.Release(
                harness.OpenOwner(database, scope.Config, ActorId, WriterId, scope.Clock),
                Guid.NewGuid(), lease.Epoch.Value, grant.TokenId!.Value, candidate.Owner);
        Assert.Equal("StaleWriter", staleRelease.Failure);
        Assert.Contains("Reserved", (await ReadState(scope, harness)).Statuses);

        Outcome blockedRecovery;
        await using (var database = scope.Open())
            blockedRecovery = await harness.CompleteRecovery(
                harness.OpenOwner(database, scope.Config, Guid.NewGuid(), "writer-after-expiry", scope.Clock),
                Guid.NewGuid(), takeover.Epoch!.Value);
        Assert.Equal("RecoveryRequired", blockedRecovery.Decision);

        Outcome released;
        await using (var database = scope.Open())
            released = await harness.Release(
                harness.OpenOwner(database, scope.Config, ActorId, "writer-after-expiry", scope.Clock),
                Guid.NewGuid(), takeover.Epoch.Value, grant.TokenId.Value, candidate.Owner);
        Assert.Equal("Released", released.Decision);

        Outcome ready;
        await using (var database = scope.Open())
            ready = await harness.CompleteRecovery(
                harness.OpenOwner(database, scope.Config, ActorId, "writer-after-expiry", scope.Clock),
                Guid.NewGuid(), takeover.Epoch.Value);
        Assert.Equal("Ready", ready.Decision);
        var final = await ReadState(scope, harness);
        Assert.False(final.Authority!.RecoveryRequired);
        Assert.True(final.Authority.Ready);
        Assert.Contains("Released", final.Statuses);
        Assert.Equal(0, final.Protections);
        var fenced = await GrantAsync(scope, harness, candidate, lease.Epoch.Value, Guid.NewGuid(),
            candidate.Windows(scope.Clock.GetUtcNow().AddSeconds(10), scope.Clock.GetUtcNow().AddSeconds(20)),
            writer: "virtual-writer-1");
        Assert.Equal("StaleWriter", fenced.Failure);
    }

    [Theory]
    [InlineData("Stacker")]
    [InlineData("FourWay")]
    [Trait("CaseId", "TC-T18-RES-07")]
    public async Task RequestReplayBindsActorBodyOwnerAndVersionAndReleaseCannotTouchReplacement(string packName)
    {
        var harness = Harness.Create(packName);
        await using var scope = await TestScope.OpenAsync(harness);
        var lease = await AcquireAsync(scope, harness);
        var candidate = harness.BuildCandidate("MV1", FixtureNow, taskId: "release-task");
        var requestId = Guid.NewGuid();
        var windows = candidate.Windows(FixtureNow.AddSeconds(10), FixtureNow.AddSeconds(20));
        var grant = await GrantAsync(scope, harness, candidate, lease.Epoch!.Value, requestId, windows);
        var operation = Guid.NewGuid();
        Outcome exactReplay;
        await using (var database = scope.Open())
            exactReplay = await harness.Grant(harness.OpenOwner(database, scope.Config, ActorId, WriterId, scope.Clock),
                operation, requestId, lease.Epoch.Value, candidate, windows);
        Assert.Equal("Replayed", exactReplay.Decision);
        Assert.Equal(grant.TokenId, exactReplay.TokenId);

        var changedBody = await GrantAsync(scope, harness, candidate, lease.Epoch.Value, requestId,
            candidate.Windows(FixtureNow.AddSeconds(11), FixtureNow.AddSeconds(21)));
        var changedActor = await GrantAsync(scope, harness, candidate, lease.Epoch.Value, requestId, windows, actor: Guid.NewGuid());
        var changedOwner = await GrantAsync(scope, harness,
            harness.BuildCandidate("MV1", FixtureNow, taskId: "other-owner"), lease.Epoch.Value, requestId, windows);
        var changedVersion = await GrantAsync(scope, harness, harness.BuildCandidate("MV2", FixtureNow, taskId: "release-task"),
            lease.Epoch.Value, requestId, windows);
        Assert.Equal("RequestIdentityMismatch", changedBody.Failure);
        Assert.Equal("RequestIdentityMismatch", changedActor.Failure);
        Assert.Equal("RequestIdentityMismatch", changedOwner.Failure);
        Assert.Equal("RequestIdentityMismatch", changedVersion.Failure);

        var wrongOwner = candidate.Owner with { TaskId = "other-task" };
        Outcome denied;
        await using (var database = scope.Open())
            denied = await harness.Release(harness.OpenOwner(database, scope.Config, ActorId, WriterId, scope.Clock),
                Guid.NewGuid(), lease.Epoch.Value, grant.TokenId!.Value, wrongOwner);
        Assert.Equal("OwnerMismatch", denied.Failure);

        var releaseOperation = Guid.NewGuid();
        Outcome released;
        await using (var database = scope.Open())
            released = await harness.Release(harness.OpenOwner(database, scope.Config, ActorId, WriterId, scope.Clock),
                releaseOperation, lease.Epoch.Value, grant.TokenId.Value, candidate.Owner);
        Outcome repeated;
        await using (var database = scope.Open())
            repeated = await harness.Release(harness.OpenOwner(database, scope.Config, ActorId, WriterId, scope.Clock),
                releaseOperation, lease.Epoch.Value, grant.TokenId.Value, candidate.Owner);
        Assert.Equal("Released", released.Decision);
        Assert.Equal("Replayed", repeated.Decision);

        var replacementCandidate = harness.BuildCandidate("MV1", FixtureNow, taskId: "replacement-task");
        var replacement = await GrantAsync(scope, harness, replacementCandidate,
            lease.Epoch.Value, Guid.NewGuid(), windows);
        Assert.Equal("Granted", replacement.Decision);
        Outcome oldRelease;
        await using (var database = scope.Open())
            oldRelease = await harness.Release(harness.OpenOwner(database, scope.Config, ActorId, WriterId, scope.Clock),
                Guid.NewGuid(), lease.Epoch.Value, grant.TokenId.Value, candidate.Owner);
        var state = await ReadState(scope, harness);
        Assert.Equal("Replayed", oldRelease.Decision);
        Assert.Contains(state.GrantRows, row => row.TokenId == replacement.TokenId && row.Status == "Reserved");
        Assert.Contains(state.GrantRows, row => row.TokenId == grant.TokenId && row.Status == "Released");
    }

    [Theory]
    [InlineData("Stacker")]
    [InlineData("FourWay")]
    [Trait("CaseId", "TC-T18-RES-08")]
    public async Task RenamedMapRequiresActualLineageReviewAndStillSharesPhysicalCapacity(string packName)
    {
        var harness = Harness.Create(packName);
        await using var scope = await TestScope.OpenAsync(harness);
        var lease = await AcquireAsync(scope, harness);
        var original = harness.BuildCandidate("MV1", FixtureNow, taskId: "map-old");
        var oldGrant = await GrantAsync(scope, harness, original, lease.Epoch!.Value, Guid.NewGuid(),
            original.Windows(FixtureNow.AddSeconds(10), FixtureNow.AddSeconds(20)));
        Assert.Equal("Granted", oldGrant.Decision);

        var renamed = harness.BuildCandidate("MV2", FixtureNow, taskId: "map-new", renamedResource: true);
        var drain = await GrantAsync(scope, harness, renamed, lease.Epoch.Value, Guid.NewGuid(),
            renamed.Windows(FixtureNow.AddSeconds(20), FixtureNow.AddSeconds(30)));
        var missingLineage = await GrantAsync(scope, harness, renamed, lease.Epoch.Value, Guid.NewGuid(),
            renamed.Windows(FixtureNow.AddSeconds(20), FixtureNow.AddSeconds(30)), lineage: [], compatibleContinue: true,
            config: scope.Config with { AllowCompatibleContinue = true });
        Assert.Equal("DrainAffectedOrIncompatibleLineage", drain.Failure);
        Assert.Equal("DrainAffectedOrIncompatibleLineage", missingLineage.Failure);

        var compatibleConfig = scope.Config with { AllowCompatibleContinue = true };
        var overlaps = await GrantAsync(scope, harness, renamed, lease.Epoch.Value, Guid.NewGuid(),
            renamed.Windows(FixtureNow.AddSeconds(10), FixtureNow.AddSeconds(20)), config: compatibleConfig,
            lineage: harness.Lineage(renamed: true), compatibleContinue: true);
        Assert.Equal("ResourceConflict", overlaps.Failure);
        var continued = await GrantAsync(scope, harness, renamed, lease.Epoch.Value, Guid.NewGuid(),
            renamed.Windows(FixtureNow.AddSeconds(30), FixtureNow.AddSeconds(40)), config: compatibleConfig,
            lineage: harness.Lineage(renamed: true), compatibleContinue: true);
        Assert.Equal("Granted", continued.Decision);
        var state = await ReadState(scope, harness);
        Assert.Contains(state.GrantRows, row => row.TokenId == oldGrant.TokenId && row.MapVersionId == "MV1");
        Assert.Contains(state.GrantRows, row => row.TokenId == continued.TokenId && row.MapVersionId == "MV2");
    }

    [Theory]
    [InlineData("Stacker")]
    [InlineData("FourWay")]
    [Trait("CaseId", "TC-T18-RES-09")]
    public async Task UnknownProtectionSurvivesWindowLeaseExpiryAndOwnerRestart(string packName)
    {
        var harness = Harness.Create(packName);
        await using var scope = await TestScope.OpenAsync(harness);
        var lease = await AcquireAsync(scope, harness);
        var candidate = harness.BuildCandidate("MV1", FixtureNow, taskId: "unknown-task");
        var grant = await GrantAsync(scope, harness, candidate, lease.Epoch!.Value, Guid.NewGuid(),
            candidate.Windows(FixtureNow.AddSeconds(10), FixtureNow.AddSeconds(20)));
        Outcome unknown;
        await using (var database = scope.Open())
            unknown = await harness.Protect(harness.OpenOwner(database, scope.Config, ActorId, WriterId, scope.Clock),
                Guid.NewGuid(), lease.Epoch.Value, grant.TokenId!.Value, candidate.Owner, "uncertain-occupancy-1");
        Assert.Equal("Protected", unknown.Decision);

        scope.Clock.Advance(TimeSpan.FromMinutes(6));
        var takeover = await AcquireAsync(scope, harness, "writer-restarted", Guid.NewGuid());
        Assert.Equal("RecoveryRequired", takeover.Decision);
        var afterRestart = await ReadState(scope, harness);
        Assert.Contains("Unknown", afterRestart.Statuses);
        Assert.Equal(1, afterRestart.Grants);
        var blocked = await GrantAsync(scope, harness,
            harness.BuildCandidate("MV1", scope.Clock.GetUtcNow(), taskId: "unknown-conflict"),
            takeover.Epoch!.Value, Guid.NewGuid(), writer: "writer-restarted", actor: Guid.NewGuid());
        Assert.Equal("RecoveryRequired", blocked.Failure);
    }

    [Theory]
    [InlineData("Stacker")]
    [InlineData("FourWay")]
    [Trait("CaseId", "TC-T18-RES-10")]
    public async Task TenantAndPackSaveGuardsRejectDirtyAmbientAndImmutableWrites(string packName)
    {
        var harness = Harness.Create(packName);
        await using var scope = await TestScope.OpenAsync(harness);

        await using (var dirty = scope.Open())
        {
            AddDirtyMap(dirty, scope.TenantId, harness.PackId);
            var owner = harness.OpenOwner(dirty, scope.Config, ActorId, WriterId, scope.Clock);
            await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Acquire(owner, Guid.NewGuid()));
        }

        await using (var ambient = scope.Open())
        using (var transactionScope = new System.Transactions.TransactionScope(
                   System.Transactions.TransactionScopeAsyncFlowOption.Enabled))
        {
            var owner = harness.OpenOwner(ambient, scope.Config, ActorId, WriterId, scope.Clock);
            await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Acquire(owner, Guid.NewGuid()));
            transactionScope.Complete();
        }

        var lease = await AcquireAsync(scope, harness);
        var candidate = harness.BuildCandidate("MV1", FixtureNow, taskId: "guarded");
        var grant = await GrantAsync(scope, harness, candidate, lease.Epoch!.Value, Guid.NewGuid());
        Assert.Equal("Granted", grant.Decision);

        await using (var otherTenant = harness.Open(scope.ConnectionString, Guid.NewGuid(), harness.PackId, []))
        {
            var isolated = await harness.Read(otherTenant);
            Assert.Equal(0, isolated.Grants);
            Assert.Equal(0, isolated.Occurrences);
            Assert.Equal(0, isolated.Receipts);
            Assert.Equal(0, isolated.Audits);
            Assert.Equal(0, isolated.Maps);
        }

        await using (var otherPack = harness.Open(scope.ConnectionString, scope.TenantId, harness.OtherPackId, []))
        {
            var isolated = await harness.Read(otherPack);
            Assert.Equal(0, isolated.Grants);
            Assert.Equal(0, isolated.Occurrences);
            Assert.Equal(0, isolated.Receipts);
            Assert.Equal(0, isolated.Audits);
            Assert.Equal(0, isolated.Maps);
        }

        foreach (var (tenant, pack) in new[] { (Guid.NewGuid(), harness.PackId), (scope.TenantId, harness.OtherPackId) })
        {
            await using var wrongScope = scope.Open();
            await using var transaction = await wrongScope.Database.BeginTransactionAsync();
            using (BeginOwnerMutation(wrongScope))
            {
                AddDirtyMap(wrongScope, tenant, pack);
                Assert.Throws<InvalidOperationException>(() => wrongScope.SaveChanges());
            }
        }

        for (var overload = 0; overload < 4; overload++)
        {
            await using var database = scope.Open();
            await using var transaction = await database.Database.BeginTransactionAsync();
            using (BeginOwnerMutation(database))
            {
                MarkMapDirty(database);
                switch (overload)
                {
                    case 0:
                        Assert.Throws<InvalidOperationException>(() => database.SaveChanges());
                        break;
                    case 1:
                        Assert.Throws<InvalidOperationException>(() => database.SaveChanges(false));
                        break;
                    case 2:
                        await Assert.ThrowsAsync<InvalidOperationException>(() => database.SaveChangesAsync());
                        break;
                    default:
                        await Assert.ThrowsAsync<InvalidOperationException>(() => database.SaveChangesAsync(false));
                        break;
                }
            }
        }
    }

    [Theory]
    [InlineData("Stacker")]
    [InlineData("FourWay")]
    public async Task RepairA_UnknownHasNoCallerResolutionSurface(string packName)
    {
        var harness = Harness.Create(packName);
        await using var scope = await TestScope.OpenAsync(harness);
        await using var database = scope.Open();
        var owner = harness.OpenOwner(database, scope.Config, ActorId, WriterId, scope.Clock);
        Assert.DoesNotContain(owner.GetType().GetMethods(), method => method.Name == "ResolveUnknownAsync");
    }

    [Theory]
    [InlineData("Stacker")]
    [InlineData("FourWay")]
    public async Task RepairB_RequestBindsEpochWriterPolicyAndAliasOperation(string packName)
    {
        var harness = Harness.Create(packName);
        await using var scope = await TestScope.OpenAsync(harness);
        var lease = await AcquireAsync(scope, harness);
        var candidate = harness.BuildCandidate("MV1", FixtureNow);
        var request = Guid.NewGuid();
        var granted = await GrantAsync(scope, harness, candidate, lease.Epoch!.Value, request);
        var changedEpoch = await GrantAsync(scope, harness, candidate, lease.Epoch.Value + 1, request);
        Assert.Equal("RequestIdentityMismatch", changedEpoch.Failure);
        var changedWriter = await GrantAsync(scope, harness, candidate, lease.Epoch.Value, request, writer: "other-writer");
        Assert.Equal("RequestIdentityMismatch", changedWriter.Failure);
        var changedPolicy = await GrantAsync(scope, harness, candidate, lease.Epoch.Value, request,
            config: scope.Config with { Buffer = TimeSpan.FromSeconds(1) });
        Assert.Equal("RequestIdentityMismatch", changedPolicy.Failure);
        var alias = Guid.NewGuid();
        await using (var database = scope.Open())
        {
            var replay = await harness.Grant(harness.OpenOwner(database, scope.Config, ActorId, WriterId, scope.Clock),
                alias, request, lease.Epoch.Value, candidate, candidate.Windows(FixtureNow.AddSeconds(10), FixtureNow.AddSeconds(20)));
            Assert.Equal(granted.TokenId, replay.TokenId);
        }
        await using (var database = scope.Open())
        {
            var reused = await harness.Grant(harness.OpenOwner(database, scope.Config, ActorId, WriterId, scope.Clock),
                alias, Guid.NewGuid(), lease.Epoch.Value, candidate, candidate.Windows(FixtureNow.AddSeconds(40), FixtureNow.AddSeconds(50)));
            Assert.Equal("OperationIdentityMismatch", reused.Failure);
        }
    }

    [Theory]
    [InlineData("Stacker")]
    [InlineData("FourWay")]
    public async Task RepairC_NarrowEdgeCapacityIsAHardLimit(string packName)
    {
        var harness = Harness.Create(packName);
        await using var scope = await TestScope.OpenAsync(harness);
        var lease = await AcquireAsync(scope, harness);
        var a = harness.BuildCandidate("MV1", FixtureNow, taskId: "edge-a", resourceCapacity: 2);
        var b = harness.BuildCandidate("MV1", FixtureNow, taskId: "edge-b", resourceCapacity: 2);
        a = NarrowEdges(a);
        b = NarrowEdges(b);
        Assert.Equal("Granted", (await GrantAsync(scope, harness, a, lease.Epoch!.Value, Guid.NewGuid())).Decision);
        Assert.Equal("ResourceConflict", (await GrantAsync(scope, harness, b, lease.Epoch.Value, Guid.NewGuid())).Failure);
    }

    [Theory]
    [InlineData("Stacker")]
    [InlineData("FourWay")]
    public async Task RepairC_MissingProtectedOccurrenceFailsClosed(string packName)
    {
        var harness = Harness.Create(packName);
        await using var scope = await TestScope.OpenAsync(harness);
        var lease = await AcquireAsync(scope, harness);
        var candidate = harness.BuildCandidate("MV1", FixtureNow);
        var granted = await GrantAsync(scope, harness, candidate, lease.Epoch!.Value, Guid.NewGuid());
        var deletionSql = packName == "Stacker"
            ? "DELETE FROM stk_route_occurrences WHERE TenantId = {0} AND TokenId = {1}"
            : "DELETE FROM fw_route_occurrences WHERE TenantId = {0} AND TokenId = {1}";
        await using (var database = scope.Open())
            await database.Database.ExecuteSqlRawAsync(deletionSql,
                [scope.TenantId.ToByteArray(), granted.TokenId!.Value.ToByteArray()]);
        var result = await GrantAsync(scope, harness, candidate, lease.Epoch.Value, Guid.NewGuid(),
            candidate.Windows(FixtureNow.AddSeconds(40), FixtureNow.AddSeconds(50)));
        Assert.Equal("ProtectedHistoryCorrupt", result.Failure);
    }

    [Theory]
    [InlineData("Stacker")]
    [InlineData("FourWay")]
    public async Task RepairD_ClockTicksAndRepresentableWindows(string packName)
    {
        var harness = Harness.Create(packName);
        await using var scope = await TestScope.OpenAsync(harness);
        scope.Clock.Advance(TimeSpan.FromTicks(1));
        var lease = await AcquireAsync(scope, harness);
        Assert.Equal("Acquired", lease.Decision);
        var candidate = harness.BuildCandidate("MV1", FixtureNow);
        var result = await GrantAsync(scope, harness, candidate, lease.Epoch!.Value, Guid.NewGuid(),
            candidate.Windows(DateTimeOffset.MinValue, DateTimeOffset.MinValue.AddSeconds(1)),
            config: scope.Config with { Buffer = TimeSpan.FromSeconds(1) });
        Assert.Equal("Rejected", result.Decision);
        Assert.Equal(0, (await ReadState(scope, harness)).Grants);
    }

    [Theory]
    [InlineData("Stacker")]
    [InlineData("FourWay")]
    public async Task RepairE_AuthorityEpochAndLifecycleCannotBeRewritten(string packName)
    {
        var harness = Harness.Create(packName);
        await using var scope = await TestScope.OpenAsync(harness);
        await AcquireAsync(scope, harness);
        for (var overload = 0; overload < 4; overload++)
        {
            await using var database = scope.Open();
            await using var transaction = await database.Database.BeginTransactionAsync();
            using (BeginOwnerMutation(database))
            {
                if (database is Wes.Wcs.Stacker.Routing.Persistence.RouteReservationDbContext stk)
                    (await stk.Authorities.SingleAsync()).Epoch = 0;
                else
                    (await ((Wes.Wcs.FourWay.Routing.Persistence.RouteReservationDbContext)database).Authorities.SingleAsync()).Epoch = 0;
                await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                {
                    switch (overload)
                    {
                        case 0: database.SaveChanges(); break;
                        case 1: database.SaveChanges(false); break;
                        case 2: await database.SaveChangesAsync(); break;
                        default: await database.SaveChangesAsync(false); break;
                    }
                });
            }
        }
    }

    [Theory]
    [InlineData("Stacker")]
    [InlineData("FourWay")]
    public async Task RepairF_MalformedPlanAndControlIdentifiersRejectWithoutEffects(string packName)
    {
        var harness = Harness.Create(packName);
        await using var scope = await TestScope.OpenAsync(harness);
        var lease = await AcquireAsync(scope, harness);
        var candidate = harness.BuildCandidate("MV1", FixtureNow);
        var malformed = candidate with
        {
            Plan = candidate.Plan switch
            {
                Wes.Wcs.Stacker.Routing.RoutePlan plan => plan with { Input = null! },
                Wes.Wcs.FourWay.Routing.RoutePlan plan => plan with { Input = null! },
                _ => throw new InvalidOperationException()
            }
        };
        Assert.Equal("Rejected", (await GrantAsync(scope, harness, malformed, lease.Epoch!.Value, Guid.NewGuid())).Decision);
        Assert.Throws<ArgumentException>(() => harness.OpenOwner(scope.Open(), scope.Config, ActorId, "bad\nwriter", scope.Clock));
        Assert.Equal(0, (await ReadState(scope, harness)).Grants);
    }

    [Theory]
    [InlineData("Stacker")]
    [InlineData("FourWay")]
    public async Task RepairA_UnknownAndTerminalGuardsAcrossEverySaveOverload(string packName)
    {
        var harness = Harness.Create(packName);
        await using var scope = await TestScope.OpenAsync(harness);
        var lease = await AcquireAsync(scope, harness);
        var candidate = harness.BuildCandidate("MV1", FixtureNow);
        var grant = await GrantAsync(scope, harness, candidate, lease.Epoch!.Value, Guid.NewGuid());
        await using (var database = scope.Open())
        {
            var owner = harness.OpenOwner(database, scope.Config, ActorId, WriterId, scope.Clock);
            Assert.Equal("Protected", (await harness.Protect(owner, Guid.NewGuid(), lease.Epoch.Value, grant.TokenId!.Value,
                candidate.Owner, "not-exit-evidence")).Decision);
        }
        await using (var database = scope.Open())
        {
            var owner = harness.OpenOwner(database, scope.Config, ActorId, WriterId, scope.Clock);
            Assert.Equal("OnlyNeverDispatchedReservedGrantCanBeReleased",
                (await harness.Release(owner, Guid.NewGuid(), lease.Epoch.Value, grant.TokenId!.Value, candidate.Owner)).Failure);
            Assert.Equal("RecoveryRequired", (await harness.CompleteRecovery(owner, Guid.NewGuid(), lease.Epoch.Value)).Decision);
        }
        foreach (var target in new[] { "Released", "Resolved", "Reserved" })
            for (var overload = 0; overload < 4; overload++)
            {
                await using var database = scope.Open();
                await using var transaction = await database.Database.BeginTransactionAsync();
                using (BeginOwnerMutation(database))
                {
                    if (database is Wes.Wcs.Stacker.Routing.Persistence.RouteReservationDbContext stk)
                        (await stk.Grants.SingleAsync()).Status = target;
                    else
                        (await ((Wes.Wcs.FourWay.Routing.Persistence.RouteReservationDbContext)database).Grants.SingleAsync()).Status = target;
                    await Assert.ThrowsAsync<InvalidOperationException>(() => SaveOverload(database, overload));
                }
            }
        Assert.Contains("Unknown", (await ReadState(scope, harness)).Statuses);
    }

    [Theory]
    [InlineData("Stacker")]
    [InlineData("FourWay")]
    public async Task RepairB_ReleaseAliasAndProtectionBindEverySemanticInput(string packName)
    {
        var harness = Harness.Create(packName);
        await using var scope = await TestScope.OpenAsync(harness);
        var lease = await AcquireAsync(scope, harness);
        var a = harness.BuildCandidate("MV1", FixtureNow, taskId: "alias-a");
        var b = harness.BuildCandidate("MV1", FixtureNow, taskId: "alias-b");
        var first = await GrantAsync(scope, harness, a, lease.Epoch!.Value, Guid.NewGuid());
        var second = await GrantAsync(scope, harness, b, lease.Epoch.Value, Guid.NewGuid(),
            b.Windows(FixtureNow.AddSeconds(40), FixtureNow.AddSeconds(50)));
        var originalRelease = Guid.NewGuid();
        await using (var database = scope.Open())
            Assert.Equal("Released", (await harness.Release(harness.OpenOwner(database, scope.Config, ActorId, WriterId, scope.Clock),
                originalRelease, lease.Epoch.Value, first.TokenId!.Value, a.Owner)).Decision);
        foreach (var change in new[] { "epoch", "writer", "policy" })
        {
            await using var database = scope.Open();
            var result = await harness.Release(harness.OpenOwner(database,
                change == "policy" ? scope.Config with { FixtureVersion = "2" } : scope.Config,
                ActorId, change == "writer" ? "other-writer" : WriterId, scope.Clock),
                originalRelease, change == "epoch" ? lease.Epoch.Value + 1 : lease.Epoch.Value, first.TokenId!.Value, a.Owner);
            Assert.Equal("OperationIdentityMismatch", result.Failure);
        }
        var alias = Guid.NewGuid();
        await using (var database = scope.Open())
        {
            var owner = harness.OpenOwner(database, scope.Config, ActorId, WriterId, scope.Clock);
            Assert.Equal("Replayed", (await harness.Release(owner, alias, lease.Epoch.Value, first.TokenId!.Value, a.Owner)).Decision);
        }
        await using (var database = scope.Open())
        {
            var owner = harness.OpenOwner(database, scope.Config, ActorId, WriterId, scope.Clock);
            Assert.Equal("OperationIdentityMismatch",
                (await harness.Release(owner, alias, lease.Epoch.Value, second.TokenId!.Value, b.Owner)).Failure);
        }
        var protect = Guid.NewGuid();
        await using (var database = scope.Open())
            Assert.Equal("Protected", (await harness.Protect(harness.OpenOwner(database, scope.Config, ActorId, WriterId, scope.Clock),
                protect, lease.Epoch.Value, second.TokenId!.Value, b.Owner, "uncertain")).Decision);
        foreach (var change in new[] { "epoch", "writer", "policy" })
        {
            await using var database = scope.Open();
            var result = await harness.Protect(harness.OpenOwner(database,
                change == "policy" ? scope.Config with { Buffer = TimeSpan.FromSeconds(1) } : scope.Config,
                ActorId, change == "writer" ? "other-writer" : WriterId, scope.Clock),
                protect, change == "epoch" ? lease.Epoch.Value + 1 : lease.Epoch.Value, second.TokenId!.Value, b.Owner, "uncertain");
            Assert.Equal("OperationIdentityMismatch", result.Failure);
        }
    }

    [Theory]
    [InlineData("Stacker")]
    [InlineData("FourWay")]
    public async Task RepairC_CompatibleLogicalPermutationKeepsPhysicalDomainsIndependent(string packName)
    {
        var harness = Harness.Create(packName);
        await using var scope = await TestScope.OpenAsync(harness);
        var lease = await AcquireAsync(scope, harness);
        var old = harness.BuildCandidate("MV1", FixtureNow, taskId: "perm-old", start: "C", goal: "D");
        Assert.Equal("Granted", (await GrantAsync(scope, harness, old, lease.Epoch!.Value, Guid.NewGuid())).Decision);
        var next = PermuteLogicalNames(harness.BuildCandidate("MV2", FixtureNow, taskId: "perm-new", goal: "D"));
        string Swap(string id) => id == "R2" ? "X1" : id == "X1" ? "R2" : id;
        var lineage = harness.Lineage(false).Select(link => link switch
        {
            Wes.Wcs.Stacker.Routing.ResourceLineage row => (object)(row with { NewResourceIds = row.NewResourceIds.Select(Swap).ToImmutableArray() }),
            Wes.Wcs.FourWay.Routing.ResourceLineage row => row with { NewResourceIds = row.NewResourceIds.Select(Swap).ToImmutableArray() },
            _ => throw new InvalidOperationException()
        }).ToImmutableArray();
        Assert.Equal("Granted", (await GrantAsync(scope, harness, next, lease.Epoch.Value, Guid.NewGuid(),
            config: scope.Config with { AllowCompatibleContinue = true }, lineage: lineage, compatibleContinue: true)).Decision);
    }

    [Theory]
    [InlineData("Stacker", "Broken")]
    [InlineData("FourWay", "Broken")]
    [InlineData("Stacker", "Released")]
    [InlineData("FourWay", "Released")]
    public async Task CorruptGrantHistoryBlocksGrantAndRecovery(string packName, string status)
    {
        var harness = Harness.Create(packName);
        await using var scope = await TestScope.OpenAsync(harness);
        var lease = await AcquireAsync(scope, harness);
        var candidate = harness.BuildCandidate("MV1", FixtureNow);
        var grant = await GrantAsync(scope, harness, candidate, lease.Epoch!.Value, Guid.NewGuid());
        Assert.Equal("Granted", grant.Decision);
        var sql = packName == "Stacker"
            ? "UPDATE stk_route_grants SET Status = {2} WHERE TenantId = {0} AND TokenId = {1}"
            : "UPDATE fw_route_grants SET Status = {2} WHERE TenantId = {0} AND TokenId = {1}";
        await using (var database = scope.Open())
            Assert.Equal(1, await database.Database.ExecuteSqlRawAsync(sql,
                [scope.TenantId.ToByteArray(), grant.TokenId!.Value.ToByteArray(), status]));
        var result = await GrantAsync(scope, harness, candidate, lease.Epoch.Value, Guid.NewGuid());
        Assert.Equal("ProtectedHistoryCorrupt", result.Failure);
        Assert.Single((await ReadState(scope, harness)).Statuses);

        scope.Clock.Advance(TimeSpan.FromSeconds(30));
        var takeover = await AcquireAsync(scope, harness, writer: "writer-after-expiry", actor: Guid.NewGuid());
        Assert.Equal("RecoveryRequired", takeover.Decision);
        await using var fresh = scope.Open();
        var recovery = await harness.CompleteRecovery(
            harness.OpenOwner(fresh, scope.Config, Guid.NewGuid(), "writer-after-expiry", scope.Clock),
            Guid.NewGuid(), takeover.Epoch!.Value);
        Assert.Equal("RecoveryRequired", recovery.Decision);
    }

    [Theory]
    [InlineData("Stacker")]
    [InlineData("FourWay")]
    public async Task RepairC_LegacyUnscopedOccurrenceIsNotInvisibleCapacity(string packName)
    {
        var harness = Harness.Create(packName);
        await using var scope = await TestScope.OpenAsync(harness);
        var lease = await AcquireAsync(scope, harness);
        var candidate = harness.BuildCandidate("MV1", FixtureNow);
        var grant = await GrantAsync(scope, harness, candidate, lease.Epoch!.Value, Guid.NewGuid());
        var sql = packName == "Stacker"
            ? "UPDATE stk_route_occurrences SET PackId = '' WHERE TenantId = {0} AND TokenId = {1}"
            : "UPDATE fw_route_occurrences SET PackId = '' WHERE TenantId = {0} AND TokenId = {1}";
        await using (var database = scope.Open())
            await database.Database.ExecuteSqlRawAsync(sql, [scope.TenantId.ToByteArray(), grant.TokenId!.Value.ToByteArray()]);
        var result = await GrantAsync(scope, harness, candidate, lease.Epoch.Value, Guid.NewGuid());
        Assert.Equal("ProtectedHistoryCorrupt", result.Failure);
    }

    [Theory]
    [InlineData("Stacker")]
    [InlineData("FourWay")]
    public async Task RepairD_LeaseAndBufferedWindowsCannotExceedDateTimeRange(string packName)
    {
        var harness = Harness.Create(packName);
        await using (var scope = await TestScope.OpenAsync(harness))
        {
            scope.Clock.Advance(DateTimeOffset.MaxValue - FixtureNow - TimeSpan.FromSeconds(1));
            Assert.Equal("UnrepresentableLease", (await AcquireAsync(scope, harness)).Failure);
            Assert.Null((await ReadState(scope, harness)).Authority);
        }
        await using (var scope = await TestScope.OpenAsync(harness))
        {
            var lease = await AcquireAsync(scope, harness);
            var candidate = harness.BuildCandidate("MV1", FixtureNow);
            var result = await GrantAsync(scope, harness, candidate, lease.Epoch!.Value, Guid.NewGuid(),
                candidate.Windows(DateTimeOffset.MaxValue.AddSeconds(-1).AddTicks(-9), DateTimeOffset.MaxValue.AddTicks(-9)),
                config: scope.Config with { Buffer = TimeSpan.FromSeconds(1) });
            Assert.Equal("Rejected", result.Decision);
            Assert.Equal(0, (await ReadState(scope, harness)).Grants);
        }
    }

    private static Task SaveOverload(DbContext database, int overload)
    {
        switch (overload)
        {
            case 0: database.SaveChanges(); return Task.CompletedTask;
            case 1: database.SaveChanges(false); return Task.CompletedTask;
            case 2: return database.SaveChangesAsync();
            default: return database.SaveChangesAsync(false);
        }
    }

    private static Candidate PermuteLogicalNames(Candidate candidate)
    {
        string Swap(string id) => id == "R2" ? "X1" : id == "X1" ? "R2" : id;
        switch (candidate.Topology)
        {
            case Wes.Wcs.Stacker.Routing.Topology map:
                var stk = Wes.Wcs.Stacker.Routing.Topology.Create(map.Definition with
                {
                    Resources = map.Definition.Resources.Select(row => row with { Id = Swap(row.Id) }).ToImmutableArray(),
                    Edges = map.Definition.Edges.Select(row => row with { ResourceIds = row.ResourceIds.Select(Swap).ToImmutableArray() }).ToImmutableArray()
                });
                return candidate with
                {
                    Topology = stk,
                    Plan = Wes.Wcs.Stacker.Routing.DijkstraPlanner.Plan(stk,
                    ((Wes.Wcs.Stacker.Routing.RoutePlan)candidate.Plan).Input)
                };
            case Wes.Wcs.FourWay.Routing.Topology map:
                var fw = Wes.Wcs.FourWay.Routing.Topology.Create(map.Definition with
                {
                    Resources = map.Definition.Resources.Select(row => row with { Id = Swap(row.Id) }).ToImmutableArray(),
                    Edges = map.Definition.Edges.Select(row => row with { ResourceIds = row.ResourceIds.Select(Swap).ToImmutableArray() }).ToImmutableArray()
                });
                return candidate with
                {
                    Topology = fw,
                    Plan = Wes.Wcs.FourWay.Routing.DijkstraPlanner.Plan(fw,
                    ((Wes.Wcs.FourWay.Routing.RoutePlan)candidate.Plan).Input)
                };
            default: throw new InvalidOperationException();
        }
    }

    private static Candidate NarrowEdges(Candidate candidate)
    {
        switch (candidate.Topology)
        {
            case Wes.Wcs.Stacker.Routing.Topology map:
                var stk = Wes.Wcs.Stacker.Routing.Topology.Create(map.Definition with
                { Edges = map.Definition.Edges.Select(edge => edge with { Capacity = 1 }).ToImmutableArray() });
                return candidate with
                {
                    Topology = stk,
                    Plan = Wes.Wcs.Stacker.Routing.DijkstraPlanner.Plan(stk,
                    ((Wes.Wcs.Stacker.Routing.RoutePlan)candidate.Plan).Input)
                };
            case Wes.Wcs.FourWay.Routing.Topology map:
                var fw = Wes.Wcs.FourWay.Routing.Topology.Create(map.Definition with
                { Edges = map.Definition.Edges.Select(edge => edge with { Capacity = 1 }).ToImmutableArray() });
                return candidate with
                {
                    Topology = fw,
                    Plan = Wes.Wcs.FourWay.Routing.DijkstraPlanner.Plan(fw,
                    ((Wes.Wcs.FourWay.Routing.RoutePlan)candidate.Plan).Input)
                };
            default: throw new InvalidOperationException();
        }
    }

    private static async Task<State> ReadState(TestScope scope, Harness harness)
    {
        await using var database = scope.Open();
        return await harness.Read(database);
    }

    private static IDisposable BeginOwnerMutation(DbContext database) => database switch
    {
        Wes.Wcs.Stacker.Routing.Persistence.RouteReservationDbContext stacker => stacker.BeginOwnerMutation(),
        Wes.Wcs.FourWay.Routing.Persistence.RouteReservationDbContext fourWay => fourWay.BeginOwnerMutation(),
        _ => throw new ArgumentOutOfRangeException(nameof(database))
    };

    private static void AddDirtyMap(DbContext database, Guid tenant, string packId)
    {
        switch (database)
        {
            case Wes.Wcs.Stacker.Routing.Persistence.RouteReservationDbContext stacker:
                stacker.Maps.Add(new Wes.Wcs.Stacker.Routing.Persistence.RouteMapEntity
                { TenantId = tenant, PackId = packId, VersionId = "dirty", Hash = new string('A', 64), BodyJson = "{}", CreatedAtUtcTicks = 1 });
                break;
            case Wes.Wcs.FourWay.Routing.Persistence.RouteReservationDbContext fourWay:
                fourWay.Maps.Add(new Wes.Wcs.FourWay.Routing.Persistence.RouteMapEntity
                { TenantId = tenant, PackId = packId, VersionId = "dirty", Hash = new string('A', 64), BodyJson = "{}", CreatedAtUtcTicks = 1 });
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(database));
        }
    }

    private static void MarkMapDirty(DbContext database)
    {
        switch (database)
        {
            case Wes.Wcs.Stacker.Routing.Persistence.RouteReservationDbContext stacker:
                var stkMap = stacker.Maps.Single();
                stkMap.Hash = new string('B', 64);
                break;
            case Wes.Wcs.FourWay.Routing.Persistence.RouteReservationDbContext fourWay:
                var fwMap = fourWay.Maps.Single();
                fwMap.Hash = new string('B', 64);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(database));
        }
    }

    private static MySqlException? FindMySqlException(Exception? error)
    {
        while (error is not null)
        {
            if (error is MySqlException mysql) return mysql;
            error = error.InnerException;
        }

        return null;
    }

    private sealed class TestScope : IAsyncDisposable
    {
        private readonly Harness _harness;
        private readonly string _connection;
        private readonly Guid _tenant;
        private TestScope(Harness harness, string connection, Guid tenant)
        {
            _harness = harness;
            _connection = connection;
            _tenant = tenant;
            Clock = new ControlledTimeProvider(FixtureNow);
            Config = new FixtureConfiguration(true, true, TimeSpan.FromSeconds(30), TimeSpan.Zero);
        }

        internal ControlledTimeProvider Clock { get; }
        internal FixtureConfiguration Config { get; }
        internal Guid TenantId => _tenant;
        internal string ConnectionString => _connection;
        internal DbContext Open(params IInterceptor[] interceptors) => _harness.Open(_connection, _tenant, _harness.PackId, interceptors);

        internal static async Task<TestScope> OpenAsync(Harness harness)
        {
            var scope = new TestScope(harness, MySqlTestConnection.LoadAuthorizedTestConnection(), Guid.NewGuid());
            await using var database = scope.Open();
            await database.Database.MigrateAsync();
            return scope;
        }

        public async ValueTask DisposeAsync()
        {
            await using var database = Open();
            await _harness.DeleteTenantRows(database, _tenant);
        }
    }

    private abstract class Harness
    {
        internal abstract string PackId { get; }
        internal abstract string OtherPackId { get; }
        internal abstract string AuthorityTable { get; }
        internal static Harness Create(string name) => name switch
        {
            "Stacker" => new StackerHarness(),
            "FourWay" => new FourWayHarness(),
            _ => throw new ArgumentOutOfRangeException(nameof(name))
        };
        internal abstract DbContext Open(string connection, Guid tenant, string pack, IInterceptor[] interceptors);
        internal abstract object OpenOwner(DbContext database, FixtureConfiguration? config, Guid actor, string writer, TimeProvider clock);
        internal abstract Task<Outcome> Acquire(object owner, Guid operation);
        internal abstract Candidate BuildCandidate(
            string version, DateTimeOffset now, string taskId = "task-1", string vehicleId = "DEVICE-1",
            string start = "A", string goal = "B", int resourceCapacity = 1,
            bool opposingSharing = false, bool duplicateDomainReference = false, bool renamedResource = false);
        internal abstract Task<Outcome> Grant(object owner, Guid operation, Guid request, long epoch, Candidate candidate,
            ImmutableArray<Window> windows, ImmutableArray<object>? lineage = null, bool compatibleContinue = false);
        internal abstract Task<Outcome> Release(object owner, Guid operation, long epoch, Guid tokenId, OwnerIdentity identity);
        internal abstract Task<Outcome> Protect(object owner, Guid operation, long epoch, Guid tokenId, OwnerIdentity identity, string evidenceId);
        internal abstract Task<Outcome> CompleteRecovery(object owner, Guid operation, long epoch);
        internal abstract ImmutableArray<object> Lineage(bool renamed);
        internal abstract Task<State> Read(DbContext database);
        internal abstract Task DeleteTenantRows(DbContext database, Guid tenant);
    }

    private sealed class StackerHarness : Harness
    {
        internal override string PackId => "STACKER-1";
        internal override string OtherPackId => "STACKER-2";
        internal override string AuthorityTable => "stk_route_authorities";

        internal override DbContext Open(string connection, Guid tenant, string pack, IInterceptor[] interceptors)
        {
            var options = new DbContextOptionsBuilder<Wes.Wcs.Stacker.Routing.Persistence.RouteReservationDbContext>()
                .UseMySQL(connection, mysql => mysql.MigrationsHistoryTable("__WesStackerRouteMigrations"));
            if (interceptors.Length != 0) options.AddInterceptors(interceptors);
            return new Wes.Wcs.Stacker.Routing.Persistence.RouteReservationDbContext(options.Options, tenant, pack);
        }

        internal override object OpenOwner(DbContext database, FixtureConfiguration? config, Guid actor, string writer, TimeProvider clock) =>
            new Wes.Wcs.Stacker.Routing.Persistence.RouteReservationOwner(
                (Wes.Wcs.Stacker.Routing.Persistence.RouteReservationDbContext)database,
                config?.ToStacker(), actor, writer, clock);

        internal override async Task<Outcome> Acquire(object owner, Guid operation)
        {
            var result = await ((Wes.Wcs.Stacker.Routing.Persistence.RouteReservationOwner)owner).AcquireWriterAsync(operation);
            return Outcome.From(result);
        }

        internal override Candidate BuildCandidate(
            string version, DateTimeOffset now, string taskId = "task-1", string vehicleId = "DEVICE-1",
            string start = "A", string goal = "B", int resourceCapacity = 1,
            bool opposingSharing = false, bool duplicateDomainReference = false, bool renamedResource = false)
        {
            var r1 = renamedResource ? "R1-RENAMED" : "R1";
            var r1b = duplicateDomainReference ? "R1-ALIAS" : null;
            var r1Refs = r1b is null ? new[] { r1, "R2" } : new[] { r1, r1b, "R2" };
            var definition = new Wes.Wcs.Stacker.Routing.TopologyDefinition(
                version, PackId, "AISLE-1", "fixture-coordinates", "fixture-cost",
                ["cap-basic"],
                [
                    new("A", PackId, "AISLE-1", false, ["NODE-A"]),
                    new("B", PackId, "AISLE-1", false, ["NODE-B"]),
                    new("C", PackId, "AISLE-1", false, ["NODE-C"]),
                    new("D", PackId, "AISLE-1", false, ["NODE-D"])
                ],
                [
                    new("AB", "A", "B", new(1), resourceCapacity, Wes.Wcs.Stacker.Routing.TravelDirection.Forward, 100,
                        [], r1Refs.ToImmutableArray(), "EX-1", vehicleId, "MOVE"),
                    new("BA", "B", "A", new(1), resourceCapacity, Wes.Wcs.Stacker.Routing.TravelDirection.Reverse, 100,
                        [], r1Refs.ToImmutableArray(), "EX-1", vehicleId, "MOVE"),
                    new("CD", "C", "D", new(1), resourceCapacity, Wes.Wcs.Stacker.Routing.TravelDirection.Forward, 100,
                        [], ["R2"], "EX-1", vehicleId, "MOVE"),
                    new("CB", "C", "B", new(1), resourceCapacity, Wes.Wcs.Stacker.Routing.TravelDirection.Forward, 100,
                        [], ["X1"], "EX-1", vehicleId, "MOVE"),
                    new("AD", "A", "D", new(1), resourceCapacity, Wes.Wcs.Stacker.Routing.TravelDirection.Forward, 100,
                        [], ["X1"], "EX-1", vehicleId, "MOVE")
                ],
                new Wes.Wcs.Stacker.Routing.RouteResource[]
                {
                    new("NODE-A", Wes.Wcs.Stacker.Routing.ResourceKind.Node, 4, ["PHYSICAL-NODE-A"]),
                    new("NODE-B", Wes.Wcs.Stacker.Routing.ResourceKind.Node, 4, ["PHYSICAL-NODE-B"]),
                    new("NODE-C", Wes.Wcs.Stacker.Routing.ResourceKind.Node, 4, ["PHYSICAL-NODE-C"]),
                    new("NODE-D", Wes.Wcs.Stacker.Routing.ResourceKind.Node, 4, ["PHYSICAL-NODE-D"]),
                    new(r1, Wes.Wcs.Stacker.Routing.ResourceKind.Corridor, resourceCapacity, ["PHYSICAL-R1"]),
                    new("R2", Wes.Wcs.Stacker.Routing.ResourceKind.Corridor, resourceCapacity, ["PHYSICAL-R2"]),
                    new("X1", Wes.Wcs.Stacker.Routing.ResourceKind.Intersection, resourceCapacity, ["PHYSICAL-X1"])
                }.Concat(r1b is null ? [] : [new(r1b, Wes.Wcs.Stacker.Routing.ResourceKind.Corridor, resourceCapacity, ["PHYSICAL-R1"])]).ToImmutableArray(),
                [
                    new("PHYSICAL-NODE-A", 4, true, "GEOMETRY-1", "DEVICE-1"),
                    new("PHYSICAL-NODE-B", 4, true, "GEOMETRY-1", "DEVICE-1"),
                    new("PHYSICAL-NODE-C", 4, true, "GEOMETRY-1", "DEVICE-1"),
                    new("PHYSICAL-NODE-D", 4, true, "GEOMETRY-1", "DEVICE-1"),
                    new("PHYSICAL-R1", resourceCapacity, opposingSharing, "GEOMETRY-1", vehicleId),
                    new("PHYSICAL-R2", resourceCapacity, opposingSharing, "GEOMETRY-1", vehicleId),
                    new("PHYSICAL-X1", resourceCapacity, opposingSharing, "GEOMETRY-1", vehicleId)
                ],
                [vehicleId]);
            var topology = Wes.Wcs.Stacker.Routing.Topology.Create(definition);
            var snapshot = new Wes.Wcs.Stacker.Routing.StackerSnapshot(
                vehicleId, PackId, "AISLE-1", version, "state-1", start,
                Wes.Wcs.Stacker.Routing.TravelDirection.Forward, 0, ["cap-basic"],
                [Wes.Wcs.Stacker.Routing.TravelDirection.Forward, Wes.Wcs.Stacker.Routing.TravelDirection.Reverse], "fixture-source",
                now, 1, 1, Wes.Wcs.Stacker.Routing.SnapshotQuality.Trusted);
            var input = new Wes.Wcs.Stacker.Routing.PlanRequest($"decision-{taskId}", taskId, "leg-1", "goal-1",
                start, goal, snapshot, now, TimeSpan.FromMinutes(5), "fixture-source", 1, 1, [], []);
            var plan = Wes.Wcs.Stacker.Routing.DijkstraPlanner.Plan(topology, input);
            return Candidate.From(topology, plan, "leg-1", taskId, vehicleId);
        }

        internal override async Task<Outcome> Grant(object owner, Guid operation, Guid request, long epoch, Candidate candidate,
            ImmutableArray<Window> windows, ImmutableArray<object>? lineage = null, bool compatibleContinue = false)
        {
            var result = await ((Wes.Wcs.Stacker.Routing.Persistence.RouteReservationOwner)owner).GrantAsync(
                operation, request, epoch, candidate.LegId,
                (Wes.Wcs.Stacker.Routing.Topology)candidate.Topology,
                (Wes.Wcs.Stacker.Routing.RoutePlan)candidate.Plan,
                windows.Select(window => window.ToStacker()).ToImmutableArray(),
                (lineage ?? []).Cast<Wes.Wcs.Stacker.Routing.ResourceLineage>().ToImmutableArray(),
                compatibleContinue);
            return Outcome.From(result);
        }

        internal override async Task<Outcome> Release(object owner, Guid operation, long epoch, Guid tokenId, OwnerIdentity identity) =>
            Outcome.From(await ((Wes.Wcs.Stacker.Routing.Persistence.RouteReservationOwner)owner).ReleaseAsync(
                operation, epoch, tokenId, identity.ToStacker()));

        internal override async Task<Outcome> Protect(object owner, Guid operation, long epoch, Guid tokenId, OwnerIdentity identity, string evidenceId) =>
            Outcome.From(await ((Wes.Wcs.Stacker.Routing.Persistence.RouteReservationOwner)owner).ProtectUnknownAsync(
                operation, epoch, tokenId, identity.ToStacker(), evidenceId));

        internal override async Task<Outcome> CompleteRecovery(object owner, Guid operation, long epoch) =>
            Outcome.From(await ((Wes.Wcs.Stacker.Routing.Persistence.RouteReservationOwner)owner).CompleteRecoveryAsync(operation, epoch));

        internal override ImmutableArray<object> Lineage(bool renamed)
        {
            string NewId(string id) => renamed && id == "R1" ? "R1-RENAMED" : id;
            return new[]
            {
                new Wes.Wcs.Stacker.Routing.ResourceLineage(["NODE-A"], ["NODE-A"]),
                new Wes.Wcs.Stacker.Routing.ResourceLineage(["NODE-B"], ["NODE-B"]),
                new Wes.Wcs.Stacker.Routing.ResourceLineage(["NODE-C"], ["NODE-C"]),
                new Wes.Wcs.Stacker.Routing.ResourceLineage(["NODE-D"], ["NODE-D"]),
                new Wes.Wcs.Stacker.Routing.ResourceLineage(["R1"], [NewId("R1")]),
                new Wes.Wcs.Stacker.Routing.ResourceLineage(["R2"], ["R2"]),
                new Wes.Wcs.Stacker.Routing.ResourceLineage(["X1"], ["X1"])
            }.Cast<object>().ToImmutableArray();
        }

        internal override async Task<State> Read(DbContext database)
        {
            var db = (Wes.Wcs.Stacker.Routing.Persistence.RouteReservationDbContext)database;
            var grants = await db.Grants.AsNoTracking().Select(row => new GrantRow(
                row.TokenId, row.TaskId, row.LegId, row.VehicleId, row.MapVersionId, row.MapHash, row.Epoch, row.Status)).ToArrayAsync();
            var authority = await db.Authorities.AsNoTracking().SingleOrDefaultAsync();
            return new(await db.Grants.CountAsync(), await db.Occurrences.CountAsync(), await db.OperationReceipts.CountAsync(),
                await db.Audits.CountAsync(), await db.Maps.CountAsync(), await db.Grants.Select(row => row.Status).ToArrayAsync(),
                await db.Audits.Select(row => row.Action).ToArrayAsync(), grants,
                authority is null ? null : new AuthorityRow(authority.Epoch, authority.WriterId, authority.LeaseExpiresUtcTicks,
                    authority.RecoveryRequired, authority.Ready), await db.Protections.CountAsync());
        }

        internal override async Task DeleteTenantRows(DbContext database, Guid tenant)
        {
            var db = (Wes.Wcs.Stacker.Routing.Persistence.RouteReservationDbContext)database;
            var bytes = tenant.ToByteArray();
            await db.Database.ExecuteSqlRawAsync("DELETE FROM stk_route_protections WHERE TenantId = {0}", [bytes]);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM stk_route_occurrences WHERE TenantId = {0}", [bytes]);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM stk_route_audits WHERE TenantId = {0}", [bytes]);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM stk_route_operation_receipts WHERE TenantId = {0}", [bytes]);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM stk_route_grants WHERE TenantId = {0}", [bytes]);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM stk_route_maps WHERE TenantId = {0}", [bytes]);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM stk_route_authorities WHERE TenantId = {0}", [bytes]);
        }
    }

    private sealed class FourWayHarness : Harness
    {
        internal override string PackId => "FOURWAY-1";
        internal override string OtherPackId => "FOURWAY-2";
        internal override string AuthorityTable => "fw_route_authorities";

        internal override DbContext Open(string connection, Guid tenant, string pack, IInterceptor[] interceptors)
        {
            var options = new DbContextOptionsBuilder<Wes.Wcs.FourWay.Routing.Persistence.RouteReservationDbContext>()
                .UseMySQL(connection, mysql => mysql.MigrationsHistoryTable("__WesFourWayRouteMigrations"));
            if (interceptors.Length != 0) options.AddInterceptors(interceptors);
            return new Wes.Wcs.FourWay.Routing.Persistence.RouteReservationDbContext(options.Options, tenant, pack);
        }

        internal override object OpenOwner(DbContext database, FixtureConfiguration? config, Guid actor, string writer, TimeProvider clock) =>
            new Wes.Wcs.FourWay.Routing.Persistence.RouteReservationOwner(
                (Wes.Wcs.FourWay.Routing.Persistence.RouteReservationDbContext)database,
                config?.ToFourWay(), actor, writer, clock);

        internal override async Task<Outcome> Acquire(object owner, Guid operation)
        {
            var result = await ((Wes.Wcs.FourWay.Routing.Persistence.RouteReservationOwner)owner).AcquireWriterAsync(operation);
            return Outcome.From(result);
        }

        internal override Candidate BuildCandidate(
            string version, DateTimeOffset now, string taskId = "task-1", string vehicleId = "VEHICLE-1",
            string start = "A", string goal = "B", int resourceCapacity = 1,
            bool opposingSharing = false, bool duplicateDomainReference = false, bool renamedResource = false)
        {
            var r1 = renamedResource ? "R1-RENAMED" : "R1";
            var r1b = duplicateDomainReference ? "R1-ALIAS" : null;
            var r1Refs = r1b is null ? new[] { r1, "R2" } : new[] { r1, r1b, "R2" };
            var definition = new Wes.Wcs.FourWay.Routing.TopologyDefinition(
                version, PackId, Wes.Wcs.FourWay.Routing.PackKind.FourWay, "LAYER-1", "fixture-coordinates", "fixture-cost",
                ["cap-basic"],
                [
                    new("A", PackId, "LAYER-1", false, ["NODE-A"]),
                    new("B", PackId, "LAYER-1", false, ["NODE-B"]),
                    new("C", PackId, "LAYER-1", false, ["NODE-C"]),
                    new("D", PackId, "LAYER-1", false, ["NODE-D"])
                ],
                [
                    new("AB", "A", "B", new(1), resourceCapacity, Wes.Wcs.FourWay.Routing.TravelDirection.Forward, 100,
                        [], r1Refs.ToImmutableArray(), "SEG-1", "MOVE"),
                    new("BA", "B", "A", new(1), resourceCapacity, Wes.Wcs.FourWay.Routing.TravelDirection.Reverse, 100,
                        [], r1Refs.ToImmutableArray(), "SEG-1", "MOVE"),
                    new("CD", "C", "D", new(1), resourceCapacity, Wes.Wcs.FourWay.Routing.TravelDirection.Forward, 100,
                        [], ["R2"], "SEG-1", "MOVE"),
                    new("CB", "C", "B", new(1), resourceCapacity, Wes.Wcs.FourWay.Routing.TravelDirection.Forward, 100,
                        [], ["X1"], "SEG-1", "MOVE"),
                    new("AD", "A", "D", new(1), resourceCapacity, Wes.Wcs.FourWay.Routing.TravelDirection.Forward, 100,
                        [], ["X1"], "SEG-1", "MOVE")
                ],
                new Wes.Wcs.FourWay.Routing.RouteResource[]
                {
                    new("NODE-A", Wes.Wcs.FourWay.Routing.ResourceKind.Node, 4, ["PHYSICAL-NODE-A"]),
                    new("NODE-B", Wes.Wcs.FourWay.Routing.ResourceKind.Node, 4, ["PHYSICAL-NODE-B"]),
                    new("NODE-C", Wes.Wcs.FourWay.Routing.ResourceKind.Node, 4, ["PHYSICAL-NODE-C"]),
                    new("NODE-D", Wes.Wcs.FourWay.Routing.ResourceKind.Node, 4, ["PHYSICAL-NODE-D"]),
                    new(r1, Wes.Wcs.FourWay.Routing.ResourceKind.Corridor, resourceCapacity, ["PHYSICAL-R1"]),
                    new("R2", Wes.Wcs.FourWay.Routing.ResourceKind.Corridor, resourceCapacity, ["PHYSICAL-R2"]),
                    new("X1", Wes.Wcs.FourWay.Routing.ResourceKind.Intersection, resourceCapacity, ["PHYSICAL-X1"])
                }.Concat(r1b is null ? [] : [new(r1b, Wes.Wcs.FourWay.Routing.ResourceKind.Corridor, resourceCapacity, ["PHYSICAL-R1"])]).ToImmutableArray(),
                [
                    new("PHYSICAL-NODE-A", 4, true, "GEOMETRY-1", "DEVICE-1"),
                    new("PHYSICAL-NODE-B", 4, true, "GEOMETRY-1", "DEVICE-1"),
                    new("PHYSICAL-NODE-C", 4, true, "GEOMETRY-1", "DEVICE-1"),
                    new("PHYSICAL-NODE-D", 4, true, "GEOMETRY-1", "DEVICE-1"),
                    new("PHYSICAL-R1", resourceCapacity, opposingSharing, "GEOMETRY-1", vehicleId),
                    new("PHYSICAL-R2", resourceCapacity, opposingSharing, "GEOMETRY-1", vehicleId),
                    new("PHYSICAL-X1", resourceCapacity, opposingSharing, "GEOMETRY-1", vehicleId)
                ]);
            var topology = Wes.Wcs.FourWay.Routing.Topology.Create(definition);
            var snapshot = new Wes.Wcs.FourWay.Routing.VehicleSnapshot(
                vehicleId, PackId, "LAYER-1", version, "state-1", start,
                Wes.Wcs.FourWay.Routing.TravelDirection.Forward, 0, ["cap-basic"],
                [Wes.Wcs.FourWay.Routing.TravelDirection.Forward, Wes.Wcs.FourWay.Routing.TravelDirection.Reverse], "fixture-source",
                now, 1, 1, Wes.Wcs.FourWay.Routing.SnapshotQuality.Trusted);
            var input = new Wes.Wcs.FourWay.Routing.PlanRequest($"decision-{taskId}", taskId, "goal-1", start, goal,
                snapshot, now, TimeSpan.FromMinutes(5), "fixture-source", 1, 1, [], []);
            var plan = Wes.Wcs.FourWay.Routing.DijkstraPlanner.Plan(topology, input);
            return Candidate.From(topology, plan, "leg-1", taskId, vehicleId);
        }

        internal override async Task<Outcome> Grant(object owner, Guid operation, Guid request, long epoch, Candidate candidate,
            ImmutableArray<Window> windows, ImmutableArray<object>? lineage = null, bool compatibleContinue = false)
        {
            var result = await ((Wes.Wcs.FourWay.Routing.Persistence.RouteReservationOwner)owner).GrantAsync(
                operation, request, epoch, candidate.LegId,
                (Wes.Wcs.FourWay.Routing.Topology)candidate.Topology,
                (Wes.Wcs.FourWay.Routing.RoutePlan)candidate.Plan,
                windows.Select(window => window.ToFourWay()).ToImmutableArray(),
                (lineage ?? []).Cast<Wes.Wcs.FourWay.Routing.ResourceLineage>().ToImmutableArray(),
                compatibleContinue);
            return Outcome.From(result);
        }

        internal override async Task<Outcome> Release(object owner, Guid operation, long epoch, Guid tokenId, OwnerIdentity identity) =>
            Outcome.From(await ((Wes.Wcs.FourWay.Routing.Persistence.RouteReservationOwner)owner).ReleaseAsync(
                operation, epoch, tokenId, identity.ToFourWay()));

        internal override async Task<Outcome> Protect(object owner, Guid operation, long epoch, Guid tokenId, OwnerIdentity identity, string evidenceId) =>
            Outcome.From(await ((Wes.Wcs.FourWay.Routing.Persistence.RouteReservationOwner)owner).ProtectUnknownAsync(
                operation, epoch, tokenId, identity.ToFourWay(), evidenceId));

        internal override async Task<Outcome> CompleteRecovery(object owner, Guid operation, long epoch) =>
            Outcome.From(await ((Wes.Wcs.FourWay.Routing.Persistence.RouteReservationOwner)owner).CompleteRecoveryAsync(operation, epoch));

        internal override ImmutableArray<object> Lineage(bool renamed)
        {
            string NewId(string id) => renamed && id == "R1" ? "R1-RENAMED" : id;
            return new[]
            {
                new Wes.Wcs.FourWay.Routing.ResourceLineage(["NODE-A"], ["NODE-A"]),
                new Wes.Wcs.FourWay.Routing.ResourceLineage(["NODE-B"], ["NODE-B"]),
                new Wes.Wcs.FourWay.Routing.ResourceLineage(["NODE-C"], ["NODE-C"]),
                new Wes.Wcs.FourWay.Routing.ResourceLineage(["NODE-D"], ["NODE-D"]),
                new Wes.Wcs.FourWay.Routing.ResourceLineage(["R1"], [NewId("R1")]),
                new Wes.Wcs.FourWay.Routing.ResourceLineage(["R2"], ["R2"]),
                new Wes.Wcs.FourWay.Routing.ResourceLineage(["X1"], ["X1"])
            }.Cast<object>().ToImmutableArray();
        }

        internal override async Task<State> Read(DbContext database)
        {
            var db = (Wes.Wcs.FourWay.Routing.Persistence.RouteReservationDbContext)database;
            var grants = await db.Grants.AsNoTracking().Select(row => new GrantRow(
                row.TokenId, row.TaskId, row.LegId, row.VehicleId, row.MapVersionId, row.MapHash, row.Epoch, row.Status)).ToArrayAsync();
            var authority = await db.Authorities.AsNoTracking().SingleOrDefaultAsync();
            return new(await db.Grants.CountAsync(), await db.Occurrences.CountAsync(), await db.OperationReceipts.CountAsync(),
                await db.Audits.CountAsync(), await db.Maps.CountAsync(), await db.Grants.Select(row => row.Status).ToArrayAsync(),
                await db.Audits.Select(row => row.Action).ToArrayAsync(), grants,
                authority is null ? null : new AuthorityRow(authority.Epoch, authority.WriterId, authority.LeaseExpiresUtcTicks,
                    authority.RecoveryRequired, authority.Ready), await db.Protections.CountAsync());
        }

        internal override async Task DeleteTenantRows(DbContext database, Guid tenant)
        {
            var db = (Wes.Wcs.FourWay.Routing.Persistence.RouteReservationDbContext)database;
            var bytes = tenant.ToByteArray();
            await db.Database.ExecuteSqlRawAsync("DELETE FROM fw_route_protections WHERE TenantId = {0}", [bytes]);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM fw_route_occurrences WHERE TenantId = {0}", [bytes]);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM fw_route_audits WHERE TenantId = {0}", [bytes]);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM fw_route_operation_receipts WHERE TenantId = {0}", [bytes]);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM fw_route_grants WHERE TenantId = {0}", [bytes]);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM fw_route_maps WHERE TenantId = {0}", [bytes]);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM fw_route_authorities WHERE TenantId = {0}", [bytes]);
        }
    }

    private sealed record FixtureConfiguration(bool Enabled, bool IsVirtual, TimeSpan LeaseDuration, TimeSpan Buffer,
        bool AllowCompatibleContinue = false, string FixtureId = "t18-reservation-fixture", string FixtureVersion = "1")
    {
        internal Wes.Wcs.Stacker.Routing.Persistence.VirtualReservationConfiguration ToStacker() =>
            new(Enabled, IsVirtual, LeaseDuration, Buffer, FixtureId, FixtureVersion, AllowCompatibleContinue);
        internal Wes.Wcs.FourWay.Routing.Persistence.VirtualReservationConfiguration ToFourWay() =>
            new(Enabled, IsVirtual, LeaseDuration, Buffer, FixtureId, FixtureVersion, AllowCompatibleContinue);
    }

    private sealed record Candidate(object Topology, object Plan, string LegId, string TaskId, string VehicleId, int OccurrenceCount)
    {
        internal static Candidate From(object topology, object plan, string legId, string taskId, string vehicleId) => plan switch
        {
            Wes.Wcs.Stacker.Routing.RoutePlan value => new(topology, plan, legId, taskId, vehicleId, value.Resources.Length),
            Wes.Wcs.FourWay.Routing.RoutePlan value => new(topology, plan, legId, taskId, vehicleId, value.Resources.Length),
            _ => throw new ArgumentOutOfRangeException(nameof(plan))
        };

        internal ImmutableArray<Window> Windows(DateTimeOffset start, DateTimeOffset end) =>
            Enumerable.Range(0, OccurrenceCount).Select(index => new Window(index, start, end)).ToImmutableArray();

        internal OwnerIdentity Owner => new(TaskId, LegId, VehicleId);

        internal Candidate WithoutResources() => this with
        {
            Plan = Plan switch
            {
                Wes.Wcs.Stacker.Routing.RoutePlan value => value with { Resources = [] },
                Wes.Wcs.FourWay.Routing.RoutePlan value => value with { Resources = [] },
                _ => throw new ArgumentOutOfRangeException(nameof(Plan))
            }
        };
    }

    private sealed record Window(int Index, DateTimeOffset Start, DateTimeOffset End)
    {
        internal Wes.Wcs.Stacker.Routing.Persistence.ReservationWindow ToStacker() => new(Index, Start, End);
        internal Wes.Wcs.FourWay.Routing.Persistence.ReservationWindow ToFourWay() => new(Index, Start, End);
    }

    private sealed record Outcome(string Decision, Guid? TokenId, long? Epoch, string? Status, string? Failure)
    {
        internal static Outcome From(Wes.Wcs.Stacker.Routing.Persistence.RouteReservationResult result) =>
            new(result.Decision.ToString(), result.TokenId, result.Epoch, result.Status, result.Failure);
        internal static Outcome From(Wes.Wcs.FourWay.Routing.Persistence.RouteReservationResult result) =>
            new(result.Decision.ToString(), result.TokenId, result.Epoch, result.Status, result.Failure);
    }

    private sealed record State(int Grants, int Occurrences, int Receipts, int Audits, int Maps, string[] Statuses,
        string[] Actions, GrantRow[] GrantRows, AuthorityRow? Authority, int Protections);
    private sealed record GrantRow(Guid TokenId, string TaskId, string LegId, string VehicleId, string MapVersionId,
        string MapHash, long Epoch, string Status);
    private sealed record AuthorityRow(long Epoch, string? WriterId, long? LeaseExpiresUtcTicks, bool RecoveryRequired, bool Ready);
    private sealed record OwnerIdentity(string TaskId, string LegId, string VehicleId)
    {
        internal Wes.Wcs.Stacker.Routing.Persistence.RouteOwnerIdentity ToStacker() => new(TaskId, LegId, VehicleId);
        internal Wes.Wcs.FourWay.Routing.Persistence.RouteOwnerIdentity ToFourWay() => new(TaskId, LegId, VehicleId);
    }

    private sealed class ControlledTimeProvider(DateTimeOffset current) : TimeProvider
    {
        private DateTimeOffset _current = current;
        public override DateTimeOffset GetUtcNow() => _current;
        internal void Advance(TimeSpan amount) => _current = _current.Add(amount);
    }

    private sealed class ThrowAfterSaveInterceptor : SaveChangesInterceptor
    {
        private int _thrown;

        public override ValueTask<int> SavedChangesAsync(
            SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _thrown, 1) == 0) throw new InjectedAfterSaveException();
            return ValueTask.FromResult(result);
        }
    }

    private sealed class InjectedAfterSaveException : Exception;
}
