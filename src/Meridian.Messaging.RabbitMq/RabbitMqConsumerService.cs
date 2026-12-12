using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Meridian.Messaging.RabbitMq;

/// <summary>
/// Hosted consumer that extracts W3C trace context from AMQP headers, invokes
/// the registered handlers and acknowledges or negatively acknowledges the
/// delivery depending on the outcome.
/// </summary>
public sealed class RabbitMqConsumerService : BackgroundService
{
    private readonly RabbitMqOptions _options;
    private readonly RabbitMqConnectionProvider _connectionProvider;
    private readonly RabbitMqTopologyInitializer _topologyInitializer;
    private readonly IEnumerable<IRabbitMqMessageHandler> _handlers;
    private readonly ILogger<RabbitMqConsumerService> _logger;

    public RabbitMqConsumerService(
        IOptions<RabbitMqOptions> options,
        RabbitMqConnectionProvider connectionProvider,
        RabbitMqTopologyInitializer topologyInitializer,
        IEnumerable<IRabbitMqMessageHandler> handlers,
        ILogger<RabbitMqConsumerService> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(connectionProvider);
        ArgumentNullException.ThrowIfNull(topologyInitializer);
        ArgumentNullException.ThrowIfNull(handlers);
        ArgumentNullException.ThrowIfNull(logger);

        _options = options.Value;
        _connectionProvider = connectionProvider;
        _topologyInitializer = topologyInitializer;
        _handlers = handlers;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ConsumeAsync(stoppingToken).ConfigureAwait(false);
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
                    "RabbitMQ consumer stopped unexpectedly; reconnecting.");
                try
                {
                    await Task.Delay(
                        TimeSpan.FromSeconds(2),
                        stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private async Task ConsumeAsync(CancellationToken stoppingToken)
    {
        var connection = await _connectionProvider
            .GetConnectionAsync(stoppingToken)
            .ConfigureAwait(false);
        await using var channel = await connection
            .CreateChannelAsync(cancellationToken: stoppingToken)
            .ConfigureAwait(false);

        await _topologyInitializer
            .EnsureTopologyAsync(channel, stoppingToken)
            .ConfigureAwait(false);
        await channel.BasicQosAsync(
            prefetchSize: 0,
            prefetchCount: _options.PrefetchCount,
            global: false,
            cancellationToken: stoppingToken).ConfigureAwait(false);

        using var shutdown = CancellationTokenSource
            .CreateLinkedTokenSource(stoppingToken);

        AsyncEventHandler<ShutdownEventArgs> onConnectionShutdown =
            (_, _) =>
            {
                CancelShutdown(shutdown);
                return Task.CompletedTask;
            };
        AsyncEventHandler<ShutdownEventArgs> onChannelShutdown =
            (_, _) =>
            {
                CancelShutdown(shutdown);
                return Task.CompletedTask;
            };
        connection.ConnectionShutdownAsync += onConnectionShutdown;
        channel.ChannelShutdownAsync += onChannelShutdown;

        try
        {
            var consumer = new AsyncEventingBasicConsumer(channel);
            consumer.ReceivedAsync += async (_, delivery) =>
            {
                await OnMessageReceivedAsync(
                    channel,
                    delivery,
                    stoppingToken).ConfigureAwait(false);
            };

            await channel.BasicConsumeAsync(
                _options.StepQueueName,
                autoAck: false,
                consumer: consumer,
                cancellationToken: stoppingToken).ConfigureAwait(false);

            _logger.LogInformation(
                "Consuming {Queue} from {Exchange}.",
                _options.StepQueueName,
                _options.ExchangeName);

            await Task.Delay(Timeout.InfiniteTimeSpan, shutdown.Token)
                .ConfigureAwait(false);
        }
        finally
        {
            connection.ConnectionShutdownAsync -= onConnectionShutdown;
            channel.ChannelShutdownAsync -= onChannelShutdown;
        }
    }

    private async Task OnMessageReceivedAsync(
        IChannel channel,
        BasicDeliverEventArgs delivery,
        CancellationToken cancellationToken)
    {
        var message = ToIncomingMessage(delivery);

        using var activity = StartConsumerActivity(message);
        activity?.SetTag("messaging.system", "rabbitmq");
        activity?.SetTag("messaging.destination", _options.StepQueueName);
        activity?.SetTag("messaging.message_id", message.MessageId);

        try
        {
            foreach (var handler in _handlers)
            {
                await handler.HandleAsync(message, cancellationToken)
                    .ConfigureAwait(false);
            }

            await channel.BasicAckAsync(
                delivery.DeliveryTag,
                multiple: false,
                cancellationToken: CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (
            cancellationToken.IsCancellationRequested)
        {
            await channel.BasicNackAsync(
                delivery.DeliveryTag,
                multiple: false,
                requeue: true,
                cancellationToken: CancellationToken.None).ConfigureAwait(false);
        }
        catch (RabbitMqTransientMessageException exception)
        {
            _logger.LogWarning(
                exception,
                "Transient failure handling RabbitMQ message {MessageId}; requeueing.",
                message.MessageId);
            await channel.BasicNackAsync(
                delivery.DeliveryTag,
                multiple: false,
                requeue: true,
                cancellationToken: CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            _logger.LogError(
                exception,
                "Permanent failure handling RabbitMQ message {MessageId}; dead-lettering.",
                message.MessageId);
            await channel.BasicNackAsync(
                delivery.DeliveryTag,
                multiple: false,
                requeue: false,
                cancellationToken: CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static Activity? StartConsumerActivity(RabbitMqIncomingMessage message)
    {
        if (!string.IsNullOrWhiteSpace(message.TraceParent) &&
            ActivityContext.TryParse(
                message.TraceParent,
                message.TraceState,
                isRemote: true,
                out var parent))
        {
            return RabbitMqTelemetry.ActivitySource.StartActivity(
                "rabbitmq.consume",
                ActivityKind.Consumer,
                parent);
        }

        return RabbitMqTelemetry.ActivitySource.StartActivity(
            "rabbitmq.consume",
            ActivityKind.Consumer);
    }

    private static RabbitMqIncomingMessage ToIncomingMessage(
        BasicDeliverEventArgs delivery)
    {
        var headers = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (delivery.BasicProperties.Headers is not null)
        {
            foreach (var header in delivery.BasicProperties.Headers)
            {
                headers[header.Key] = header.Value;
            }
        }

        return new RabbitMqIncomingMessage(
            ParseGuid(delivery.BasicProperties.MessageId),
            delivery.BasicProperties.Type,
            delivery.RoutingKey,
            delivery.Body,
            headers,
            HeaderString(headers, "traceparent"),
            HeaderString(headers, "tracestate"));
    }

    private static string? HeaderString(
        IReadOnlyDictionary<string, object?> headers,
        string name)
    {
        if (!headers.TryGetValue(name, out var value) || value is null)
        {
            return null;
        }

        return value switch
        {
            string text => text,
            byte[] bytes => Encoding.UTF8.GetString(bytes),
            ReadOnlyMemory<byte> memory => Encoding.UTF8.GetString(memory.Span),
            _ => value.ToString()
        };
    }

    private static Guid? ParseGuid(string? value) =>
        Guid.TryParse(value, out var parsed) && parsed != Guid.Empty
            ? parsed
            : null;

    private static void CancelShutdown(CancellationTokenSource shutdown)
    {
        try
        {
            if (!shutdown.IsCancellationRequested)
            {
                shutdown.Cancel();
            }
        }
        catch (ObjectDisposedException)
        {
            // The consumer is already stopping.
        }
    }
}
