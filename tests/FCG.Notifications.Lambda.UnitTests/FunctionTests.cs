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
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData(" id")]
    [InlineData("first")]
    public async Task Rejeita_lote_invalido_antes_do_primeiro_escopo(string? id)
    {
        var invalid = Message(id!);
        var batch = new SQSEvent { Records = [Message("first"), invalid] };

        await Assert.ThrowsAsync<InvalidDataException>(() => NotificationsFunction.ProcessBatchAsync(
            batch, new TestLambdaContext(), () => throw new InvalidOperationException()));
    }

    [Fact]
    public async Task Entrada_aws_sem_origem_nao_confirma_mensagem()
    {
        using var input = new MemoryStream(
            """{"Records":[{"messageId":"msg-01","body":"{}"}]}"""u8.ToArray());
        var batch = new DefaultLambdaJsonSerializer().Deserialize<SQSEvent>(input);

        Assert.Equal("msg-01", Assert.Single(batch.Records).MessageId);
        var result = await NotificationsFunction.FunctionHandler(batch, new TestLambdaContext());
        Assert.Equal("msg-01", Assert.Single(result.BatchItemFailures).ItemIdentifier);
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
    public async Task Isola_falha_intermediaria_descarta_escopos_e_serializa_resposta_aws()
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

        var result = await NotificationsFunction.ProcessBatchAsync(batch, context, root.CreateAsyncScope);
        using var output = new MemoryStream();
        new DefaultLambdaJsonSerializer().Serialize(result, output);
        var json = System.Text.Json.Nodes.JsonNode.Parse(output.ToArray());
        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(
            System.Text.Json.Nodes.JsonNode.Parse("""{"batchItemFailures":[{"itemIdentifier":"2"}]}"""), json));
        Assert.Equal(3, seen.Count);
        Assert.All(seen, probe => Assert.True(probe.Disposed));
        Assert.Contains(context.Logs, line => line.Contains("Processados=2 Falhas=1", StringComparison.Ordinal));
        Assert.DoesNotContain(context.Logs, line => line.Contains("privado", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public async Task Corpo_invalido_falha_sem_impedir_proxima_mensagem(string? body)
    {
        var batch = new SQSEvent { Records = [Message("bad"), Message("ok")] };
        batch.Records[0].Body = body!;
        var calls = new List<string>();
        await using var root = BuildRoot((_, record) =>
        {
            calls.Add(record.MessageId);
            return Task.CompletedTask;
        });
        var result = await NotificationsFunction.ProcessBatchAsync(batch, new TestLambdaContext(), root.CreateAsyncScope);
        Assert.Equal("bad", Assert.Single(result.BatchItemFailures).ItemIdentifier);
        Assert.Equal("ok", Assert.Single(calls));
    }

    [Fact]
    public async Task Falha_na_inicializacao_da_raiz_invalida_invocacao()
    {
        var batch = new SQSEvent { Records = [Message("1")] };
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            NotificationsFunction.ProcessBatchAsync(batch, new TestLambdaContext(),
                () => throw new InvalidOperationException("Inicialização indisponível.")));
    }

    [Fact]
    public async Task Falha_na_resolucao_do_handler_nao_confirma_registro()
    {
        var services = new ServiceCollection();
        var calls = 0;
        services.AddScoped<SqsRecordHandler>(_ => ++calls == 1
            ? throw new InvalidOperationException()
            : _ => Task.CompletedTask);
        await using var root = LambdaBootstrap.Build(services, SqsOptions.Load(_ => null));
        var batch = new SQSEvent { Records = [Message("1"), Message("2")] };
        var result = await NotificationsFunction.ProcessBatchAsync(batch, new TestLambdaContext(), root.CreateAsyncScope);
        Assert.Equal("1", Assert.Single(result.BatchItemFailures).ItemIdentifier);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Descarte_assincrono_com_falha_impede_confirmacao_apenas_do_registro_afetado()
    {
        var batch = new SQSEvent { Records = [Message("1"), Message("2")] };
        await using var root = BuildRoot((probe, record) =>
        {
            probe.FailOnDispose = record.MessageId == "1";
            return Task.CompletedTask;
        });
        var result = await NotificationsFunction.ProcessBatchAsync(batch, new TestLambdaContext(), root.CreateAsyncScope);
        Assert.Equal("1", Assert.Single(result.BatchItemFailures).ItemIdentifier);
    }

    [Fact]
    public async Task Tempo_insuficiente_devolve_pendentes_sem_abrir_novos_escopos()
    {
        var context = new TestLambdaContext();
        var batch = new SQSEvent { Records = [Message("1"), Message("2"), Message("3")] };
        var calls = 0;
        await using var root = BuildRoot((_, _) =>
        {
            context.RemainingTime = TimeSpan.FromMilliseconds(100);
            return Task.CompletedTask;
        });
        var result = await NotificationsFunction.ProcessBatchAsync(batch, context, () =>
        {
            calls++;
            return root.CreateAsyncScope();
        });
        Assert.Equal(1, calls);
        Assert.Equal(["2", "3"], result.BatchItemFailures.Select(item => item.ItemIdentifier));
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
        public bool FailOnDispose { get; set; }

        public async ValueTask DisposeAsync()
        {
            await Task.Yield();
            Disposed = true;
            if (FailOnDispose)
                throw new InvalidOperationException("Falha no descarte.");
        }
    }
}
