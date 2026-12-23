using Amazon.Lambda.Core;
using Amazon.Lambda.Serialization.SystemTextJson;
using Amazon.Lambda.SQSEvents;
using FCG.Notifications.Lambda.Bootstrap;
using FCG.Notifications.Lambda.Messaging;
using Microsoft.Extensions.DependencyInjection;

[assembly: LambdaSerializer(typeof(DefaultLambdaJsonSerializer))]

namespace FCG.Notifications.Lambda;

public sealed class NotificationsFunction
{
    private static readonly TimeSpan ResponseMargin = TimeSpan.FromMilliseconds(500);

    public static Task<SQSBatchResponse> FunctionHandler(SQSEvent sqsEvent, ILambdaContext context) =>
        ProcessBatchAsync(sqsEvent, context, LambdaBootstrap.CreateMessageScope);

    internal static async Task<SQSBatchResponse> ProcessBatchAsync(
        SQSEvent sqsEvent, ILambdaContext context, Func<AsyncServiceScope> createScope)
    {
        ArgumentNullException.ThrowIfNull(sqsEvent);
        ArgumentNullException.ThrowIfNull(context);
        var records = sqsEvent.Records ?? throw new InvalidDataException("Coleção Records ausente.");

        // Sem identificação inequívoca, a resposta parcial não é segura.
        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < records.Count; i++)
        {
            var id = records[i]?.MessageId;
            if (string.IsNullOrEmpty(id) || id.Any(char.IsWhiteSpace) || !ids.Add(id))
                throw new InvalidDataException($"Identificação SQS inválida na posição {i}.");
        }

        var failures = new List<SQSBatchResponse.BatchItemFailure>();
        var next = 0;
        for (; next < records.Count; next++)
        {
            if (context.RemainingTime <= ResponseMargin)
                break;

            var record = records[next];
            var id = record.MessageId;
            if (string.IsNullOrWhiteSpace(record.Body))
            {
                failures.Add(new() { ItemIdentifier = id });
                continue;
            }

            // A inicialização da raiz e a criação do escopo podem invalidar a invocação.
            var scope = createScope();
            try
            {
                await using (scope)
                {
                    var forward = scope.ServiceProvider.GetRequiredService<SqsRecordHandler>();
                    await forward(record);
                }
            }
            catch (OperationCanceledException)
            {
                // O registro corrente também precisa ser reentregue.
                break;
            }
            catch (Exception)
            {
                failures.Add(new() { ItemIdentifier = id });
            }
        }

        var pending = records.Count - next;
        for (; next < records.Count; next++)
            failures.Add(new() { ItemIdentifier = records[next].MessageId });

        context.Logger.LogLine($"Lote SQS. Registros={records.Count} Processados={records.Count - failures.Count} Falhas={failures.Count} Pendentes={pending}");
        return new SQSBatchResponse(failures);
    }
}
