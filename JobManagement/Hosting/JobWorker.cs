using JobManagement.Abstractions.Execution;
using JobManagement.Execution.Exceptions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace JobManagement.Hosting;

/// <summary>
///     Background worker that continuously processes jobs using <see cref="IJobEngine" />.
/// </summary>
public sealed class JobWorker : BackgroundService
{
    private readonly IJobEngine _engine;
    private readonly ILogger<JobWorker> _logger;
    private readonly JobWorkerOptions _options;

    /// <summary>
    ///     Initializes a new instance of the <see cref="JobWorker" /> class.
    /// </summary>
    /// <param name="engine">Engine that processes the jobs.</param>
    /// <param name="options">Worker options.</param>
    /// <param name="logger">Logger.</param>
    /// <exception cref="ArgumentException">If <paramref name="options" /> allow no concurrency.</exception>
    public JobWorker(IJobEngine engine, JobWorkerOptions options, ILogger<JobWorker> logger)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        if (options.MaxConcurrency < 1)
        {
            throw new ArgumentException("MaxConcurrency must be at least 1.", nameof(options));
        }
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_logger.IsEnabled(LogLevel.Information))
        {
            _logger.LogInformation("JobWorker started with concurrency {MaxConcurrency}.", _options.MaxConcurrency);
        }

        await Task.WhenAll(
                Enumerable.Range(0, _options.MaxConcurrency)
                    .Select(_ => Task.Run(() => ProcessUntilStoppedAsync(stoppingToken), CancellationToken.None)))
            .ConfigureAwait(false);

        _logger.LogInformation("JobWorker stopped.");
    }

    private async Task ProcessUntilStoppedAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            TimeSpan delay = await ProcessNextAsync(stoppingToken).ConfigureAwait(false);
            if (delay <= TimeSpan.Zero)
            {
                continue;
            }

            try
            {
                await Task.Delay(delay, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    /// <summary>
    ///     Processes one job and returns how long to wait before looking for the next one.
    /// </summary>
    private async Task<TimeSpan> ProcessNextAsync(CancellationToken stoppingToken)
    {
        try
        {
            bool processed = await _engine.TryProcessOneAsync(stoppingToken).ConfigureAwait(false);
            return processed ? TimeSpan.Zero : _options.IdleDelay;
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return TimeSpan.Zero;
        }
        catch (JobLeaseLostException ex)
        {
            _logger.LogWarning(ex, "The lease of job {JobId} was lost; its outcome was discarded.", ex.JobId);
            return TimeSpan.Zero;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "JobWorker loop error.");
            return _options.ErrorDelay;
        }
    }
}