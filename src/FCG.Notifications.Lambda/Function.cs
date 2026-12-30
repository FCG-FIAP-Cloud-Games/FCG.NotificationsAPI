using System.Text.Json;
using Amazon.Lambda.Core;
using Amazon.Lambda.SQSEvents;
using FCG.Notifications.Infrastructure.IoC;
using FCG.Notifications.Infrastructure.Messaging.Processors;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Amazon.Lambda.Serialization.SystemTextJson;

[assembly: LambdaSerializer(typeof(DefaultLambdaJsonSerializer))]

namespace FCG.Notifications.Lambda;

public sealed partial class NotificationsFunction
{
    private static readonly Lazy<ServiceProvider> RootProvider = new(CreateServiceProvider);
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<NotificationsFunction> _logger;

    public NotificationsFunction()
        : this(RootProvider.Value.GetRequiredService<IServiceScopeFactory>(),
            RootProvider.Value.GetRequiredService<ILogger<NotificationsFunction>>())
    {
    }

    public NotificationsFunction(IServiceScopeFactory scopeFactory, ILogger<NotificationsFunction> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    public async Task<SQSBatchResponse> HandleSqsAsync(SQSEvent input, ILambdaContext context)
    {
        ArgumentNullException.ThrowIfNull(input);
        using var timeout = CreateInvocationTimeout(context);
        var failures = new List<SQSBatchResponse.BatchItemFailure>();

        foreach (var message in input.Records)
        {
            timeout.Token.ThrowIfCancellationRequested();
            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<INotificationEventProcessor>()
                    .ProcessAsync(message, timeout.Token);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                LogRecordFailed(_logger, message.MessageId, exception.GetType().Name);
                failures.Add(new SQSBatchResponse.BatchItemFailure { ItemIdentifier = message.MessageId });
            }
        }

        return new SQSBatchResponse(failures);
    }

    public async Task DispatchPendingAsync(JsonElement input, ILambdaContext context)
    {
        using var timeout = CreateInvocationTimeout(context);
        await using var scope = _scopeFactory.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IServerlessNotificationDispatcher>()
            .DispatchPendingAsync(timeout.Token);
    }

    private static CancellationTokenSource CreateInvocationTimeout(ILambdaContext context)
    {
        var remaining = context.RemainingTime - TimeSpan.FromSeconds(5);
        return new CancellationTokenSource(remaining > TimeSpan.Zero ? remaining : TimeSpan.FromSeconds(1));
    }

    private static ServiceProvider CreateServiceProvider()
    {
        var configuration = new ConfigurationBuilder().AddEnvironmentVariables().Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddLogging(logging => logging.AddJsonConsole());
        services.AddNotificationsServerlessInfrastructure(configuration);
        services.AddScoped<IUserCreatedEventProcessor>(provider => provider.GetRequiredService<UserCreatedEventProcessor>());
        services.AddScoped<IPaymentProcessedEventProcessor>(provider => provider.GetRequiredService<PaymentProcessedEventProcessor>());
        services.AddScoped<INotificationEventProcessor, SqsNotificationEventProcessor>();
        services.AddScoped<IServerlessNotificationDispatcher, ScopedNotificationDispatcher>();
        return services.BuildServiceProvider(validateScopes: true);
    }

    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Error, Message = "SQS record failed. MessageId={MessageId}, ExceptionType={ExceptionType}")]
    private static partial void LogRecordFailed(ILogger logger, string messageId, string exceptionType);
}
