using FCG.Notifications.Lambda.Configuration;
using Microsoft.Extensions.DependencyInjection;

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

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });
    }
}
