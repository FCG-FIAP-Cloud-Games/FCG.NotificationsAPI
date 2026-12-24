using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Amazon.Lambda.Serialization.SystemTextJson;
using Amazon.Lambda.SQSEvents;
using FCG.Notifications.Application.Messaging.Contracts;
using FCG.Notifications.Lambda.Bootstrap;
using FCG.Notifications.Lambda.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace FCG.Notifications.Lambda.UnitTests;

public sealed class Lam11Tests(ITestOutputHelper output)
{
    private const string OriginalUser = "11111111-1111-4111-8111-111111111111";
    private const string OriginalPayment = "44444444-4444-4444-8444-444444444444";
    private const string Transient = "aaaaaaaa-1111-4111-8111-111111111111";
    private const string Persistent = "bbbbbbbb-1111-4111-8111-111111111111";
    private const string Rejected = "cccccccc-1111-4111-8111-111111111111";
    private const string Correlation = "22222222-2222-4222-8222-222222222222";
    private const string Prefix = "arn:aws:sqs:us-east-1:123456789012:";
    private static readonly DefaultLambdaJsonSerializer Serializer = new();

    // Eventos brutos independentes dos contratos usados pelo desserializador.
    private static Dictionary<string, string> Fixtures(string queue)
    {
        const string user = SqsEventRouterTests.UserJson;
        const string payment = SqsEventRouterTests.PaymentJson;
        return queue == "users" ? new()
        {
            ["user"] = user,
            ["transient"] = user.Replace(OriginalUser, Transient, StringComparison.Ordinal),
            ["persistent"] = user.Replace(OriginalUser, Persistent, StringComparison.Ordinal),
            ["invalid-json"] = "{",
            ["version"] = user.Replace("\"version\":1", "\"version\":2", StringComparison.Ordinal)
        } : new()
        {
            ["approved"] = payment,
            ["rejected"] = payment.Replace(OriginalPayment, Rejected, StringComparison.Ordinal)
                .Replace("Approved", "Rejected", StringComparison.Ordinal),
            ["missing"] = payment.Replace(",\"status\":\"Approved\"", "", StringComparison.Ordinal),
            ["invalid"] = payment.Replace("Approved", "Pending", StringComparison.Ordinal)
        };
    }

    [Theory]
    [InlineData("users")]
    [InlineData("payments")]
    public async Task Entrega_seletiva_por_fila(string queue)
    {
        var container = Environment.GetEnvironmentVariable("FCG_LAM11_CONTAINER");
        var project = container is null ? "lam11-replay" : Environment.GetEnvironmentVariable("FCG_LAM11_PROJECT");
        var options = SqsOptions.Load(key => Prefix + project +
            (key == "Sqs__UserCreatedQueueArn" ? "-users" : "-payments"));
        var arn = queue == "users" ? options.UserCreatedQueueArn! : options.PaymentProcessedQueueArn!;
        var fixtures = Fixtures(queue);
        var remaining = new Dictionary<string, string>(fixtures);
        var delivered = new List<(string Id, string Correlation, string Kind)>();
        var attempts = 0;
        var services = new ServiceCollection();
        services.AddScoped<ScopeMarker>();
        services.AddScoped<Func<UserCreatedEvent, Task>>(_ => user =>
        {
            var id = user.EventId.ToString();
            if (id == Persistent || (id == Transient && ++attempts == 1))
                throw new InvalidOperationException(user.Email);
            delivered.Add((id, user.CorrelationId.ToString(), "user"));
            return Task.CompletedTask;
        });
        services.AddScoped<Func<PaymentProcessedEvent, Task>>(_ => payment =>
        {
            delivered.Add((payment.EventId.ToString(), payment.CorrelationId.ToString(), payment.Status.ToString()));
            return Task.CompletedTask;
        });
        await using var root = LambdaBootstrap.Build(services, options);
        var markers = new List<ScopeMarker>();
        AsyncServiceScope OpenScope()
        {
            var scope = root.CreateAsyncScope();
            markers.Add(scope.ServiceProvider.GetRequiredService<ScopeMarker>());
            return scope;
        }

        using var bridge = container is null ? null : await StartBridgeAsync(container, project!, queue);
        if (bridge is not null)
            await bridge.StandardInput.WriteLineAsync(JsonSerializer.Serialize(fixtures));

        var context = new TestLambdaContext();
        for (var round = 1; round <= 5; round++)
        {
            var envelope = bridge is null
                ? JsonSerializer.Serialize(new { Records = remaining.Select(x => new
                    { messageId = x.Key, body = x.Value, eventSourceARN = arn }) })
                : await ReadLineAsync(bridge);
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(envelope));
            var batch = Serializer.Deserialize<SQSEvent>(input);
            Assert.All(batch.Records, item => Assert.Equal(arn, item.EventSourceArn));
            Assert.Equal(remaining.Values.Order(StringComparer.Ordinal),
                batch.Records.Select(item => item.Body).Order(StringComparer.Ordinal));

            var before = markers.Count;
            var response = await NotificationsFunction.ProcessBatchAsync(batch, context, OpenScope);
            Assert.Equal(before + batch.Records.Count, markers.Count);
            Assert.Equal(markers.Count, markers.Distinct().Count());
            Assert.All(markers, marker => Assert.True(marker.Disposed));

            using var stream = new MemoryStream();
            Serializer.Serialize(response, stream);
            var wire = Encoding.UTF8.GetString(stream.ToArray());
            using var json = JsonDocument.Parse(wire);
            var failed = json.RootElement.GetProperty("batchItemFailures").EnumerateArray()
                .Select(item => item.GetProperty("itemIdentifier").GetString()!).ToArray();
            foreach (var key in new[] { "user", "approved", "rejected" })
                remaining.Remove(key);
            if (round == 2)
                remaining.Remove("transient");
            var expected = batch.Records.Where(item => remaining.ContainsValue(item.Body))
                .Select(item => item.MessageId);
            Assert.Equal(expected.Order(StringComparer.Ordinal), failed.Order(StringComparer.Ordinal));
            output.WriteLine($"{queue} rodada={round} recebidos={batch.Records.Count} falhas={failed.Length}");
            if (bridge is not null)
                await bridge.StandardInput.WriteLineAsync(wire);
        }

        if (bridge is not null)
        {
            var evidence = await ReadLineAsync(bridge);
            var token = TestContext.Current.CancellationToken;
            await bridge.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(10), token);
            Assert.Equal(0, bridge.ExitCode);
            Assert.Equal($"MOTO {queue} DLQ={remaining.Count} source=0", evidence);
            output.WriteLine(evidence);
        }
        Assert.Equal(2, delivered.Count);
        if (queue == "users")
        {
            Assert.Contains((OriginalUser, Correlation, "user"), delivered);
            Assert.Contains((Transient, Correlation, "user"), delivered);
        }
        else
        {
            Assert.Contains((OriginalPayment, Correlation, "Approved"), delivered);
            Assert.Contains((Rejected, Correlation, "Rejected"), delivered);
        }
        Assert.Equal(5, context.Logs.Count);
        Assert.All(context.Logs, line => Assert.Matches(
            @"^Lote SQS\. Registros=\d+ Processados=\d+ Falhas=\d+ Pendentes=0$", line));
    }

    // Entradas negativas independentes. Nunca combinar origens num mesmo mapping.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Recusa_lote_inteiro_sem_rota_ou_sem_processador(bool unknownSource)
    {
        var services = new ServiceCollection();
        var calls = 0;
        if (unknownSource)
            services.AddScoped<Func<UserCreatedEvent, Task>>(_ => _ =>
            {
                calls++;
                return Task.CompletedTask;
            });
        var options = SqsOptions.Load(key => Prefix +
            (key == "Sqs__UserCreatedQueueArn" ? "lam11-users" : "lam11-payments"));
        await using var root = LambdaBootstrap.Build(services, options);
        var arn = unknownSource ? Prefix + "lam11-unknown" : options.UserCreatedQueueArn;
        var batch = new SQSEvent
        {
            Records = Fixtures("users").Take(2).Select(item => new SQSEvent.SQSMessage
            {
                MessageId = item.Key, Body = item.Value, EventSourceArn = arn
            }).ToList()
        };
        var response = await NotificationsFunction.ProcessBatchAsync(batch, new TestLambdaContext(), root.CreateAsyncScope);
        Assert.Equal(0, calls);
        Assert.Equal(batch.Records.Select(x => x.MessageId), response.BatchItemFailures.Select(x => x.ItemIdentifier));
    }

    private static async Task<Process> StartBridgeAsync(string id, string project, string queue)
    {
        Assert.Matches("^[0-9a-f]{64}$", id);
        Assert.Matches("^lam11-[0-9a-f]{32}$", project);
        // Também proteger chamadas diretas de dotnet test com variáveis injetadas.
        var start = new ProcessStartInfo("docker")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            ArgumentList = { "--host", "npipe:////./pipe/dockerDesktopLinuxEngine" }
        };
        start.Environment.Remove("DOCKER_CONTEXT");
        start.ArgumentList.Add("container");
        start.ArgumentList.Add("inspect");
        start.ArgumentList.Add(id);
        using var inspect = Process.Start(start) ?? throw new InvalidOperationException("Docker indisponível.");
        var token = TestContext.Current.CancellationToken;
        using var doc = JsonDocument.Parse(await inspect.StandardOutput.ReadToEndAsync(token));
        await inspect.WaitForExitAsync(token);
        Assert.Equal(0, inspect.ExitCode);
        var info = doc.RootElement[0];
        var config = info.GetProperty("Config");
        var labels = config.GetProperty("Labels");
        Assert.Equal(id, info.GetProperty("Id").GetString());
        Assert.Equal("/" + project, info.GetProperty("Name").GetString());
        Assert.Equal("motoserver/moto:5.1.17", config.GetProperty("Image").GetString());
        Assert.Equal("fcg-notifications-lam11", labels.GetProperty("fcg.lam11.owner").GetString());
        Assert.Equal(project, labels.GetProperty("fcg.lam11.project").GetString());
        Assert.Equal("none", info.GetProperty("HostConfig").GetProperty("NetworkMode").GetString());
        Assert.False(info.GetProperty("HostConfig").GetProperty("Privileged").GetBoolean());
        Assert.Empty(info.GetProperty("Mounts").EnumerateArray());

        start.RedirectStandardInput = true;
        start.StandardInputEncoding = new UTF8Encoding(false);
        start.ArgumentList.Clear();
        foreach (var arg in new[] { "--host", "npipe:////./pipe/dockerDesktopLinuxEngine", "exec",
                     "-i", id, "python", "-u", "/tmp/lam11.py", project, queue })
            start.ArgumentList.Add(arg);
        return Process.Start(start) ?? throw new InvalidOperationException("Docker indisponível.");
    }

    private static async Task<string> ReadLineAsync(Process bridge)
    {
        var line = await bridge.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken)
            .AsTask().WaitAsync(TimeSpan.FromSeconds(45), TestContext.Current.CancellationToken);
        return line ?? throw new InvalidOperationException("Moto encerrou sem comprovar a entrega.");
    }

    private sealed class ScopeMarker : IAsyncDisposable
    {
        public bool Disposed { get; private set; }
        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
