using FCG.Notifications.Lambda.Configuration;
using FCG.Notifications.Lambda.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FCG.Notifications.Lambda.Bootstrap;

internal static class LambdaBootstrap
{
    // A raiz pertence ao ambiente da Lambda. Cada mensagem será dona apenas do seu escopo.
    private static readonly Lazy<ServiceProvider> Root = new(() =>
        Build(new ServiceCollection(), SqsOptions.FromEnvironment()));

    internal static AsyncServiceScope CreateMessageScope() => Root.Value.CreateAsyncScope();

    internal static ServiceProvider Build(IServiceCollection services, SqsOptions options)
    {
        services.AddSingleton(options);
        services.AddScoped<SqsEventRouter>();
        services.TryAddScoped<SqsRecordHandler>(provider =>
            provider.GetRequiredService<SqsEventRouter>().RouteAsync);

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });
    }
}
