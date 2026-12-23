using FCG.Notifications.Lambda.Bootstrap;
using FCG.Notifications.Lambda.Configuration;
using FCG.Notifications.Lambda.Messaging;
using Microsoft.Extensions.DependencyInjection;

namespace FCG.Notifications.Lambda.UnitTests;

public class LambdaBootstrapTests
{
    [Fact]
    public async Task Inicializacao_sem_configuracao_adianta_apenas_a_raiz_e_bloqueia_roteador()
    {
        var services = new ServiceCollection();
        var options = SqsOptions.Load(_ => null);
        await using var root = LambdaBootstrap.Build(services, options);

        var descriptor = Assert.Single(services, item => item.ServiceType == typeof(SqsOptions));
        await using var scope = root.CreateAsyncScope();
        Assert.Throws<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<SqsRecordHandler>());
        Assert.Equal(ServiceLifetime.Singleton, descriptor.Lifetime);
        Assert.Same(options, root.GetRequiredService<SqsOptions>());
        Assert.Null(options.UserCreatedQueueArn);
        Assert.Null(options.PaymentProcessedQueueArn);
    }

    [Fact]
    public async Task Escopos_de_mensagem_compartilham_a_raiz_e_as_opcoes()
    {
        await using var first = LambdaBootstrap.CreateMessageScope();
        await using var second = LambdaBootstrap.CreateMessageScope();

        Assert.NotSame(first.ServiceProvider, second.ServiceProvider);
        Assert.Same(first.ServiceProvider.GetRequiredService<SqsOptions>(),
            second.ServiceProvider.GetRequiredService<SqsOptions>());
    }

    [Fact]
    public async Task Scoped_e_isolado_e_descartado_por_mensagem_e_transient_por_resolucao()
    {
        var services = new ServiceCollection();
        services.AddScoped<ScopedProbe>();
        services.AddTransient<TransientProbe>();
        await using var root = LambdaBootstrap.Build(services, SqsOptions.Load(_ => null));
        Assert.Throws<InvalidOperationException>(() => root.GetRequiredService<ScopedProbe>());

        ScopedProbe first;
        ScopedProbe second;
        await using (var scope = root.CreateAsyncScope())
        {
            first = scope.ServiceProvider.GetRequiredService<ScopedProbe>();
            Assert.Same(first, scope.ServiceProvider.GetRequiredService<ScopedProbe>());
            Assert.NotSame(scope.ServiceProvider.GetRequiredService<TransientProbe>(),
                scope.ServiceProvider.GetRequiredService<TransientProbe>());

            await using (var other = root.CreateAsyncScope())
            {
                second = other.ServiceProvider.GetRequiredService<ScopedProbe>();
                Assert.NotSame(first, second);
                Assert.False(second.Disposed);
            }

            Assert.True(second.Disposed);
            Assert.False(first.Disposed);
        }

        Assert.True(first.Disposed);
    }

    [Fact]
    public void Construcao_rejeita_singleton_que_captura_scoped()
    {
        var services = new ServiceCollection();
        services.AddScoped<ScopedProbe>();
        services.AddSingleton<InvalidSingleton>();

        Assert.Throws<AggregateException>(() => LambdaBootstrap.Build(services, SqsOptions.Load(_ => null)));
    }

    private sealed class ScopedProbe : IAsyncDisposable
    {
        public bool Disposed { get; private set; }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class TransientProbe;
    private sealed record InvalidSingleton(ScopedProbe Scoped);
}
