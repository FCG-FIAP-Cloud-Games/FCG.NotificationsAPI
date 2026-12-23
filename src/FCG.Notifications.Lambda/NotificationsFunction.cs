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
    public static Task<SQSBatchResponse> FunctionHandler(SQSEvent sqsEvent, ILambdaContext context) =>
        ProcessBatchAsync(sqsEvent, context, LambdaBootstrap.CreateMessageScope);

    internal static async Task<SQSBatchResponse> ProcessBatchAsync(
        SQSEvent sqsEvent, ILambdaContext context, Func<AsyncServiceScope> createScope)
    {
        ArgumentNullException.ThrowIfNull(sqsEvent);
        ArgumentNullException.ThrowIfNull(context);
        var records = sqsEvent.Records ?? throw new InvalidDataException("Coleção Records ausente.");

        context.Logger.LogLine($"Lote SQS recebido. Registros={records.Count}");
        // Validar o lote antes de produzir efeitos que se repetiriam em uma nova tentativa.
        for (var i = 0; i < records.Count; i++)
        {
            var record = records[i];
            if (record is null || string.IsNullOrWhiteSpace(record.MessageId) ||
                string.IsNullOrWhiteSpace(record.Body))
                throw new InvalidDataException($"Registro SQS inválido na posição {i}.");
        }

        for (var i = 0; i < records.Count; i++)
        {
            try
            {
                await using var scope = createScope();
                // Sem o encaminhamento da LAM-05, a resolução obrigatória falha o lote.
                var forward = scope.ServiceProvider.GetRequiredService<SqsRecordHandler>();
                await forward(records[i]);
            }
            catch (Exception)
            {
                context.Logger.LogLine($"Falha no lote SQS. Posição={i}");
                throw;
            }
        }

        context.Logger.LogLine($"Lote SQS concluído. Registros={records.Count}");
        return new SQSBatchResponse([]);
    }
}
