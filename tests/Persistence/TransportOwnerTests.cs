using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Wes.Orchestration.Domain.Transport;
using Wes.Orchestration.Infrastructure.Persistence;
using Xunit;

namespace Wes.Persistence.Tests;

[Collection("PlatformPersistence")]
[Trait("Provider", "MySQL")]
public sealed partial class TransportOwnerTests : IAsyncLifetime
{
    private readonly HashSet<Guid> _tenants = [];
    private readonly Guid _tenant = Guid.NewGuid();
    private readonly Guid _otherTenant = Guid.NewGuid();
    private readonly Guid _actor = Guid.NewGuid();
    private string _connection = "";
    private bool _ready;

    public async Task InitializeAsync()
    {
        _connection = MySqlTestConnection.LoadAuthorizedTestConnection();
        await using var database = Open(_tenant);
        await database.Database.MigrateAsync();
        _ready = true;
    }

    [Fact]
    [Trait("CaseId", "TC-T15-DURABLE-01")]
    public async Task ReadAfterOwnerRestartReplaysDomainAndRetainsOriginalHandoverAndCommandIdentity()
    {
        var plan = CrossPackPlan();
        var created = await CreateAsync(_tenant, plan);
        Assert.Equal(TransportCommandDecision.Created, created.Decision);
        var original = await ReadAsync(_tenant, "transport-1");
        var token = Assert.Single(original!.Handovers).Identity;

        TransportCommandResult<ExecutionIdentity> dispatch;
        await using (var database = Open(_tenant))
        {
            dispatch = await new TransportOwner(database, _actor).DispatchAsync(
                Guid.NewGuid(), "transport-1", 0, original.Version, "pack-command-original");
        }

        Assert.Equal(TransportCommandDecision.Applied, dispatch.Decision);
        var restarted = await ReadAsync(_tenant, "transport-1");
        Assert.Equal(original.Version + 1, restarted!.Version);
        Assert.Equal(token, Assert.Single(restarted.Handovers).Identity);
        Assert.Equal(dispatch.Value, restarted.Legs[0].Identity);
        await using var verify = Open(_tenant);
        var pending = Assert.Single(await verify.Outbox.ToListAsync());
        Assert.Equal(("PackDispatch", "pack-command-original", "Pending"), (pending.MessageKind, pending.MessageId, pending.State));
        Assert.Equal(dispatch.Value, System.Text.Json.JsonSerializer.Deserialize<PackDispatchMessage>(pending.PayloadJson,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!.Identity);
        Assert.Equal(1, await verify.Journal.CountAsync());
    }

    [Fact]
    [Trait("CaseId", "TC-T15-DURABLE-01")]
    public async Task MalformedPersistedJournalFailsReconstructionInsteadOfReturningAHealthyOrder()
    {
        await CreateAsync(_tenant, DirectPlan());
        await using (var database = Open(_tenant))
            await new TransportOwner(database, _actor).DispatchAsync(Guid.NewGuid(), "transport-1", 0, 1, "command");

        await using (var corrupt = Open(_tenant))
        {
            var affected = await corrupt.Database.ExecuteSqlRawAsync(
                "UPDATE bus_transport_journal SET Kind = {0} WHERE TenantId = {1} AND TransportId = {2}",
                ["Unrecognized", _tenant.ToByteArray(), "transport-1"]);
            Assert.Equal(1, affected);
        }

        await using var verify = Open(_tenant);
        await Assert.ThrowsAsync<InvalidDataException>(() => new TransportOwner(verify, _actor).ReadAsync("transport-1"));
    }

    [Fact]
    [Trait("CaseId", "TC-T15-DURABLE-02")]
    public async Task PermanentOperationReplayReturnsOriginalResultAndChangedBindingConflicts()
    {
        var operation = Guid.NewGuid();
        var intent = Guid.NewGuid();
        var execution = Guid.NewGuid();
        var created = await CreateAsync(_tenant, TransportPlanner.Plan("A", "B", [new PackCoverage("pack", 1, ["A", "B"])], []),
            operation, intent, execution);
        await using (var database = Open(_tenant))
        {
            var dispatch = await new TransportOwner(database, _actor).DispatchAsync(
                Guid.NewGuid(), "transport-1", 0, created.Value!.Version, "command-1");
            Assert.Equal(TransportCommandDecision.Applied, dispatch.Decision);
        }

        var replay = await CreateAsync(_tenant, TransportPlanner.Plan("A", "B", [new PackCoverage("pack", 1, ["A", "B"])], []),
            operation, intent, execution);
        Assert.Equal(TransportCommandDecision.Replayed, replay.Decision);
        Assert.Equal(created.Value, replay.Value);

        var mismatch = await CreateAsync(_tenant, TransportPlanner.Plan("A", "B", [new PackCoverage("pack", 2, ["A", "B"])], []),
            operation, intent, execution);
        Assert.Equal(TransportCommandDecision.Conflict, mismatch.Decision);
        Assert.Equal(TransportOwnerFailure.OperationIdentityMismatch, mismatch.Failure);

        await using var otherActorDatabase = Open(_tenant);
        var otherActor = new TransportOwner(otherActorDatabase, Guid.NewGuid());
        var actorMismatch = await otherActor.CreateAsync(operation, intent, execution, "transport-1", "container-1",
            "completion-1", TransportPlanner.Plan("A", "B", [new PackCoverage("pack", 1, ["A", "B"])], []));
        Assert.Equal(TransportCommandDecision.Conflict, actorMismatch.Decision);
        await using var verify = Open(_tenant);
        Assert.Equal(2, await verify.OperationReceipts.CountAsync());
        Assert.Equal(2, await verify.Audits.CountAsync());
        Assert.Single(await verify.Outbox.ToListAsync());
    }

    [Fact]
    [Trait("CaseId", "TC-T15-DURABLE-03")]
    public async Task TenantIntentExecutionAndContainerExclusionAreIndependentAndEnforced()
    {
        var intent = Guid.NewGuid();
        var execution = Guid.NewGuid();
        var first = await CreateAsync(_tenant, DirectPlan(), Guid.NewGuid(), intent, execution, "transport-a", "container-a");
        Assert.Equal(TransportCommandDecision.Created, first.Decision);

        var changedIntent = await CreateAsync(_tenant, DirectPlan(), Guid.NewGuid(), Guid.NewGuid(), execution, "transport-b", "container-b");
        Assert.Equal(TransportCommandDecision.Conflict, changedIntent.Decision);
        Assert.Equal(TransportOwnerFailure.ExecutionAlreadyExists, changedIntent.Failure);
        var changedExecution = await CreateAsync(_tenant, DirectPlan(), Guid.NewGuid(), intent, Guid.NewGuid(), "transport-intent-conflict", "container-intent-conflict");
        Assert.Equal(TransportCommandDecision.Conflict, changedExecution.Decision);
        Assert.Equal(TransportOwnerFailure.IntentAlreadyExists, changedExecution.Failure);

        var heldContainer = await CreateAsync(_tenant, DirectPlan(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "transport-c", "container-a");
        Assert.Equal(TransportCommandDecision.Conflict, heldContainer.Decision);
        Assert.Equal(TransportOwnerFailure.ContainerProtected, heldContainer.Failure);

        var isolated = await CreateAsync(_otherTenant, DirectPlan(), Guid.NewGuid(), intent, execution, "transport-a", "container-a");
        Assert.Equal(TransportCommandDecision.Created, isolated.Decision);
        Assert.NotNull(await ReadAsync(_tenant, "transport-a"));
        Assert.NotNull(await ReadAsync(_otherTenant, "transport-a"));

        await using var verify = Open(_tenant);
        Assert.Single(await verify.Orders.ToListAsync());
        Assert.Single(await verify.ContainerClaims.ToListAsync());
    }

    [Fact]
    [Trait("CaseId", "TC-T15-DURABLE-03")]
    public async Task FailedExecutionRetainsContainerAndIdentifierLengthsAreExplicitlyBounded()
    {
        await using (var database = Open(_tenant))
        {
            var owner = new TransportOwner(database, _actor);
            await Assert.ThrowsAsync<ArgumentException>(() => owner.CreateAsync(
                Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new string('t', 129), "container", "completion", DirectPlan()));
        }

        var exactTransportId = new string('t', 128);
        var exactContainerId = new string('c', 128);
        await using (var database = Open(_tenant))
        {
            var owner = new TransportOwner(database, _actor);
            Assert.Equal(TransportCommandDecision.Created, (await owner.CreateAsync(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
                exactTransportId, exactContainerId, new string('d', 128), DirectPlan())).Decision);
            var dispatch = await owner.DispatchAsync(Guid.NewGuid(), exactTransportId, 0, 1, "failed-command");
            var failed = await owner.ApplyFactAsync(Guid.NewGuid(), exactTransportId,
                new(dispatch.Value!, LegFactKind.Failed, "execution-failed"), 2);
            Assert.Equal(TransportCommandDecision.Applied, failed.Decision);
            Assert.Equal(TransportStatus.Failed, (await owner.ReadAsync(exactTransportId))!.State);
            Assert.Single(await database.ContainerClaims.ToListAsync());
        }

        var other = await CreateAsync(_tenant, DirectPlan(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            "cannot-reuse-failed", exactContainerId);
        Assert.Equal(TransportOwnerFailure.ContainerProtected, other.Failure);
    }

    [Fact]
    [Trait("CaseId", "TC-T15-DURABLE-04")]
    public async Task OverlappingCompetingCreatesHaveOneClaimWinnerAndNoCrossTenantLeak()
    {
        var barrier = new TwoPartyBarrier();
        var interceptor = new OwnerLockBarrierInterceptor(barrier);
        var firstTenant = Guid.NewGuid();
        var results = await Task.WhenAll(
            CreateWithInterceptorAsync(firstTenant, "transport-race-a", "shared-container", interceptor),
            CreateWithInterceptorAsync(firstTenant, "transport-race-b", "shared-container", interceptor));

        Assert.Single(results, item => item.Decision == TransportCommandDecision.Created);
        Assert.Single(results, item => item.Decision == TransportCommandDecision.Conflict);
        Assert.Single(results, item => item.Failure == TransportOwnerFailure.ContainerProtected);
        await using var verify = Open(firstTenant);
        Assert.Single(await verify.Orders.ToListAsync());
        Assert.Single(await verify.ContainerClaims.ToListAsync());
        Assert.Single(await verify.OperationReceipts.ToListAsync());
        Assert.Single(await verify.Audits.ToListAsync());
    }

    [Fact]
    [Trait("CaseId", "TC-T15-DURABLE-04")]
    public async Task OverlappingSameExecutionCreatesHaveOnePermanentIdentityWinner()
    {
        var barrier = new TwoPartyBarrier();
        var interceptor = new OwnerLockBarrierInterceptor(barrier);
        var executionId = Guid.NewGuid();
        var results = await Task.WhenAll(
            CreateWithIdentityInterceptorAsync("execution-race-a", "execution-container-a", Guid.NewGuid(), executionId, interceptor),
            CreateWithIdentityInterceptorAsync("execution-race-b", "execution-container-b", Guid.NewGuid(), executionId, interceptor));

        Assert.Single(results, item => item.Decision == TransportCommandDecision.Created);
        Assert.Single(results, item => item.Decision == TransportCommandDecision.Conflict);
        Assert.Single(results, item => item.Failure == TransportOwnerFailure.ExecutionAlreadyExists);
        await using var verify = Open(_tenant);
        Assert.Single(await verify.Orders.ToListAsync());
        Assert.Single(await verify.OperationReceipts.ToListAsync());
        Assert.Single(await verify.Audits.ToListAsync());
    }

    [Fact]
    [Trait("CaseId", "TC-T15-DURABLE-04")]
    public async Task OverlappingSameVersionDispatchesProduceOneJournalAndOnePendingPackCommand()
    {
        await CreateAsync(_tenant, DirectPlan());
        var barrier = new TwoPartyBarrier();
        var interceptor = new OwnerLockBarrierInterceptor(barrier);
        var results = await Task.WhenAll(
            DispatchWithInterceptorAsync("command-race-a", interceptor),
            DispatchWithInterceptorAsync("command-race-b", interceptor));

        Assert.Single(results, item => item.Decision == TransportCommandDecision.Applied);
        Assert.Single(results, item => item.Decision == TransportCommandDecision.Invalid);
        await using var verify = Open(_tenant);
        Assert.Equal(1, await verify.Journal.CountAsync());
        Assert.Equal(1, await verify.Outbox.CountAsync(item => item.MessageKind == "PackDispatch" && item.State == "Pending"));
        Assert.Equal(2, await verify.OperationReceipts.CountAsync());
        Assert.Equal(2, await verify.Audits.CountAsync());
    }

    [Fact]
    [Trait("CaseId", "TC-T15-DURABLE-04")]
    public async Task OverlappingDifferentFactsAtSameVersionHaveOneWinnerAndOneVersionAdvance()
    {
        await CreateAsync(_tenant, DirectPlan());
        ExecutionIdentity identity;
        await using (var database = Open(_tenant))
            identity = (await new TransportOwner(database, _actor).DispatchAsync(Guid.NewGuid(), "transport-1", 0, 1, "fact-race-command")).Value!;

        var barrier = new TwoPartyBarrier();
        var interceptor = new OwnerLockBarrierInterceptor(barrier);
        var results = await Task.WhenAll(
            ApplyFactWithInterceptorAsync(identity, LegFactKind.Accepted, "fact-race-a", interceptor),
            ApplyFactWithInterceptorAsync(identity, LegFactKind.Unknown, "fact-race-b", interceptor));

        Assert.Single(results, item => item.Decision == TransportCommandDecision.Applied);
        Assert.Single(results, item => item.Decision == TransportCommandDecision.Invalid);
        var order = await ReadAsync(_tenant, "transport-1");
        Assert.Equal(3, order!.Version);
        Assert.Contains(order.Legs[0].Status, new[] { ExecutionLegStatus.Accepted, ExecutionLegStatus.Unknown });
        await using var verify = Open(_tenant);
        Assert.Equal(2, await verify.Journal.CountAsync());
        Assert.Equal(1, await verify.Outbox.CountAsync(item => item.MessageKind == "PackDispatch"));
        Assert.Equal(3, await verify.OperationReceipts.CountAsync());
        Assert.Equal(3, await verify.Audits.CountAsync());
    }

    [Fact]
    [Trait("CaseId", "TC-T15-DURABLE-05")]
    public async Task UnknownAndPendingSynchronizationProtectContainerUntilFinalWmsAcknowledgement()
    {
        await CreateAsync(_tenant, DirectPlan());
        ExecutionIdentity dispatchIdentity;
        await using (var database = Open(_tenant))
        {
            var result = await new TransportOwner(database, _actor).DispatchAsync(Guid.NewGuid(), "transport-1", 0, 1, "uncertain-command");
            dispatchIdentity = result.Value!;
            var unknown = await new TransportOwner(database, _actor).ApplyFactAsync(Guid.NewGuid(), "transport-1",
                new(dispatchIdentity, LegFactKind.Unknown, "result-unknown"), 2);
            Assert.Equal(TransportCommandDecision.Applied, unknown.Decision);
        }

        var unknownContainer = await CreateAsync(_tenant, DirectPlan(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            "blocked-by-unknown", "container-1");
        Assert.Equal(TransportOwnerFailure.ContainerProtected, unknownContainer.Failure);
        Assert.Equal(CustodyKind.Unknown, (await ReadAsync(_tenant, "transport-1"))!.Custody.Kind);

        await using (var database = Open(_otherTenant))
        {
            var isolatedOrder = await new TransportOwner(database, _actor).CreateAsync(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
                "isolated-order", "container-1", "completion-other", DirectPlan());
            Assert.Equal(TransportCommandDecision.Created, isolatedOrder.Decision);
        }

        await using (var cleanup = Open(_tenant))
        {
            var context = new TransportOwner(cleanup, _actor);
            var accept = await context.ApplyFactAsync(Guid.NewGuid(), "transport-1",
                new(dispatchIdentity, LegFactKind.Accepted, "accept-after-query"), 3);
            Assert.Equal(TransportCommandDecision.Applied, accept.Decision);
            var completed = await context.ApplyFactAsync(Guid.NewGuid(), "transport-1",
                new(dispatchIdentity, LegFactKind.Completed, "complete-final"), 4);
            Assert.Equal(TransportCommandDecision.Applied, completed.Decision);
            Assert.Equal(WmsSynchronizationStatus.Pending, (await ReadAsync(_tenant, "transport-1"))!.WmsSynchronization);
            Assert.Equal(2, await cleanup.Outbox.CountAsync());
            Assert.Equal(1, await cleanup.Outbox.CountAsync(item => item.MessageKind == "WmsCompletion" && item.State == "Pending"));
        }

        var stillProtected = await CreateAsync(_tenant, DirectPlan(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            "blocked-by-pending-sync", "container-1");
        Assert.Equal(TransportOwnerFailure.ContainerProtected, stillProtected.Failure);
        await using (var database = Open(_tenant))
        {
            var owner = new TransportOwner(database, _actor);
            var current = await owner.ReadAsync("transport-1");
            var acknowledged = await owner.AcknowledgeSynchronizationAsync(Guid.NewGuid(), "transport-1", "completion-1", current!.Version);
            Assert.Equal(TransportCommandDecision.Applied, acknowledged.Decision);
            Assert.Equal(0, await database.ContainerClaims.CountAsync());
        }

        var released = await CreateAsync(_tenant, DirectPlan(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            "after-sync", "container-1");
        Assert.Equal(TransportCommandDecision.Created, released.Decision);
        Assert.Equal(WmsSynchronizationStatus.Synchronized, (await ReadAsync(_tenant, "transport-1"))!.WmsSynchronization);
    }

    [Fact]
    [Trait("CaseId", "TC-T15-DURABLE-06")]
    public async Task SafeNeverDispatchedCancelReleasesButPartialPhysicalMovementNeverDoes()
    {
        await CreateAsync(_tenant, CrossPackPlan());
        await using (var database = Open(_tenant))
        {
            var owner = new TransportOwner(database, _actor);
            var cancelled = await owner.CancelAsync(Guid.NewGuid(), "transport-1", 1);
            Assert.Equal(TransportCommandDecision.Applied, cancelled.Decision);
            Assert.Equal(0, await database.ContainerClaims.CountAsync());
        }

        var newTenant = Guid.NewGuid();
        await CreateAsync(newTenant, CrossPackPlan());
        await using (var database = Open(newTenant))
        {
            var owner = new TransportOwner(database, _actor);
            var dispatched = await owner.DispatchAsync(Guid.NewGuid(), "transport-1", 0, 1, "source-command");
            var accepted = await owner.ApplyFactAsync(Guid.NewGuid(), "transport-1", new(dispatched.Value!, LegFactKind.Accepted, "accepted"), 2);
            var completed = await owner.ApplyFactAsync(Guid.NewGuid(), "transport-1", new(dispatched.Value!, LegFactKind.Completed, "source-completed"), accepted.Value!.Version);
            var order = await owner.ReadAsync("transport-1");
            Assert.Equal(CustodyKind.Unknown, order!.Custody.Kind);
            await owner.AcceptHandoverAsync(Guid.NewGuid(), "transport-1", order.Handovers[0].Identity, "container-1",
                "destination-accepted", completed.Value!.Version);
            order = await owner.ReadAsync("transport-1");
            var cancel = await owner.CancelAsync(Guid.NewGuid(), "transport-1", order!.Version);
            Assert.Equal(TransportCommandDecision.Applied, cancel.Decision);
            Assert.Equal(CustodyKind.AtPack, (await owner.ReadAsync("transport-1"))!.Custody.Kind);
            Assert.Single(await database.ContainerClaims.ToListAsync());
        }

        var held = await CreateAsync(newTenant, CrossPackPlan(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            "second-order", "container-1");
        Assert.Equal(TransportOwnerFailure.ContainerProtected, held.Failure);
        Assert.Equal(TransportStatus.Cancelled, (await ReadAsync(newTenant, "transport-1"))!.State);
    }

    [Fact]
    [Trait("CaseId", "TC-T15-DURABLE-09")]
    public async Task MySqlSchemaUsesBinaryGuidsAndExactIdentityCollations()
    {
        await using var database = Open(_tenant);
        var connection = database.Database.GetDbConnection();
        await connection.OpenAsync();
        try
        {
            Assert.Equal(("binary(16)", null), await ReadColumnMetadataAsync(connection, "bus_transport_orders", "TenantId"));
            Assert.Equal(("varchar(128)", "utf8mb4_bin"), await ReadColumnMetadataAsync(connection, "bus_transport_orders", "TransportId"));
            Assert.Equal(("varchar(24)", "ascii_bin"), await ReadColumnMetadataAsync(connection, "bus_transport_outbox", "MessageKind"));
        }
        finally
        {
            await connection.CloseAsync();
        }
    }

    [Theory]
    [InlineData("SaveChanges")]
    [InlineData("SaveChangesBool")]
    [InlineData("SaveChangesAsync")]
    [InlineData("SaveChangesAsyncBool")]
    [Trait("CaseId", "TC-T15-DURABLE-07")]
    public async Task JournalHistoryIsImmutableAcrossEverySaveChangesOverload(string overload)
    {
        await CreateAsync(_tenant, DirectPlan());
        await using (var database = Open(_tenant))
        {
            await new TransportOwner(database, _actor).DispatchAsync(Guid.NewGuid(), "transport-1", 0, 1, "command");
        }

        await using var verify = Open(_tenant);
        var journal = await verify.Journal.SingleAsync();
        journal.Kind = "Forged";
        switch (overload)
        {
            case "SaveChanges":
                Assert.Throws<InvalidOperationException>(() => verify.SaveChanges());
                break;
            case "SaveChangesBool":
                Assert.Throws<InvalidOperationException>(() => verify.SaveChanges(acceptAllChangesOnSuccess: false));
                break;
            case "SaveChangesAsync":
                await Assert.ThrowsAsync<InvalidOperationException>(() => verify.SaveChangesAsync());
                break;
            default:
                await Assert.ThrowsAsync<InvalidOperationException>(() => verify.SaveChangesAsync(acceptAllChangesOnSuccess: false));
                break;
        }
    }

    [Fact]
    [Trait("CaseId", "TC-T15-DURABLE-07")]
    public async Task SaveChangesGuardRejectsForgedCancellationThatReleasesADispatchedContainer()
    {
        await CreateAsync(_tenant, DirectPlan());
        await using (var database = Open(_tenant))
            await new TransportOwner(database, _actor).DispatchAsync(Guid.NewGuid(), "transport-1", 0, 1, "dispatched-command");

        await using var verify = Open(_tenant);
        var claim = await verify.ContainerClaims.SingleAsync();
        verify.ContainerClaims.Remove(claim);
        verify.Journal.Add(new TransportJournalEntity
        {
            TenantId = _tenant,
            TransportId = "transport-1",
            Sequence = 2,
            Kind = "Cancel",
            ExpectedVersion = 2,
            ResultVersion = 3,
            OperationId = Guid.NewGuid(),
            PayloadJson = "{}",
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => verify.SaveChangesAsync());
    }

    [Fact]
    [Trait("CaseId", "TC-T15-DURABLE-08")]
    public async Task DirtyAndAmbientScopesCannotEnterTransportOwnerWrites()
    {
        await using var database = Open(_tenant);
        var owner = new TransportOwner(database, _actor);
        database.Audits.Add(new TransportAuditEntity
        {
            TenantId = _tenant,
            Id = Guid.NewGuid(),
            OperationId = Guid.NewGuid(),
            ActorId = _actor,
            Action = "Create",
            TargetId = "dirty",
            BodyJson = "{}",
            CreatedAtUtcTicks = DateTimeOffset.UtcNow.UtcTicks,
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => owner.CreateAsync(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "dirty-order", "dirty-container", "dirty-completion", DirectPlan()));

        database.ChangeTracker.Clear();
        using var ambient = new System.Transactions.TransactionScope(System.Transactions.TransactionScopeAsyncFlowOption.Enabled);
        await Assert.ThrowsAsync<InvalidOperationException>(() => owner.CreateAsync(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "ambient-order", "ambient-container", "ambient-completion", DirectPlan()));
    }

    [Fact]
    [Trait("CaseId", "TC-T15-DURABLE-09")]
    public async Task SaveChangesGuardRejectsUnlinkedOperationFacts()
    {
        await using (var auditOnly = Open(_tenant))
        {
            auditOnly.Audits.Add(new TransportAuditEntity
            {
                TenantId = _tenant,
                Id = Guid.NewGuid(),
                OperationId = Guid.NewGuid(),
                ActorId = _actor,
                Action = "Create",
                TargetId = "transport-1",
                BodyJson = "{}",
                CreatedAtUtcTicks = DateTimeOffset.UtcNow.UtcTicks,
            });
            await Assert.ThrowsAsync<InvalidOperationException>(() => auditOnly.SaveChangesAsync());
        }

        await using (var outboxOnly = Open(_tenant))
        {
            outboxOnly.Outbox.Add(new TransportOutboxEntity
            {
                TenantId = _tenant,
                OperationId = Guid.NewGuid(),
                MessageKind = "PackDispatch",
                MessageId = "command-1",
                TransportId = "transport-1",
                PayloadJson = "{}",
            });
            await Assert.ThrowsAsync<InvalidOperationException>(() => outboxOnly.SaveChangesAsync());
        }

        await using var receiptOnly = Open(_tenant);
        receiptOnly.OperationReceipts.Add(new TransportOperationReceiptEntity
        {
            TenantId = _tenant,
            OperationId = Guid.NewGuid(),
            ActorId = _actor,
            Action = "Create",
            TargetId = "transport-1",
            BodyJson = "{}",
            ResultJson = "{}",
            CreatedAtUtcTicks = DateTimeOffset.UtcNow.UtcTicks,
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => receiptOnly.SaveChangesAsync());
    }

    [Fact]
    [Trait("CaseId", "TC-T15-DURABLE-08")]
    public async Task SaveFailureRollsBackOrderClaimReceiptAuditJournalAndOutboxTogether()
    {
        var failingTenant = Guid.NewGuid();
        Track(failingTenant);
        await using (var database = Open(failingTenant, new AfterSaveFault()))
        {
            var owner = new TransportOwner(database, _actor);
            await Assert.ThrowsAsync<InvalidOperationException>(() => owner.CreateAsync(
                Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "failed-order", "failed-container", "failed-completion", DirectPlan()));
        }

        await using var verify = Open(failingTenant);
        Assert.Empty(await verify.Orders.ToListAsync());
        Assert.Empty(await verify.ContainerClaims.ToListAsync());
        Assert.Empty(await verify.OperationReceipts.ToListAsync());
        Assert.Empty(await verify.Audits.ToListAsync());
        Assert.Empty(await verify.Journal.ToListAsync());
        Assert.Empty(await verify.Outbox.ToListAsync());
    }

    public async Task DisposeAsync()
    {
        if (!_ready) return;
        foreach (var tenant in _tenants.ToArray())
        {
            await using var database = Open(tenant);
            var key = tenant.ToByteArray();
            await database.Database.ExecuteSqlRawAsync("DELETE FROM bus_container_claims WHERE TenantId = {0}", [key]);
            await database.Database.ExecuteSqlRawAsync("DELETE FROM bus_transport_journal WHERE TenantId = {0}", [key]);
            await database.Database.ExecuteSqlRawAsync("DELETE FROM bus_transport_outbox WHERE TenantId = {0}", [key]);
            await database.Database.ExecuteSqlRawAsync("DELETE FROM bus_transport_audits WHERE TenantId = {0}", [key]);
            await database.Database.ExecuteSqlRawAsync("DELETE FROM bus_operation_receipts WHERE TenantId = {0}", [key]);
            await database.Database.ExecuteSqlRawAsync("DELETE FROM bus_transport_orders WHERE TenantId = {0}", [key]);
            await database.Database.ExecuteSqlRawAsync("DELETE FROM bus_owner_locks WHERE TenantId = {0}", [key]);
        }
    }

    private Task<TransportCommandResult<TransportCreateReceipt>> CreateAsync(
        Guid tenant,
        TransportPlan plan,
        Guid? operationId = null,
        Guid? intentId = null,
        Guid? executionId = null,
        string transportId = "transport-1",
        string containerId = "container-1") =>
        CreateAsync(tenant, plan, operationId ?? Guid.NewGuid(), intentId ?? Guid.NewGuid(), executionId ?? Guid.NewGuid(), transportId, containerId);

    private async Task<TransportCommandResult<TransportCreateReceipt>> CreateAsync(
        Guid tenant,
        TransportPlan plan,
        Guid operationId,
        Guid intentId,
        Guid executionId,
        string transportId,
        string containerId)
    {
        Track(tenant);
        await using var database = Open(tenant);
        return await new TransportOwner(database, _actor).CreateAsync(operationId, intentId, executionId,
            transportId, containerId, transportId == "transport-1" ? "completion-1" : $"{transportId}-completion", plan);
    }

    private async Task<TransportCommandResult<TransportCreateReceipt>> CreateWithInterceptorAsync(
        Guid tenant,
        string transportId,
        string containerId,
        IInterceptor interceptor)
    {
        Track(tenant);
        await using var database = Open(tenant, interceptor);
        return await new TransportOwner(database, _actor).CreateAsync(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            transportId, containerId, $"{transportId}-completion", DirectPlan());
    }

    private async Task<TransportCommandResult<ExecutionIdentity>> DispatchWithInterceptorAsync(
        string commandId,
        IInterceptor interceptor)
    {
        await using var database = Open(_tenant, interceptor);
        return await new TransportOwner(database, _actor).DispatchAsync(
            Guid.NewGuid(), "transport-1", 0, 1, commandId);
    }

    private async Task<TransportCommandResult<TransportCreateReceipt>> CreateWithIdentityInterceptorAsync(
        string transportId,
        string containerId,
        Guid intentId,
        Guid executionId,
        IInterceptor interceptor)
    {
        await using var database = Open(_tenant, interceptor);
        return await new TransportOwner(database, _actor).CreateAsync(Guid.NewGuid(), intentId, executionId,
            transportId, containerId, $"{transportId}-completion", DirectPlan());
    }

    private async Task<TransportCommandResult<TransportFactReceipt>> ApplyFactWithInterceptorAsync(
        ExecutionIdentity identity,
        LegFactKind kind,
        string evidenceId,
        IInterceptor interceptor)
    {
        await using var database = Open(_tenant, interceptor);
        return await new TransportOwner(database, _actor).ApplyFactAsync(
            Guid.NewGuid(), "transport-1", new(identity, kind, evidenceId), 2);
    }

    private async Task<TransportOrder?> ReadAsync(Guid tenant, string transportId)
    {
        Track(tenant);
        await using var database = Open(tenant);
        return await new TransportOwner(database, _actor).ReadAsync(transportId);
    }

    private void Track(Guid tenant) => _tenants.Add(tenant);

    private static async Task<(string ColumnType, string? Collation)> ReadColumnMetadataAsync(
        DbConnection connection,
        string table,
        string column)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COLUMN_TYPE, COLLATION_NAME FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @table AND COLUMN_NAME = @column";
        var tableParameter = command.CreateParameter();
        tableParameter.ParameterName = "@table";
        tableParameter.Value = table;
        command.Parameters.Add(tableParameter);
        var columnParameter = command.CreateParameter();
        columnParameter.ParameterName = "@column";
        columnParameter.Value = column;
        command.Parameters.Add(columnParameter);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1));
    }

    private TransportOwnerDbContext Open(Guid tenant, IInterceptor? interceptor = null)
    {
        Track(tenant);
        MySqlTestConnection.ValidateTarget(_connection);
        var builder = new DbContextOptionsBuilder<TransportOwnerDbContext>()
            .UseMySQL(_connection, mysql => mysql.MigrationsHistoryTable("__WesOrchestrationMigrations"));
        if (interceptor is not null) builder.AddInterceptors(interceptor);
        return new TransportOwnerDbContext(builder.Options, tenant);
    }

    private static TransportPlan DirectPlan() =>
        TransportPlanner.Plan("A", "B", [new PackCoverage("pack-a", 3, ["A", "B"])], []);

    private static TransportPlan CrossPackPlan() =>
        TransportPlanner.Plan("A", "Z",
            [new PackCoverage("pack-a", 3, ["A", "Gate-A"]), new PackCoverage("pack-b", 5, ["Gate-B", "Z"])],
            [new HandoverLink("link-1", 4, "pack-a", "Gate-A", "pack-b", "Gate-B", 0)]);

    private sealed class AfterSaveFault : SaveChangesInterceptor
    {
        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromException<int>(new InvalidOperationException("Controlled transaction interruption."));
    }

    private sealed class TwoPartyBarrier
    {
        private readonly TaskCompletionSource<bool> _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrivals;

        public async Task WaitAsync(CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _arrivals) == 2) _released.TrySetResult(true);
            await _released.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
        }
    }

    private sealed class OwnerLockBarrierInterceptor(TwoPartyBarrier barrier) : DbCommandInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("INSERT INTO bus_owner_locks", StringComparison.OrdinalIgnoreCase))
                await barrier.WaitAsync(cancellationToken);
            return result;
        }
    }
}
