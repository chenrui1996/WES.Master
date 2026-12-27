using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace Wes.Notifications.Features.Jobs;

/// <summary>Explicit current initiating manual session; never an invented service account.</summary>
public sealed record JobSubject(Guid TenantId, Guid ActorId, Guid SessionId);
/// <summary>Live complete All-scope authority through the public Platform boundary.</summary>
public interface IJobAuthorization
{
    /// <summary>Current fields for a distinct permission, without cached session grants.</summary>
    Task<IReadOnlySet<string>> FieldsAsync(JobSubject subject, string permission, CancellationToken ct);
}
/// <summary>Fixed sixteen-field authority contract; no all-scope combinatorial expansion.</summary>
public static class JobFields
{
    /// <summary>Reads and each independent action require this exact complete projection contract.</summary>
    public static IReadOnlyList<string> All { get; } = Array.AsReadOnly(new[]
    { "Id", "JobId", "Key", "Enabled", "Version", "DefinitionVersion", "State", "ActorId", "QueuedAt",
        "StartedAt", "FinishedAt", "ResultCount", "Kind", "OperationId", "ExpectedVersion", "Reason" });
}
/// <summary>Registered key definition; no arbitrary payload or executable type.</summary>
public sealed record SaveJob(Guid OperationId, long ExpectedVersion, string Reason, string Key, bool Enabled);
/// <summary>Immutable operation identity, original version and audit reason.</summary>
public sealed record JobAction(Guid OperationId, long ExpectedVersion, string Reason);
/// <summary>Public definition projection, tenant derived from owner.</summary>
public sealed record JobDefinition(Guid Id, string Key, bool Enabled, long Version);
/// <summary>Manual execution projection; a cancellation request is not completion.</summary>
public sealed record JobExecution(Guid Id, Guid JobId, long DefinitionVersion, long Version, string State, Guid ActorId,
    DateTimeOffset QueuedAt, DateTimeOffset? StartedAt, DateTimeOffset? FinishedAt, long? ResultCount, string Kind = "Manual");
/// <summary>Bounded explicit ordered page, not a cross-request snapshot.</summary>
public sealed record JobPage<T>(T[] Rows, int Offset, int Limit);
/// <summary>Explicit decision; no rejected-result projection.</summary>
public sealed record JobResult<T>(string Decision, T? Value = default);
/// <summary>Deployment-registered application handlers. Empty means unavailable, not successful no-op.</summary>
public sealed class JobRegistry
{
    private readonly ConcurrentDictionary<string, Func<JobSubject, CancellationToken, Task<long>>> _handlers = new(StringComparer.Ordinal);
    /// <summary>Registers a real application handler; no key overwrite or caller-defined type.</summary>
    public void Register(string key, Func<JobSubject, CancellationToken, Task<long>> handler)
    {
        if (!Regex.IsMatch(key, @"\A[a-z][a-z0-9.-]{0,63}\z") || !_handlers.TryAdd(key, handler))
            throw new ArgumentException("Invalid or duplicate registered job key.");
    }
    /// <summary>Safe registered deployment keys.</summary>
    public string[] Keys => _handlers.Keys.Order(StringComparer.Ordinal).ToArray();
    internal bool Contains(string key) => key is not null && _handlers.ContainsKey(key);
    internal Task<long> Invoke(string key, JobSubject subject, CancellationToken ct) => _handlers[key](subject, ct);
}
