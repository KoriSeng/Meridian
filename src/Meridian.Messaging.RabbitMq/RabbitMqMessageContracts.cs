namespace Meridian.Messaging.RabbitMq;

/// <summary>Publishes JSON messages to the Meridian topic exchange.</summary>
public interface IMessagePublisher
{
    Task PublishAsync<TMessage>(
        string routingKey,
        TMessage message,
        string? messageType = null,
        Guid? messageId = null,
        string? traceParent = null,
        string? traceState = null,
        CancellationToken cancellationToken = default)
        where TMessage : notnull;

    Task PublishJsonAsync(
        string messageType,
        string routingKey,
        string payloadJson,
        Guid messageId,
        string? traceParent = null,
        string? traceState = null,
        CancellationToken cancellationToken = default);
}

/// <summary>Permanent failures should dead-letter; transient ones may be retried.</summary>
public class RabbitMqMessageException : Exception
{
    public RabbitMqMessageException(string message)
        : base(message)
    {
    }

    public RabbitMqMessageException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public sealed class RabbitMqPermanentMessageException : RabbitMqMessageException
{
    public RabbitMqPermanentMessageException(string message)
        : base(message)
    {
    }

    public RabbitMqPermanentMessageException(
        string message,
        Exception innerException)
        : base(message, innerException)
    {
    }
}

public sealed class RabbitMqTransientMessageException : RabbitMqMessageException
{
    public RabbitMqTransientMessageException(string message)
        : base(message)
    {
    }

    public RabbitMqTransientMessageException(
        string message,
        Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>A broker delivery exposed to <see cref="IRabbitMqMessageHandler"/>.</summary>
public sealed record RabbitMqIncomingMessage(
    Guid? MessageId,
    string? MessageType,
    string RoutingKey,
    ReadOnlyMemory<byte> Body,
    IReadOnlyDictionary<string, object?> Headers,
    string? TraceParent,
    string? TraceState);

public interface IRabbitMqMessageHandler
{
    Task HandleAsync(
        RabbitMqIncomingMessage message,
        CancellationToken cancellationToken = default);
}