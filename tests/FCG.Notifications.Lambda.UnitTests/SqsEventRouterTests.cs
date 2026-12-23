using System.Text.Json.Nodes;
using Amazon.Lambda.Serialization.SystemTextJson;
using Amazon.Lambda.SQSEvents;
using FCG.Notifications.Application.Messaging.Contracts;
using FCG.Notifications.Lambda.Bootstrap;
using FCG.Notifications.Lambda.Configuration;
using FCG.Notifications.Lambda.Messaging;
using Microsoft.Extensions.DependencyInjection;

namespace FCG.Notifications.Lambda.UnitTests;

public class SqsEventRouterTests
{
    private const string Users = "arn:aws:sqs:us-east-1:000000000000:users";
    private const string Payments = "arn:aws:sqs:us-east-1:000000000000:payments";

    internal const string UserJson = """
        {
          "eventId":"11111111-1111-4111-8111-111111111111",
          "correlationId":"22222222-2222-4222-8222-222222222222",
          "occurredAt":"2026-12-18T12:00:00.1234567Z","version":1,
          "userId":"33333333-3333-4333-8333-333333333333",
          "name":"Teste","email":"demo@example.invalid"
        }
        """;

    internal const string PaymentJson = """
        {
          "eventId":"44444444-4444-4444-8444-444444444444",
          "correlationId":"22222222-2222-4222-8222-222222222222",
          "occurredAt":"2026-12-18T09:02:00.1234567-03:00","version":1,
          "userId":"33333333-3333-4333-8333-333333333333",
          "paymentId":"55555555-5555-4555-8555-555555555555",
          "orderId":"66666666-6666-4666-8666-666666666666",
          "gameId":"77777777-7777-4777-8777-777777777777",
          "amount":1234567890.123456789012345678,"currency":"BRL","status":"Approved"
        }
        """;

    private static SqsOptions Options() =>
        SqsOptions.Load(key => key == "Sqs__UserCreatedQueueArn" ? Users : Payments);

    private static SQSEvent Batch(string? arn, string body) => new()
    {
        Records = [new SQSEvent.SQSMessage { EventSourceArn = arn!, MessageId = "record", Body = body }]
    };

    // Verifica a causa exata antes de o handler convertê-la em falha parcial.
    private static async Task RouteAsync(ServiceProvider root, string? arn, string body)
    {
        await using var scope = root.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<SqsRecordHandler>()(Batch(arn, body).Records[0]);
    }

    private static Task<SQSBatchResponse> Run(ServiceProvider root, string? arn, string body,
        TestLambdaContext? context = null) =>
        NotificationsFunction.ProcessBatchAsync(Batch(arn, body), context ?? new TestLambdaContext(), root.CreateAsyncScope);

    [Fact]
    public async Task Envelope_sqs_aws_com_eventSourceARN_e_corpo_pascal_case()
    {
        using var input = new MemoryStream(
            """
            {"Records":[{"messageId":"record","eventSourceARN":"arn:aws:sqs:us-east-1:000000000000:users",
            "body":"{\"EventId\":\"11111111-1111-4111-8111-111111111111\",\"CorrelationId\":\"22222222-2222-4222-8222-222222222222\",\"OccurredAt\":\"2026-12-18T12:00:00Z\",\"Version\":1,\"UserId\":\"33333333-3333-4333-8333-333333333333\",\"Name\":\"Teste\",\"Email\":\"demo@example.invalid\"}"}]}
            """u8.ToArray());
        var batch = new DefaultLambdaJsonSerializer().Deserialize<SQSEvent>(input);
        var received = new List<UserCreatedEvent>();
        var services = new ServiceCollection();
        services.AddScoped<Func<UserCreatedEvent, Task>>(_ => user =>
        {
            received.Add(user);
            return Task.CompletedTask;
        });
        await using var root = LambdaBootstrap.Build(services, Options());
        await NotificationsFunction.ProcessBatchAsync(batch, new TestLambdaContext(), root.CreateAsyncScope);
        Assert.Equal("Teste", Assert.Single(received).Name);
    }

    [Fact]
    public async Task Cadastro_preserva_dados_e_encaminha_apenas_para_processador_correto()
    {
        var received = new List<UserCreatedEvent>();
        var services = new ServiceCollection();
        services.AddScoped<Func<UserCreatedEvent, Task>>(_ => user =>
        {
            received.Add(user);
            return Task.CompletedTask;
        });
        await using var root = LambdaBootstrap.Build(services, Options());
        var context = new TestLambdaContext();
        var result = await Run(root, Users, UserJson, context);

        Assert.Empty(result.BatchItemFailures);
        var user = Assert.Single(received);
        Assert.Equal(Guid.Parse("11111111-1111-4111-8111-111111111111"), user.EventId);
        Assert.Equal(Guid.Parse("22222222-2222-4222-8222-222222222222"), user.CorrelationId);
        Assert.Equal(Guid.Parse("33333333-3333-4333-8333-333333333333"), user.UserId);
        Assert.Equal(1, user.Version);
        Assert.Equal(new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero).AddTicks(1234567), user.OccurredAt);
        Assert.Equal("Teste", user.Name);
        Assert.Equal("demo@example.invalid", user.Email);
        Assert.DoesNotContain(context.Logs, line => line.Contains(user.Email, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Approved", PaymentStatus.Approved)]
    [InlineData("Rejected", PaymentStatus.Rejected)]
    public async Task Pagamento_preserva_status_precisao_e_identificadores(string status, PaymentStatus expected)
    {
        var received = new List<PaymentProcessedEvent>();
        var services = new ServiceCollection();
        services.AddScoped<Func<PaymentProcessedEvent, Task>>(_ => payment =>
        {
            received.Add(payment);
            return Task.CompletedTask;
        });
        await using var root = LambdaBootstrap.Build(services, Options());
        var json = PaymentJson.Replace("Approved", status, StringComparison.Ordinal);
        if (expected == PaymentStatus.Rejected)
            json = json.Replace("status", "Status", StringComparison.Ordinal);

        var result = await Run(root, Payments, json);
        Assert.Empty(result.BatchItemFailures);
        var payment = Assert.Single(received);
        Assert.Equal(expected, payment.Status);
        Assert.Equal(Guid.Parse("44444444-4444-4444-8444-444444444444"), payment.EventId);
        Assert.Equal(Guid.Parse("22222222-2222-4222-8222-222222222222"), payment.CorrelationId);
        Assert.Equal(Guid.Parse("55555555-5555-4555-8555-555555555555"), payment.PaymentId);
        Assert.Equal(Guid.Parse("66666666-6666-4666-8666-666666666666"), payment.OrderId);
        Assert.Equal(Guid.Parse("77777777-7777-4777-8777-777777777777"), payment.GameId);
        Assert.Equal(Guid.Parse("33333333-3333-4333-8333-333333333333"), payment.UserId);
        Assert.Equal(1234567890.123456789012345678m, payment.Amount);
        Assert.Equal("BRL", payment.Currency);
        Assert.Equal(TimeSpan.FromHours(-3), payment.OccurredAt.Offset);
        Assert.Equal(1234567, payment.OccurredAt.Ticks % TimeSpan.TicksPerSecond);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(Users + "-dlq")]
    [InlineData("arn:aws:sqs:us-east-1:000000000000:Users")]
    [InlineData("arn:aws:sqs:us-east-1:111111111111:users")]
    public async Task Origem_exige_arn_integral_antes_de_ler_json(string? arn)
    {
        await using var root = LambdaBootstrap.Build(new ServiceCollection(), Options());
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => RouteAsync(root, arn, "{"));
        Assert.Contains("origem", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Sqs__UserCreatedQueueArn", Users)]
    [InlineData("Sqs__PaymentProcessedQueueArn", Payments)]
    public async Task Roteador_exige_ambas_as_filas(string key, string arn)
    {
        var options = SqsOptions.Load(k => k == key ? arn : null);
        await using var root = LambdaBootstrap.Build(new ServiceCollection(), options);
        await using var scope = root.CreateAsyncScope();
        Assert.Throws<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<SqsRecordHandler>());
    }

    [Theory]
    [InlineData(Users, UserJson)]
    [InlineData(Payments, PaymentJson)]
    public async Task Sem_processador_nao_confirma(string arn, string json)
    {
        await using var root = LambdaBootstrap.Build(new ServiceCollection(), Options());
        var result = await Run(root, arn, json);
        Assert.Equal("record", Assert.Single(result.BatchItemFailures).ItemIdentifier);
    }

    [Theory]
    [InlineData(Users, PaymentJson)]
    [InlineData(Payments, UserJson)]
    [InlineData(Users, "{\"demo@example.invalid\":")]
    [InlineData(Users, "{\"Message\":\"{}\"}")]
    [InlineData(Payments, "[]")]
    public async Task Rejeita_json_invalido_envelope_ou_evento_em_fila_errada(string arn, string json)
    {
        await using var root = LambdaBootstrap.Build(new ServiceCollection(), Options());
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => RouteAsync(root, arn, json));
        Assert.DoesNotContain("demo@example.invalid", error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Users, UserJson)]
    [InlineData(Payments, PaymentJson)]
    public async Task Rejeita_ausencia_de_cada_campo_obrigatorio(string arn, string json)
    {
        await using var root = LambdaBootstrap.Build(new ServiceCollection(), Options());
        var original = JsonNode.Parse(json)!.AsObject();
        foreach (var field in original)
        {
            var incomplete = original.DeepClone().AsObject();
            incomplete.Remove(field.Key);
            await Assert.ThrowsAsync<InvalidDataException>(() => RouteAsync(root, arn, incomplete.ToJsonString()));
        }
    }

    [Theory]
    [InlineData("null")]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("\"0\"")]
    [InlineData("\"Pending\"")]
    [InlineData("\"Approved\",\"Status\":\"Rejected\"")]
    public async Task Rejeita_status_invalido_ou_ambiguo(string status)
    {
        await using var root = LambdaBootstrap.Build(new ServiceCollection(), Options());
        var body = PaymentJson.Replace("\"Approved\"", status, StringComparison.Ordinal);
        await Assert.ThrowsAsync<InvalidDataException>(() => RouteAsync(root, Payments, body));
    }

    [Theory]
    [InlineData(Users, UserJson)]
    [InlineData(Payments, PaymentJson)]
    public async Task Rejeita_versao_incompativel_e_identificadores_vazios(string arn, string json)
    {
        await using var root = LambdaBootstrap.Build(new ServiceCollection(), Options());
        foreach (var key in new[] { "eventId", "correlationId", "userId", "version" })
        {
            var item = JsonNode.Parse(json)!;
            item[key] = key == "version" ? JsonValue.Create(2) : JsonValue.Create(Guid.Empty);
            await Assert.ThrowsAsync<InvalidDataException>(() => RouteAsync(root, arn, item.ToJsonString()));
        }
    }

    [Fact]
    public async Task Falhas_em_todos_os_registros_retornam_ids_sqs_sem_expor_dados()
    {
        var context = new TestLambdaContext();
        var calls = 0;
        var services = new ServiceCollection();
        services.AddScoped<Func<UserCreatedEvent, Task>>(_ => user =>
        {
            calls++;
            throw new InvalidOperationException(user.Email);
        });
        await using var root = LambdaBootstrap.Build(services, Options());
        var batch = Batch(Users, UserJson);
        batch.Records.Add(new SQSEvent.SQSMessage { MessageId = "second", EventSourceArn = Users, Body = UserJson });
        var result = await NotificationsFunction.ProcessBatchAsync(batch, context, root.CreateAsyncScope);
        Assert.Equal(2, calls);
        Assert.Equal(["record", "second"], result.BatchItemFailures.Select(item => item.ItemIdentifier));
        Assert.DoesNotContain(context.Logs, line => line.Contains("demo@example.invalid", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Isola_json_arn_e_versao_invalidos_com_roteador_real()
    {
        var calls = 0;
        var services = new ServiceCollection();
        services.AddScoped<Func<UserCreatedEvent, Task>>(_ => _ =>
        {
            calls++;
            return Task.CompletedTask;
        });
        await using var root = LambdaBootstrap.Build(services, Options());
        var batch = Batch(Users, UserJson);
        batch.Records.AddRange([
            new() { MessageId = "json", EventSourceArn = Users, Body = "{" },
            new() { MessageId = "arn", EventSourceArn = Users + "-other", Body = UserJson },
            new() { MessageId = "version", EventSourceArn = Users,
                Body = UserJson.Replace("\"version\":1", "\"version\":2", StringComparison.Ordinal) },
            new() { MessageId = "last", EventSourceArn = Users, Body = UserJson }
        ]);
        var result = await NotificationsFunction.ProcessBatchAsync(batch, new TestLambdaContext(), root.CreateAsyncScope);
        Assert.Equal(2, calls);
        Assert.Equal(["json", "arn", "version"], result.BatchItemFailures.Select(item => item.ItemIdentifier));
    }

    [Fact]
    public async Task Cancelamento_do_processador_devolve_atual_e_restantes()
    {
        var calls = 0;
        var services = new ServiceCollection();
        services.AddScoped<Func<UserCreatedEvent, Task>>(_ => _ =>
            ++calls == 2 ? throw new OperationCanceledException() : Task.CompletedTask);
        await using var root = LambdaBootstrap.Build(services, Options());
        var batch = Batch(Users, UserJson);
        batch.Records.AddRange([
            new() { MessageId = "current", EventSourceArn = Users, Body = UserJson },
            new() { MessageId = "pending", EventSourceArn = Users, Body = UserJson }
        ]);
        var result = await NotificationsFunction.ProcessBatchAsync(batch, new TestLambdaContext(), root.CreateAsyncScope);
        Assert.Equal(2, calls);
        Assert.Equal(["current", "pending"], result.BatchItemFailures.Select(item => item.ItemIdentifier));
    }
}
