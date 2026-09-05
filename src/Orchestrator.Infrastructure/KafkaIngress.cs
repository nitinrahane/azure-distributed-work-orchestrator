using System.Text.Json;
using Confluent.Kafka;
using Orchestrator.Application;
using Orchestrator.Domain;

namespace Orchestrator.Infrastructure;

public sealed class KafkaIngressPublisher(string bootstrapServers, string topic) : IIngressPublisher, IDisposable
{
    private readonly IProducer<Null, byte[]> _producer = new ProducerBuilder<Null, byte[]>(new ProducerConfig
    {
        BootstrapServers = bootstrapServers,
        EnableIdempotence = true,
        Acks = Acks.All
    }).Build();

    public async Task PublishAsync(SubmitJob command, CancellationToken cancellationToken) =>
        await _producer.ProduceAsync(topic, new Message<Null, byte[]>
        {
            Value = JsonSerializer.SerializeToUtf8Bytes(command, Serialization.Json),
            Headers = new Headers { { "traceparent", System.Text.Encoding.UTF8.GetBytes(System.Diagnostics.Activity.Current?.Id ?? string.Empty) } }
        }, cancellationToken);

    public void Dispose() => _producer.Dispose();
}

public sealed class KafkaIngressConsumer(string bootstrapServers, string topic, string consumerGroup) : IIngressConsumer
{
    public async Task RunAsync(Func<SubmitJob, CancellationToken, Task> handler, CancellationToken cancellationToken)
    {
        using var consumer = new ConsumerBuilder<Ignore, byte[]>(new ConsumerConfig
        {
            BootstrapServers = bootstrapServers,
            GroupId = consumerGroup,
            AutoOffsetReset = AutoOffsetReset.Earliest,
            EnableAutoCommit = false
        }).Build();
        consumer.Subscribe(topic);
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var result = await Task.Run(() => consumer.Consume(cancellationToken), cancellationToken);
                var command = JsonSerializer.Deserialize<SubmitJob>(result.Message.Value, Serialization.Json)
                    ?? throw new InvalidOperationException("Ingress event was empty.");
                await handler(command, cancellationToken);
                consumer.Commit(result);
            }
        }
        finally { consumer.Close(); }
    }
}
