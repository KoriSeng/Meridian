using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace Meridian.Messaging.RabbitMq;

public sealed class RabbitMqMessagePublisher : IMessagePublisher
{
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web)
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

    private readonly RabbitMqOptions _options;
    private readonly RabbitMqConnectionProvider _connectionProvider;
    private readonly RabbitMqTopologyInitializer _topologyInitializer;
    private readonly ILogger<RabbitMqMessagePublisher> _logger;
    private readonly SemaphoreSlim _publishGate = new(1, 1);
    private IChannel? _channel;
    private bool _topologyReady;

    public RabbitMqMessagePublisher(
        IOptions<RabbitMqOptions> options,
        RabbitMqConnectionProvider connectionProvider,
        RabbitMqTopologyInitializer topologyInitializer,
        ILogger<RabbitMqMessagePublisher> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(connectionProvider);
        ArgumentNullException.ThrowIfNull(topologyInitializer);
        ArgumentNullException.ThrowIfNull(logger);

        _options = options.Value;
        _connectionProvider = connectionProvider;
        _topologyInitializer = topologyInitializer;
        _logger = logger;
    }

    public Task PublishAsync<TMessage>(
        string routingKey,
        TMessage message,
        string? messageType = null,
        Guid? messageId = null,
        string? traceParent = null,
        string? traceState = null,
        CancellationToken cancellationToken = default)
        where TMessage : notnull
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(routingKey);
        ArgumentNullException.ThrowIfNull(message);

        var payloadJson = JsonSerializer.Serialize(message, JsonOptions);
        return PublishJsonAsync(
            messageType ?? typeof(TMessage).Name,
            routingKey,
            payloadJson,
            messageId ?? Guid.NewGuid(),
            traceParent,
            traceState,
            cancellationToken);
    }

    public async Task PublishJsonAsync(
        string messageType,
        string routingKey,
        string payloadJson,
        Guid messageId,
        string? traceParent = null,
        string? traceState = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(messageType);
        ArgumentException.ThrowIfNullOrWhiteSpace(routingKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(payloadJson);

        await _publishGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var channel = await GetChannelAsync(cancellationToken)
                .ConfigureAwait(false);

            var effectiveTraceParent = traceParent ?? Activity.Current?.Id;
            var effectiveTraceState = traceState ?? Activity.Current?.TraceStateString;

            var headers = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["message_type"] = messageType
            };
            if (!string.IsNullOrWhiteSpace(effectiveTraceParent))
            {
                headers["traceparent"] = effectiveTraceParent;
            }

            if (!string.IsNullOrWhiteSpace(effectiveTraceState))
            {
                headers["tracestate"] = effectiveTraceState;
            }

            var properties = new BasicProperties
            {
                MessageId = messageId.ToString(),
                Type = messageType,
                ContentType = "application/json",
                Persistent = true,
                Headers = headers
            };

            await channel.BasicPublishAsync(
                _options.ExchangeName,
                routingKey,
                mandatory: false,
                basicProperties: properties,
                body: Encoding.UTF8.GetBytes(payloadJson),
                cancellationToken: cancellationToken).ConfigureAwait(false);

            _logger.LogDebug(
                "Published {MessageType} {MessageId} to {RoutingKey}.",
                messageType,
                messageId,
                routingKey);
        }
        finally
        {
            _publishGate.Release();
        }
    }

    private async Task<IChannel> GetChannelAsync(CancellationToken cancellationToken)
    {
        if (_channel is { IsOpen: true })
        {
            if (!_topologyReady)
            {
                await _topologyInitializer
                    .EnsureTopologyAsync(_channel, cancellationToken)
                    .ConfigureAwait(false);
                _topologyReady = true;
            }

            return _channel;
        }

        if (_channel is not null)
        {
            await _channel.DisposeAsync().ConfigureAwait(false);
            _channel = null;
        }

        var connection = await _connectionProvider
            .GetConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        _channel = await connection
            .CreateChannelAsync(cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        _topologyReady = false;

        if (!_topologyReady)
        {
            await _topologyInitializer
                .EnsureTopologyAsync(_channel, cancellationToken)
                .ConfigureAwait(false);
            _topologyReady = true;
        }

        return _channel;
    }
}