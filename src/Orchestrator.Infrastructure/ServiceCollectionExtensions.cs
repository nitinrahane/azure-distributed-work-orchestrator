using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Orchestrator.Application;

namespace Orchestrator.Infrastructure;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddOrchestratorInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var postgres = Required(configuration, "POSTGRES_CONNECTION");
        var redis = Required(configuration, "REDIS_CONNECTION");
        services.AddSingleton(new PostgresJobStore(postgres));
        services.AddSingleton<IJobStore>(sp => sp.GetRequiredService<PostgresJobStore>());
        services.AddSingleton<IRateLimitCoordinator>(new RedisRateLimitCoordinator(redis));
        services.AddSingleton<IClock, SystemClock>();

        var mode = configuration["INFRASTRUCTURE_MODE"] ?? "Local";
        if (mode.Equals("Azure", StringComparison.OrdinalIgnoreCase))
        {
            var credential = CreateManagedIdentityCredential(configuration);
            services.AddSingleton<TokenCredential>(credential);
            services.AddSingleton<IIngressPublisher>(new AzureEventHubIngressPublisher(
                Required(configuration, "EVENTHUB_NAMESPACE"), Required(configuration, "EVENTHUB_NAME"), credential));
            services.AddSingleton<IIngressConsumer>(new AzureEventHubIngressConsumer(
                Required(configuration, "EVENTHUB_NAMESPACE"), Required(configuration, "EVENTHUB_NAME"),
                configuration["EVENTHUB_CONSUMER_GROUP"] ?? "orchestrator", credential));
            services.AddSingleton<IWorkBroker>(new AzureServiceBusWorkBroker(Required(configuration, "SERVICEBUS_NAMESPACE"), credential));
        }
        else
        {
            var bootstrap = configuration["KAFKA_BOOTSTRAP_SERVERS"] ?? "localhost:19092";
            var topic = configuration["INGRESS_TOPIC"] ?? "work-ingress";
            services.AddSingleton<IIngressPublisher>(new KafkaIngressPublisher(bootstrap, topic));
            services.AddSingleton<IIngressConsumer>(new KafkaIngressConsumer(bootstrap, topic, "orchestrator-ingress"));
            services.AddSingleton<IWorkBroker>(new RabbitMqWorkBroker(configuration["RABBITMQ_URI"] ?? "amqp://guest:guest@localhost:5672"));
        }
        return services;
    }

    private static ManagedIdentityCredential CreateManagedIdentityCredential(IConfiguration configuration)
    {
        var clientId = Required(configuration, "AZURE_CLIENT_ID");
        return new ManagedIdentityCredential(ManagedIdentityId.FromUserAssignedClientId(clientId));
    }

    private static string Required(IConfiguration configuration, string name) =>
        configuration[name] ?? throw new InvalidOperationException($"Required configuration '{name}' is missing.");
}
