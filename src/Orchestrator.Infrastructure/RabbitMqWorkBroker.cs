using System.Text.Json;
using Orchestrator.Application;
using Orchestrator.Domain;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Orchestrator.Infrastructure;

public sealed class RabbitMqWorkBroker : IWorkBroker, IAsyncDisposable
{
    public const string SchedulingQueue = "orchestrator.schedule";
    public const string UrgentQueue = "orchestrator.work.urgent";
    public const string NormalQueue = "orchestrator.work.normal";
    private readonly ConnectionFactory _factory;
    private IConnection? _connection;

    public RabbitMqWorkBroker(string uri) => _factory = new ConnectionFactory { Uri = new Uri(uri), AutomaticRecoveryEnabled = true };

    public Task EnqueueForSchedulingAsync(WorkTask task, CancellationToken cancellationToken) => PublishAsync(SchedulingQueue, task, cancellationToken);
    public Task EnqueueForExecutionAsync(WorkTask task, CancellationToken cancellationToken) =>
        PublishAsync(task.Priority == WorkPriority.Urgent ? UrgentQueue : NormalQueue, task, cancellationToken);

    public Task ConsumeSchedulingAsync(Func<WorkTask, CancellationToken, Task> handler, CancellationToken cancellationToken) =>
        ConsumeAsync(SchedulingQueue, handler, cancellationToken);

    public Task ConsumeExecutionAsync(WorkPriority priority, Func<WorkTask, CancellationToken, Task> handler, CancellationToken cancellationToken) =>
        ConsumeAsync(priority == WorkPriority.Urgent ? UrgentQueue : NormalQueue, handler, cancellationToken);

    private async Task PublishAsync(string queue, WorkTask task, CancellationToken cancellationToken)
    {
        var channel = await CreateChannelAsync(cancellationToken);
        await using (channel.ConfigureAwait(false))
        {
            var body = JsonSerializer.SerializeToUtf8Bytes(task, Serialization.Json);
            var properties = new BasicProperties
            {
                ContentType = "application/json",
                MessageId = task.Id.ToString("N"),
                DeliveryMode = DeliveryModes.Persistent,
                Headers = new Dictionary<string, object?> { ["tenant-id"] = task.TenantId, ["traceparent"] = System.Diagnostics.Activity.Current?.Id ?? string.Empty }
            };
            await channel.BasicPublishAsync(string.Empty, queue, true, properties, body, cancellationToken);
        }
    }

    private async Task ConsumeAsync(string queue, Func<WorkTask, CancellationToken, Task> handler, CancellationToken cancellationToken)
    {
        var channel = await CreateChannelAsync(cancellationToken);
        await channel.BasicQosAsync(0, 8, false, cancellationToken);
        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += async (_, delivery) =>
        {
            try
            {
                var task = JsonSerializer.Deserialize<WorkTask>(delivery.Body.Span, Serialization.Json)
                    ?? throw new InvalidOperationException("Message body was empty.");
                await handler(task, cancellationToken);
                await channel.BasicAckAsync(delivery.DeliveryTag, false, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
            catch
            {
                await channel.BasicNackAsync(delivery.DeliveryTag, false, false, cancellationToken);
            }
        };
        await channel.BasicConsumeAsync(queue, false, consumer, cancellationToken);
        await Task.Delay(Timeout.Infinite, cancellationToken);
    }

    private async Task<IChannel> CreateChannelAsync(CancellationToken cancellationToken)
    {
        _connection ??= await _factory.CreateConnectionAsync(cancellationToken);
        var channel = await _connection.CreateChannelAsync(cancellationToken: cancellationToken);
        var deadLetterArguments = new Dictionary<string, object?> { ["x-queue-type"] = "quorum" };
        await channel.QueueDeclareAsync("orchestrator.deadletter", true, false, false, deadLetterArguments, cancellationToken: cancellationToken);
        var arguments = new Dictionary<string, object?>
        {
            ["x-queue-type"] = "quorum",
            ["x-dead-letter-exchange"] = string.Empty,
            ["x-dead-letter-routing-key"] = "orchestrator.deadletter"
        };
        foreach (var queue in new[] { SchedulingQueue, UrgentQueue, NormalQueue })
            await channel.QueueDeclareAsync(queue, true, false, false, arguments, cancellationToken: cancellationToken);
        return channel;
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null) await _connection.DisposeAsync();
    }
}
