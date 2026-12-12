namespace Meridian.Messaging.RabbitMq;

/// <summary>Configuration for the RabbitMQ transport.</summary>
public sealed class RabbitMqOptions
{
    public const string SectionName = "Meridian:RabbitMq";

    public string ConnectionString { get; set; } =
        "amqp://guest:guest@localhost:5672/";

    public string ExchangeName { get; set; } = "meridian.events";

    public string DeadLetterExchangeName { get; set; } = "meridian.dlx";

    public string StepQueueName { get; set; } = "meridian.workflow.steps";

    public string DeadLetterQueueName { get; set; } =
        "meridian.workflow.steps.dlq";

    public ushort PrefetchCount { get; set; } = 10;
}