using Amazon.Lambda.Serialization.SystemTextJson;
using Amazon.Lambda.SQSEvents;
using FCG.Notifications.Lambda.Bootstrap;
using FCG.Notifications.Lambda.Configuration;
using FCG.Notifications.Lambda.Messaging;
using Microsoft.Extensions.DependencyInjection;

namespace FCG.Notifications.Lambda.UnitTests;

public class FunctionTests
{
    [Fact]
    public async Task Rejeita_evento_nulo() =>
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            NotificationsFunction.FunctionHandler(null!, new TestLambdaContext()));

    [Fact]
    public async Task Rejeita_contexto_nulo() =>
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            NotificationsFunction.FunctionHandler(new SQSEvent { Records = [] }, null!));

    [Fact]
    public async Task Rejeita_colecao_ausente() =>
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            NotificationsFunction.FunctionHandler(new SQSEvent { Records = null! }, new TestLambdaContext()));

    [Fact]
    public async Task Lote_vazio_nao_abre_escopo()
    {
        var response = await NotificationsFunction.ProcessBatchAsync(
            new SQSEvent { Records = [] }, new TestLambdaContext(), () => throw new InvalidOperationException());

        Assert.Empty(response.BatchItemFailures);
    }

    [Fact]
    public async Task Rejeita_registro_nulo() =>
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            NotificationsFunction.FunctionHandler(new SQSEvent { Records = [null!] }, new TestLambdaContext()));

    [Theory]
    [InlineData(null, "{}")]
    [InlineData(" ", "{}")]
    [InlineData("id", null)]
    [InlineData("id", " ")]
    public async Task Rejeita_lote_invalido_antes_do_primeiro_escopo(string? id, string? body)
    {
        var invalid = new SQSEvent.SQSMessage { MessageId = id!, Body = body! };
        var batch = new SQSEvent { Records = [Message("first"), invalid] };

        await Assert.ThrowsAsync<InvalidDataException>(() => NotificationsFunction.ProcessBatchAsync(
            batch, new TestLambdaContext(), () => throw new InvalidOperationException()));
    }

    [Fact]
    public async Task Entrada_real_nao_confirma_sem_encaminhamento_registrado()
    {
        using var input = new MemoryStream(
            """{"Records":[{"messageId":"msg-01","body":"{}"}]}"""u8.ToArray());
        var batch = new DefaultLambdaJsonSerializer().Deserialize<SQSEvent>(input);

        Assert.Equal("msg-01", Assert.Single(batch.Records).MessageId);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            NotificationsFunction.FunctionHandler(batch, new TestLambdaContext()));
        Assert.Contains(nameof(SqsRecordHandler), error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task Encaminha_registros_integros_em_ordem_com_escopos_isolados(int count)
    {
        var context = new TestLambdaContext();
        var records = Enumerable.Range(1, count).Select(i => Message($"msg-{i}")).ToList();
        var seen = new List<ScopeProbe>();
        await using var root = BuildRoot(async (probe, record) =>
        {
            Assert.All(seen, previous => Assert.True(previous.Disposed));
            Assert.Same(records[seen.Count], record);
            seen.Add(probe);
            await Task.Yield();
            Assert.False(probe.Disposed);
        });

        var result = await NotificationsFunction.ProcessBatchAsync(
            new SQSEvent { Records = records }, context, root.CreateAsyncScope);

        Assert.Empty(result.BatchItemFailures);
        Assert.Equal(count, seen.Count);
        var rootOptions = root.GetRequiredService<SqsOptions>();
        Assert.All(seen, probe => Assert.Same(rootOptions, probe.Options));
        Assert.All(seen, probe => Assert.True(probe.Disposed));
        Assert.Equal(count, seen.Distinct().Count());
        Assert.NotEmpty(context.Logs);
        Assert.DoesNotContain(context.Logs, line => line.Contains("privado", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Propaga_excecao_original_descarta_escopos_e_interrompe_lote()
    {
        var context = new TestLambdaContext();
        var batch = new SQSEvent { Records = [Message("1"), Message("2"), Message("3")] };
        var seen = new List<ScopeProbe>();
        var failure = new InvalidOperationException("detalhe privado");
        await using var root = BuildRoot((probe, record) =>
        {
            seen.Add(probe);
            return record.MessageId == "2" ? Task.FromException(failure) : Task.CompletedTask;
        });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            NotificationsFunction.ProcessBatchAsync(batch, context, root.CreateAsyncScope));

        Assert.Same(failure, error);
        Assert.Equal(2, seen.Count);
        Assert.All(seen, probe => Assert.True(probe.Disposed));
        Assert.Contains(context.Logs, line => line.Contains("Falha", StringComparison.Ordinal));
        Assert.DoesNotContain(context.Logs, line => line.Contains("privado", StringComparison.Ordinal));
    }

    private static SQSEvent.SQSMessage Message(string id) => new()
    {
        MessageId = id,
        Body = "conteúdo privado",
        ReceiptHandle = "recibo privado",
        EventSource = "aws:sqs"
    };

    private static ServiceProvider BuildRoot(Func<ScopeProbe, SQSEvent.SQSMessage, Task> process)
    {
        var services = new ServiceCollection();
        services.AddScoped<ScopeProbe>();
        services.AddScoped<SqsRecordHandler>(provider =>
        {
            var probe = provider.GetRequiredService<ScopeProbe>();
            return record => process(probe, record);
        });
        return LambdaBootstrap.Build(services, SqsOptions.Load(_ => null));
    }

    private sealed class ScopeProbe(SqsOptions options) : IAsyncDisposable
    {
        public SqsOptions Options { get; } = options;
        public bool Disposed { get; private set; }

        public async ValueTask DisposeAsync()
        {
            await Task.Yield();
            Disposed = true;
        }
    }
}
