using Cronos;
using JobManagement.Abstractions.Serialization;
using JobManagement.Domain.Identifiers;
using JobManagement.Domain.Requests;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace JobManagement.Scheduling;

/// <summary>
///     A registered recurring job.
/// </summary>
/// <param name="name">Unique name; part of the job ids, so every process must use the same one.</param>
/// <param name="cron">Cron expression with five fields, or six when it starts with seconds.</param>
/// <param name="options">Validated options.</param>
/// <param name="createRequest">Creates the request that every run is enqueued with.</param>
internal sealed class RecurringJob(
    string name,
    string cron,
    RecurringJobOptions options,
    Func<IJobPayloadSerializer, EnqueueJobRequest> createRequest)
{
    private const int FieldsWithSeconds = 6;

    private static readonly TimeSpan InitialLookBack = TimeSpan.FromMinutes(1);

    private readonly CronExpression _cron = Parse(cron);

    /// <summary>
    ///     Gets the unique name.
    /// </summary>
    public string Name => name;

    /// <summary>
    ///     Gets how late a run may still be enqueued.
    /// </summary>
    public TimeSpan CatchUpWindow => options.CatchUpWindow;

    /// <summary>
    ///     Creates the request that every run is enqueued with.
    /// </summary>
    /// <returns>The request.</returns>
    public EnqueueJobRequest CreateRequest(IJobPayloadSerializer serializer)
    {
        return createRequest(serializer);
    }

    /// <summary>
    ///     Gets every run after <paramref name="afterUtc" /> and up to <paramref name="untilUtc" />.
    /// </summary>
    /// <returns>The times of the runs; none if the clock was set back in between.</returns>
    public IEnumerable<DateTimeOffset> GetOccurrences(DateTimeOffset afterUtc, DateTimeOffset untilUtc)
    {
        return afterUtc >= untilUtc
            ? []
            : _cron.GetOccurrences(afterUtc, untilUtc, options.TimeZone, fromInclusive: false, toInclusive: true);
    }

    /// <summary>
    ///     Gets the latest run after <paramref name="afterUtc" /> and up to <paramref name="untilUtc" />.
    /// </summary>
    /// <returns>The time of the run, or null if there is none.</returns>
    public DateTimeOffset? GetLatestOccurrence(DateTimeOffset afterUtc, DateTimeOffset untilUtc)
    {
        if (IsNoneDue(afterUtc, untilUtc))
        {
            return null;
        }

        // Search a short time back first, so that a long window does not walk through every run in it.
        // GetPreviousOccurrence of Cronos 0.13 is not used: it is wrong for runs in the hour skipped by daylight
        // saving time, and every process must compute exactly the same time.
        TimeSpan lookBack = InitialLookBack;
        DateTimeOffset start = Later(afterUtc, untilUtc - lookBack);
        while (IsNoneDue(start, untilUtc))
        {
            lookBack *= 2;
            start = Later(afterUtc, untilUtc - lookBack);
        }

        return GetOccurrences(start, untilUtc).Last();
    }

    /// <summary>
    ///     Gets the id of the job for one run. It is the same in every process, which is what makes sure that a run
    ///     is enqueued only once.
    /// </summary>
    /// <returns>The job id.</returns>
    public JobId GetJobId(DateTimeOffset occurrence)
    {
        string key = string.Create(CultureInfo.InvariantCulture, $"{name}|{occurrence.UtcTicks}");
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return new JobId(new Guid(hash.AsSpan(0, 16)));
    }

    private static DateTimeOffset Later(DateTimeOffset a, DateTimeOffset b)
    {
        return a > b ? a : b;
    }

    private static CronExpression Parse(string cron)
    {
        int fields = cron.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        CronExpression expression;
        try
        {
            expression = CronExpression.Parse(
                cron,
                fields == FieldsWithSeconds ? CronFormat.IncludeSeconds : CronFormat.Standard);
        }
        catch (Exception ex) when (ex is CronFormatException or MissingSeedException)
        {
            throw new ArgumentException($"'{cron}' is not a valid cron expression: {ex.Message}", nameof(cron), ex);
        }

        return expression.GetNextOccurrence(DateTimeOffset.UnixEpoch, TimeZoneInfo.Utc) is null
            ? throw new ArgumentException($"The cron expression '{cron}' never occurs.", nameof(cron))
            : expression;
    }

    private bool IsNoneDue(DateTimeOffset afterUtc, DateTimeOffset untilUtc)
    {
        return !(_cron.GetNextOccurrence(afterUtc, options.TimeZone) <= untilUtc);
    }
}