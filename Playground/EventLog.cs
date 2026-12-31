using JobManagement.Abstractions.Telemetry;
using JobManagement.Domain.Identifiers;

namespace Playground;

/// <summary>
///     Event sink that keeps the latest engine events for display.
/// </summary>
internal sealed class EventLog : IJobEventSink
{
    private const int Capacity = 200;
    private readonly LinkedList<Entry> _entries = new();

    public event Action Changed;

    public IReadOnlyCollection<Entry> Entries => _entries;

    public void Emit(JobId jobId, string eventName, DateTimeOffset utcTimestamp, string details = null)
    {
        _entries.AddFirst(new Entry(jobId, eventName, utcTimestamp, details));
        if (_entries.Count > Capacity)
        {
            _entries.RemoveLast();
        }

        Changed?.Invoke();
    }

    internal sealed record Entry(JobId JobId, string Name, DateTimeOffset At, string Details);
}