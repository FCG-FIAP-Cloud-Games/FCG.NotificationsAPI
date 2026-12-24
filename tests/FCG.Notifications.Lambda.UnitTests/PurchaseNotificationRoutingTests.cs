using System.Text.Json.Nodes;
using Amazon.Lambda.SQSEvents;
using FCG.Notifications.Application.Abstractions;
using FCG.Notifications.Application.Messaging.Contracts;
using FCG.Notifications.Application.Notifications;
using FCG.Notifications.Lambda.Bootstrap;
using FCG.Notifications.Lambda.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FCG.Notifications.Lambda.UnitTests;

public class PurchaseNotificationRoutingTests
{
    private const string Queue = "arn:aws:sqs:us-east-1:000000000000:payments";

    private static SQSEvent.SQSMessage Record(string id, string body) =>
        new() { MessageId = id, EventSourceArn = Queue, Body = body };

    private static ServiceProvider Build(Dependencies dependencies)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IUserEmailRepository>(dependencies);
        services.AddSingleton<INotificationSender>(dependencies);
        services.AddSingleton<IPaymentInbox>(dependencies);
        services.AddSingleton<ILogger<PurchaseNotificationProcessor>>(NullLogger<PurchaseNotificationProcessor>.Instance);
        services.AddPurchaseNotifications();
        var options = SqsOptions.Load(key => key == "Sqs__PaymentProcessedQueueArn"
            ? Queue : "arn:aws:sqs:us-east-1:000000000000:users");
        return LambdaBootstrap.Build(services, options);
    }

    [Fact]
    public async Task Lote_misto_confirma_apenas_uma_compra_e_devolve_so_o_item_invalido()
    {
        var dependencies = new Dependencies();
        await using var root = Build(dependencies);
        const string approved = SqsEventRouterTests.PaymentJson;
        var rejected = JsonNode.Parse(approved)!.AsObject();
        rejected["eventId"] = Guid.NewGuid();
        rejected["paymentId"] = Guid.NewGuid();
        rejected["orderId"] = Guid.NewGuid();
        rejected["status"] = "Rejected";
        var batch = new SQSEvent
        {
            Records = [
                Record("recusa", rejected.ToJsonString()),
                Record("invalido", approved.Replace("Approved", "Pending", StringComparison.Ordinal)),
                Record("aprovado", approved),
                Record("reentrega", approved)
            ]
        };

        var result = await NotificationsFunction.ProcessBatchAsync(batch, new TestLambdaContext(), root.CreateAsyncScope);

        Assert.Equal("invalido", Assert.Single(result.BatchItemFailures).ItemIdentifier);
        Assert.Equal(2, dependencies.Completed.Count);
        Assert.Equal(1, dependencies.Lookups);
        Assert.Equal("comprador@example.test", Assert.Single(dependencies.Sent).Recipient);
    }

    [Fact]
    public async Task Pagamento_antes_do_cadastro_falha_e_pode_voltar_apos_a_projecao()
    {
        var dependencies = new Dependencies { HasContact = false };
        await using var root = Build(dependencies);
        var batch = new SQSEvent { Records = [Record("compra", SqsEventRouterTests.PaymentJson)] };
        var failed = await NotificationsFunction.ProcessBatchAsync(batch, new TestLambdaContext(), root.CreateAsyncScope);

        Assert.Equal("compra", Assert.Single(failed.BatchItemFailures).ItemIdentifier);
        Assert.Empty(dependencies.Sent);
        Assert.Equal(1, dependencies.Aborts);

        dependencies.HasContact = true;
        var retry = await NotificationsFunction.ProcessBatchAsync(batch, new TestLambdaContext(), root.CreateAsyncScope);
        Assert.Empty(retry.BatchItemFailures);
        Assert.Single(dependencies.Sent);
    }

    // Simula somente os serviços externos ao fluxo do lote sequencial.
    private sealed class Dependencies : IUserEmailRepository, INotificationSender, IPaymentInbox
    {
        private readonly Dictionary<Guid, Guid> _pending = [];
        public HashSet<Guid> Completed { get; } = [];
        public List<NotificationMessage> Sent { get; } = [];
        public bool HasContact { get; set; } = true;
        public int Lookups { get; private set; }
        public int Aborts { get; private set; }

        public Task<string?> GetEmailAsync(Guid userId, CancellationToken cancellationToken)
        {
            Lookups++;
            return Task.FromResult(HasContact ? "comprador@example.test" : null);
        }

        public Task UpsertAsync(Guid userId, string email, DateTimeOffset updatedAt, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task SendAsync(NotificationMessage message, CancellationToken cancellationToken)
        {
            Sent.Add(message);
            return Task.CompletedTask;
        }

        public Task<PaymentReservation> TryBeginAsync(PaymentProcessedEvent payment, Guid attemptId, CancellationToken cancellationToken)
        {
            if (Completed.Contains(payment.PaymentId)) return Task.FromResult(PaymentReservation.Completed);
            _pending.Add(attemptId, payment.PaymentId);
            return Task.FromResult(PaymentReservation.Acquired);
        }

        public Task CompleteAsync(Guid attemptId, CancellationToken cancellationToken)
        {
            Completed.Add(_pending[attemptId]);
            _pending.Remove(attemptId);
            return Task.CompletedTask;
        }

        public Task AbortAsync(Guid attemptId, CancellationToken cancellationToken)
        {
            _pending.Remove(attemptId);
            Aborts++;
            return Task.CompletedTask;
        }
    }
}
