using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Wes.Orchestration.Domain.Transport;
using Wes.Orchestration.Infrastructure.Persistence;
using Xunit;

namespace Wes.Persistence.Tests;

public sealed partial class TransportOwnerTests
{
    [Fact]
    public async Task ReviewTwoLegFlowRestartsWithTwoOriginalDispatchesAndOneFinalCompletion()
    {
        await CreateAsync(_tenant, CrossPackPlan());
        var token = (await ReadAsync(_tenant, "transport-1"))!.Handovers[0].Identity;
        var firstOperation = Guid.NewGuid();
        var secondOperation = Guid.NewGuid();
        var first = await DispatchFreshAsync(0, "first-command", firstOperation);
        await FactFreshAsync(first, LegFactKind.Accepted, "first-accepted");
        await FactFreshAsync(first, LegFactKind.Completed, "first-completed");
        await using (var verify = Open(_tenant))
            Assert.Equal(0, await verify.Outbox.CountAsync(row => row.MessageKind == "WmsCompletion"));
        await using (var database = Open(_tenant))
        {
            var owner = new TransportOwner(database, _actor);
            var current = (await owner.ReadAsync("transport-1"))!;
            Assert.Equal(token, current.Handovers[0].Identity);
            Assert.Equal(TransportCommandDecision.Applied,
                (await owner.ReadyAsync(Guid.NewGuid(), "transport-1", token, current.Version)).Decision);
        }
        await using (var database = Open(_tenant))
        {
            var owner = new TransportOwner(database, _actor);
            var current = (await owner.ReadAsync("transport-1"))!;
            Assert.Equal(TransportCommandDecision.Applied, (await owner.AcceptHandoverAsync(
                Guid.NewGuid(), "transport-1", token, "container-1", "handover-accepted", current.Version)).Decision);
        }
        var second = await DispatchFreshAsync(1, "second-command", secondOperation);
        await FactFreshAsync(second, LegFactKind.Accepted, "second-accepted");
        await FactFreshAsync(second, LegFactKind.Completed, "second-completed");
        var restarted = (await ReadAsync(_tenant, "transport-1"))!;
        Assert.Equal(TransportStatus.Completed, restarted.State);
        Assert.Equal(WmsSynchronizationStatus.Pending, restarted.WmsSynchronization);
        Assert.Equal(first, restarted.Legs[0].Identity);
        Assert.Equal(second, restarted.Legs[1].Identity);
        Assert.Equal(token, restarted.Handovers[0].Identity);
        await using var final = Open(_tenant);
        var finalOwner = new TransportOwner(final, _actor);
        foreach (var (operation, identity) in new[] { (firstOperation, first), (secondOperation, second) })
        {
            var replay = await finalOwner.DispatchAsync(operation, "transport-1", identity.LegSequence,
                identity.LegVersion - 1, identity.CommandId);
            Assert.Equal(TransportCommandDecision.Replayed, replay.Decision);
            Assert.Equal(identity, replay.Value);
        }
        var messages = await final.Outbox.ToListAsync();
        Assert.Equal(3, messages.Count);
        Assert.Equal(new[] { "first-command", "second-command" },
            messages.Where(row => row.MessageKind == "PackDispatch").Select(row => row.MessageId).Order().ToArray());
        Assert.Single(messages, row => row.MessageKind == "WmsCompletion" && row.MessageId == "completion-1");
        Assert.All(messages, row => Assert.Equal("Pending", row.State));
        Assert.Equal(new[] { 0, 1 }, messages.Where(row => row.MessageKind == "PackDispatch")
            .Select(row => row.MessageSequence).Order().ToArray());
        Assert.Equal(8, await final.Journal.CountAsync());
        Assert.Equal(9, await final.OperationReceipts.CountAsync());
        Assert.Equal(9, await final.Audits.CountAsync());
    }

    [Fact]
    public async Task ReviewReusedCleanContextSeesOtherOwnersCommittedVersion()
    {
        await using var first = Open(_tenant);
        var owner = new TransportOwner(first, _actor);
        Assert.Equal(TransportCommandDecision.Created, (await owner.CreateAsync(Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), "transport-1", "container-1", "completion-1", DirectPlan())).Decision);
        var identity = await DispatchFreshAsync(0, "other-owner-command");
        Assert.Equal(TransportCommandDecision.Applied, (await owner.ApplyFactAsync(Guid.NewGuid(), "transport-1",
            new(identity, LegFactKind.Accepted, "accepted"), 2)).Decision);
        Assert.Equal(3, (await ReadAsync(_tenant, "transport-1"))!.Version);
    }

    [Fact]
    public async Task ReviewDuplicateSynchronizationNeverRemovesReplacementClaim()
    {
        await CreateAsync(_tenant, DirectPlan());
        var identity = await DispatchFreshAsync(0, "command");
        await FactFreshAsync(identity, LegFactKind.Accepted, "accepted");
        await FactFreshAsync(identity, LegFactKind.Completed, "completed");
        var operation = Guid.NewGuid();
        await using var database = Open(_tenant);
        var owner = new TransportOwner(database, _actor);
        var version = (await owner.ReadAsync("transport-1"))!.Version;
        var original = await owner.AcknowledgeSynchronizationAsync(operation, "transport-1", "completion-1", version);
        Assert.Equal(TransportCommandDecision.Applied, original.Decision);
        var duplicate = await owner.AcknowledgeSynchronizationAsync(Guid.NewGuid(), "transport-1", "completion-1", version + 1);
        Assert.Equal(original.Value, duplicate.Value);
        Assert.Equal(TransportCommandDecision.Applied, duplicate.Decision);
        Assert.Equal(TransportCommandDecision.Created, (await owner.CreateAsync(Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), "replacement", "container-1", "replacement-completion", DirectPlan())).Decision);
        Assert.Equal(TransportCommandDecision.Applied, (await owner.AcknowledgeSynchronizationAsync(
            Guid.NewGuid(), "transport-1", "completion-1", version + 1)).Decision);
        var replay = await owner.AcknowledgeSynchronizationAsync(operation, "transport-1", "completion-1", version);
        Assert.Equal(TransportCommandDecision.Replayed, replay.Decision);
        Assert.Equal(original.Value, replay.Value);
        Assert.Equal("replacement", (await database.ContainerClaims.SingleAsync()).TransportId);
        Assert.Equal(4, await database.Journal.CountAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReviewCreateReservesCompletionAndTransportIdentities(bool duplicateCompletion)
    {
        await CreateAsync(_tenant, DirectPlan());
        await using var database = Open(_tenant);
        var result = await new TransportOwner(database, _actor).CreateAsync(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            duplicateCompletion ? "other-order" : "transport-1", "other-container",
            duplicateCompletion ? "completion-1" : "other-completion", DirectPlan());
        Assert.Equal(TransportCommandDecision.Conflict, result.Decision);
        Assert.Equal(duplicateCompletion ? TransportOwnerFailure.CompletionAlreadyExists : TransportOwnerFailure.TransportAlreadyExists,
            result.Failure);
        Assert.Single(await database.Orders.ToListAsync());
        Assert.Single(await database.OperationReceipts.ToListAsync());
    }

    [Theory]
    [InlineData("transport")]
    [InlineData("container")]
    [InlineData("completion")]
    [InlineData("command")]
    [InlineData("evidence")]
    [InlineData("plan")]
    public async Task ReviewPadSpaceIdentifiersRejectBeforeSqlAdmission(string field)
    {
        await using var database = Open(_tenant);
        var owner = new TransportOwner(database, _actor);
        if (field is "command" or "evidence")
        {
            await CreateAsync(_tenant, DirectPlan());
            if (field == "command")
                await Assert.ThrowsAsync<ArgumentException>(() => owner.DispatchAsync(Guid.NewGuid(), "transport-1", 0, 1, "command "));
            else
            {
                var identity = await DispatchFreshAsync(0, "command");
                await Assert.ThrowsAsync<ArgumentException>(() => owner.ApplyFactAsync(Guid.NewGuid(), "transport-1",
                    new(identity, LegFactKind.Accepted, "evidence "), 2));
            }
        }
        else
        {
            var plan = field == "plan"
                ? TransportPlanner.Plan("A ", "B", [new PackCoverage("pack", 1, ["A ", "B"])], [])
                : DirectPlan();
            await Assert.ThrowsAsync<ArgumentException>(() => owner.CreateAsync(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
                field == "transport" ? "transport " : "transport", field == "container" ? "container " : "container",
                field == "completion" ? "completion " : "completion", plan));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReviewDispatchAfterSaveFailureOrCancellationRollsBackAndCanRetry(bool cancel)
    {
        await CreateAsync(_tenant, DirectPlan());
        var operation = Guid.NewGuid();
        using var cancellation = new CancellationTokenSource();
        await using (var failing = Open(_tenant, cancel ? new CancelAfterSave(cancellation) : new AfterSaveFault()))
        {
            var owner = new TransportOwner(failing, _actor);
            if (cancel)
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => owner.DispatchAsync(
                    operation, "transport-1", 0, 1, "retry-command", cancellation.Token));
            else
                await Assert.ThrowsAsync<InvalidOperationException>(() => owner.DispatchAsync(
                    operation, "transport-1", 0, 1, "retry-command"));
        }
        await using (var verify = Open(_tenant))
        {
            Assert.Equal(1, (await verify.Orders.SingleAsync()).Version);
            Assert.Equal("transport-1", (await verify.ContainerClaims.SingleAsync()).TransportId);
            Assert.Single(await verify.OperationReceipts.ToListAsync());
            Assert.Single(await verify.Audits.ToListAsync());
            Assert.Empty(await verify.Journal.ToListAsync());
            Assert.Empty(await verify.Outbox.ToListAsync());
        }
        await using var retry = Open(_tenant);
        var retryOwner = new TransportOwner(retry, _actor);
        var result = await retryOwner.DispatchAsync(operation, "transport-1", 0, 1, "retry-command");
        Assert.Equal(TransportCommandDecision.Applied, result.Decision);
        Assert.Equal(TransportCommandDecision.Replayed,
            (await retryOwner.DispatchAsync(operation, "transport-1", 0, 1, "retry-command")).Decision);
        Assert.Equal(2, (await ReadAsync(_tenant, "transport-1"))!.Version);
        Assert.Single(await retry.Journal.ToListAsync());
        Assert.Single(await retry.Outbox.ToListAsync());
    }

    [Theory]
    [InlineData("source")]
    [InlineData("destination")]
    [InlineData("null-plan")]
    [InlineData("null-legs")]
    [InlineData("null-leg")]
    [InlineData("empty-pack")]
    [InlineData("empty-token")]
    [InlineData("null-root")]
    [InlineData("missing-intent")]
    [InlineData("missing-completion")]
    [InlineData("disconnected-handover")]
    public async Task ReviewMalformedInitialPlanFailsExplicitly(string corruption)
    {
        await CreateAsync(_tenant, CrossPackPlan());
        await using (var database = Open(_tenant))
        {
            var row = await database.Orders.SingleAsync();
            var json = JsonNode.Parse(row.InitialJson)!;
            var plan = json["plan"]!;
            switch (corruption)
            {
                case "source": plan["source"] = "wrong-source"; break;
                case "destination": plan["destination"] = "wrong-destination"; break;
                case "null-plan": json["plan"] = null; break;
                case "null-legs": plan["legs"] = null; break;
                case "null-leg": plan["legs"]![0] = null; break;
                case "empty-pack": plan["legs"]![0]!["packId"] = ""; break;
                case "empty-token": plan["handovers"]![0]!["tokenId"] = Guid.Empty; break;
                case "disconnected-handover": plan["handovers"]![0]!["fromLocation"] = "elsewhere"; break;
                case "missing-intent":
                    await database.Database.ExecuteSqlRawAsync(
                        "UPDATE bus_transport_orders SET IntentId = {0} WHERE TenantId = {1}",
                        [Guid.Empty.ToByteArray(), _tenant.ToByteArray()]);
                    break;
                case "missing-completion":
                    await database.Database.ExecuteSqlRawAsync(
                        "UPDATE bus_transport_orders SET CompletionId = {0} WHERE TenantId = {1}",
                        ["", _tenant.ToByteArray()]);
                    break;
            }
            await database.Database.ExecuteSqlRawAsync(
                "UPDATE bus_transport_orders SET InitialJson = {0} WHERE TenantId = {1} AND TransportId = {2}",
                [corruption == "null-root" ? "null" : json.ToJsonString(), _tenant.ToByteArray(), "transport-1"]);
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => ReadAsync(_tenant, "transport-1"));
    }

    private async Task<ExecutionIdentity> DispatchFreshAsync(int sequence, string command, Guid? operation = null)
    {
        await using var database = Open(_tenant);
        var owner = new TransportOwner(database, _actor);
        var current = (await owner.ReadAsync("transport-1"))!;
        var result = await owner.DispatchAsync(operation ?? Guid.NewGuid(), "transport-1", sequence, current.Version, command);
        Assert.Equal(TransportCommandDecision.Applied, result.Decision);
        return result.Value!;
    }

    private async Task FactFreshAsync(ExecutionIdentity identity, LegFactKind kind, string evidence)
    {
        await using var database = Open(_tenant);
        var owner = new TransportOwner(database, _actor);
        var current = (await owner.ReadAsync("transport-1"))!;
        Assert.Equal(TransportCommandDecision.Applied, (await owner.ApplyFactAsync(Guid.NewGuid(),
            "transport-1", new(identity, kind, evidence), current.Version)).Decision);
    }

    private sealed class CancelAfterSave(CancellationTokenSource source) : SaveChangesInterceptor
    {
        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            source.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(result);
        }
    }
}
