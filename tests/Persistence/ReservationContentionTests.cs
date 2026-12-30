using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MySql.Data.MySqlClient;
using Xunit;

namespace Wes.Persistence.Tests;

public sealed partial class RouteReservationTests
{
    private sealed class BeforeCommitBarrier : SaveChangesInterceptor
    {
        internal TaskCompletionSource Saved { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            Saved.TrySetResult();
            await Resume.Task.WaitAsync(TimeSpan.FromSeconds(45), cancellationToken);
            return result;
        }
    }

    [Theory]
    [InlineData("Stacker", false)]
    [InlineData("Stacker", true)]
    [InlineData("FourWay", false)]
    [InlineData("FourWay", true)]
    [Trait("CaseId", "TC-T18-RES-05")]
    public async Task RealWriterHoldsAuthorityUntilCommit(string packName, bool grant)
    {
        var harness = Harness.Create(packName);
        await using var scope = await TestScope.OpenAsync(harness);
        var epoch = (await AcquireAsync(scope, harness)).Epoch!.Value;
        var first = harness.BuildCandidate("MV1", FixtureNow, taskId: "first");
        var second = harness.BuildCandidate("MV1", FixtureNow, taskId: "second");
        var operation = Guid.NewGuid();
        var request = Guid.NewGuid();
        var connection = new MySqlConnectionStringBuilder(scope.ConnectionString) { Pooling = false, DefaultCommandTimeout = 15 };
        async Task<Outcome> Compete()
        {
            await using var database = harness.Open(connection.ConnectionString, scope.TenantId, harness.PackId, []);
            await database.Database.OpenConnectionAsync();
            await database.Database.ExecuteSqlRawAsync("SET SESSION innodb_lock_wait_timeout = 1");
            var owner = harness.OpenOwner(database, scope.Config, ActorId, grant ? WriterId : "other-writer", scope.Clock);
            return grant ? await harness.Grant(owner, operation, request, epoch, second,
                second.Windows(FixtureNow.AddSeconds(10), FixtureNow.AddSeconds(20))) : await harness.Acquire(owner, operation);
        }

        var gate = new BeforeCommitBarrier();
        scope.Clock.Advance(TimeSpan.FromSeconds(1));
        var winner = grant ? GrantAsync(scope, harness, first, epoch, Guid.NewGuid(), interceptors: [gate])
            : AcquireAsync(scope, harness, interceptors: [gate]);
        try
        {
            await gate.Saved.Task.WaitAsync(TimeSpan.FromSeconds(30));
            var failure = await Record.ExceptionAsync(Compete);
            Assert.Equal(1205, FindMySqlException(failure)?.Number);
        }
        finally
        {
            gate.Resume.TrySetResult();
            await winner;
        }

        Assert.Equal(grant ? "Granted" : "Renewed", (await winner).Decision);
        var retry = await Compete();
        if (grant) Assert.Equal("ResourceConflict", retry.Failure);
        else Assert.Equal("Rejected", retry.Decision);
        var state = await ReadState(scope, harness);
        Assert.Equal(grant ? 1 : 0, state.Grants);
        Assert.Equal(epoch, state.Authority!.Epoch);
    }
}
