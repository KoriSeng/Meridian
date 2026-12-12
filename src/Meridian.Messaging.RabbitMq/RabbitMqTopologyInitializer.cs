using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace Meridian.Messaging.RabbitMq;

/// <summary>
/// Declares the durable topic exchange, dead-letter exchange/queue and the
/// workflow step queue with an <c>x-dead-letter-exchange</c> argument.
/// </summary>
public sealed class RabbitMqTopologyInitializer
{
    private readonly RabbitMqOptions _options;

    public RabbitMqTopologyInitializer(IOptions<RabbitMqOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
    }

    public async Task EnsureTopologyAsync(
        IChannel channel,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(channel);

        await channel.ExchangeDeclareAsync(
            _options.ExchangeName,
            ExchangeType.Topic,
            durable: true,
            autoDelete: false,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        await channel.ExchangeDeclareAsync(
            _options.DeadLetterExchangeName,
            ExchangeType.Topic,
            durable: true,
            autoDelete: false,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        await channel.QueueDeclareAsync(
            _options.DeadLetterQueueName,
            durable: true,
            exclusive: false,
            autoDelete: false,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        await channel.QueueBindAsync(
            _options.DeadLetterQueueName,
            _options.DeadLetterExchangeName,
            routingKey: "#",
            cancellationToken: cancellationToken).ConfigureAwait(false);

        var queueArguments = new Dictionary<string, object?>
        {
            ["x-dead-letter-exchange"] = _options.DeadLetterExchangeName
        };

        await channel.QueueDeclareAsync(
            _options.StepQueueName,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: queueArguments,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        await channel.QueueBindAsync(
            _options.StepQueueName,
            _options.ExchangeName,
            routingKey: "workflow.#",
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }
}