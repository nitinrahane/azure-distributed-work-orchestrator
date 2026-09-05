using System.Text.Json;
using Azure.Core;
using Azure.Messaging.EventHubs;
using Azure.Messaging.EventHubs.Consumer;
using Azure.Messaging.EventHubs.Producer;
using Azure.Messaging.ServiceBus;
using Orchestrator.Application;
using Orchestrator.Domain;

namespace Orchestrator.Infrastructure;

public sealed class AzureEventHubIngressPublisher(string fullyQualifiedNamespace, string eventHub, TokenCredential credential) : IIngressPublisher, IAsyncDisposable
{
    private readonly EventHubProducerClient _producer = new(fullyQualifiedNamespace, eventHub, credential);

    public async Task PublishAsync(SubmitJob command, CancellationToken cancellationToken)
    {
        using var batch = await _producer.CreateBatchAsync(cancellationToken);
        var data = new EventData(new BinaryData(JsonSerializer.SerializeToUtf8Bytes(command, Serialization.Json)));
        data.Properties["tenant-id"] = command.TenantId;
        data.Properties["traceparent"] = System.Diagnostics.Activity.Current?.Id ?? string.Empty;
        if (!batch.TryAdd(data)) throw new InvalidOperationException("Ingress event exceeds Event Hubs batch limits.");
        await _producer.SendAsync(batch, cancellationToken);
    }

    public ValueTask DisposeAsync() => _producer.DisposeAsync();
}

public sealed class AzureEventHubIngressConsumer(string fullyQualifiedNamespace, string eventHub, string consumerGroup, TokenCredential credential) : IIngressConsumer
{
    public async Task RunAsync(Func<SubmitJob, CancellationToken, Task> handler, CancellationToken cancellationToken)
    {
        await using var consumer = new EventHubConsumerClient(consumerGroup, fullyQualifiedNamespace, eventHub, credential);
        await foreach (var partitionEvent in consumer.ReadEventsAsync(cancellationToken))
        {
            if (partitionEvent.Data is null) continue;
            var command = partitionEvent.Data.EventBody.ToObjectFromJson<SubmitJob>(Serialization.Json)
                ?? throw new InvalidOperationException("Ingress event was empty.");
            await handler(command, cancellationToken);
        }
    }
}

public sealed class AzureServiceBusWorkBroker(string fullyQualifiedNamespace, TokenCredential credential) : IWorkBroker, IAsyncDisposable
{
    private readonly ServiceBusClient _client = new(fullyQualifiedNamespace, credential);
    public Task EnqueueForSchedulingAsync(WorkTask task, CancellationToken cancellationToken) => SendAsync("schedule", task, cancellationToken);
    public Task EnqueueForExecutionAsync(WorkTask task, CancellationToken cancellationToken) => SendAsync(task.Priority == WorkPriority.Urgent ? "work-urgent" : "work-normal", task, cancellationToken);
    public Task ConsumeSchedulingAsync(Func<WorkTask, CancellationToken, Task> handler, CancellationToken cancellationToken) => ConsumeAsync("schedule", handler, cancellationToken);
    public Task ConsumeExecutionAsync(WorkPriority priority, Func<WorkTask, CancellationToken, Task> handler, CancellationToken cancellationToken) => ConsumeAsync(priority == WorkPriority.Urgent ? "work-urgent" : "work-normal", handler, cancellationToken);

    private async Task SendAsync(string queue, WorkTask task, CancellationToken cancellationToken)
    {
        await using var sender = _client.CreateSender(queue);
        var message = new ServiceBusMessage(new BinaryData(JsonSerializer.SerializeToUtf8Bytes(task, Serialization.Json)))
        {
            ContentType = "application/json",
            MessageId = task.Id.ToString("N"),
            CorrelationId = task.JobId.ToString("N"),
            Subject = task.Priority.ToString()
        };
        message.ApplicationProperties["tenant-id"] = task.TenantId;
        await sender.SendMessageAsync(message, cancellationToken);
    }

    private async Task ConsumeAsync(string queue, Func<WorkTask, CancellationToken, Task> handler, CancellationToken cancellationToken)
    {
        await using var processor = _client.CreateProcessor(queue, new ServiceBusProcessorOptions { AutoCompleteMessages = false, MaxConcurrentCalls = 8, PrefetchCount = 16 });
        processor.ProcessMessageAsync += async args =>
        {
            var task = args.Message.Body.ToObjectFromJson<WorkTask>(Serialization.Json)
                ?? throw new InvalidOperationException("Work message was empty.");
            await handler(task, args.CancellationToken);
            await args.CompleteMessageAsync(args.Message, args.CancellationToken);
        };
        processor.ProcessErrorAsync += _ => Task.CompletedTask;
        await processor.StartProcessingAsync(cancellationToken);
        await Task.Delay(Timeout.Infinite, cancellationToken);
    }

    public ValueTask DisposeAsync() => _client.DisposeAsync();
}
