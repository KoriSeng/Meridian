using Meridian.Abstractions.Messaging;
using Meridian.Messaging.RabbitMq;
using Meridian.Persistence.Postgres.Repositories;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Meridian.Worker;

/// <summary>Configuration for the outbox polling relay.</summary>
public sealed class OutboxRelayOptions
{
    public const string SectionName = "Meridian:Outbox";

    public int BatchSize { get; set; } = 20;

    public int LockSeconds { get; set; } = 30;

    public TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(250);

    public int RetryDelaySeconds { get; set; } = 5;

    public int MaxAttempts { get; set; } = 10;
}

/// <summary>
/// Polls <c>outbox_messages</c> using the <c>FOR UPDATE SKIP LOCKED</c>
/// security-definer function, publishes each message and marks it published or
/// schedules a retry/dead-letter. The workflow state and outbox row were
/// committed atomically by the API/worker, so a publish failure can never lose
/// a state transition.
/// </summary>
public sealed class OutboxRelayService : BackgroundService
{
    private readonly OutboxRepository _outbox;
    private readonly IMessagePublisher _publisher;
    private readonly OutboxRelayOptions _options;
    private readonly ILogger<OutboxRelayService> _logger;
    private readonly string _workerId;

    public OutboxRelayService(
        OutboxRepository outbox,
        IMessagePublisher publisher,
        IOptions<OutboxRelayOptions> options,
        ILogger<OutboxRelayService> logger)
    {
        ArgumentNullException.ThrowIfNull(outbox);
        ArgumentNullException.ThrowIfNull(publisher);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        _outbox = outbox;
        _publisher = publisher;
        _options = options.Value;
        _logger = logger;
        _workerId =
            $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid():N}";
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var publishedAny = false;
            try
            {
                var batch = await _outbox.ClaimBatchAsync(
                    _options.BatchSize,
                    _workerId,
                    _options.LockSeconds,
                    stoppingToken).ConfigureAwait(false);

                foreach (var message in batch)
                {
                    publishedAny = true;
                    try
                    {
                        await _publisher.PublishJsonAsync(
                            message.MessageType,
                            message.RoutingKey,
                            message.PayloadJson,
                            message.Id,
                            message.TraceParent,
                            message.TraceState,
                            stoppingToken).ConfigureAwait(false);

                        await _outbox.MarkPublishedAsync(
                            message.TenantId,
                            message.Id,
                            stoppingToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (
                        stoppingToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception exception)
                    {
                        _logger.LogWarning(
                            exception,
                            "Publishing outbox message {MessageId} failed; " +
                            "scheduling retry.",
                            message.Id);
                        await _outbox.MarkRetryAsync(
                            message.TenantId,
                            message.Id,
                            exception.Message,
                            _options.RetryDelaySeconds,
                            _options.MaxAttempts,
                            CancellationToken.None).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException) when (
                stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _logger.LogError(
                    exception,
                    "Outbox relay poll failed.");
            }

            if (!publishedAny)
            {
                try
                {
                    await Task.Delay(_options.PollInterval, stoppingToken)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }
}