using Amazon.Lambda.Core;
using Amazon.Lambda.Serialization.SystemTextJson;
using Amazon.Lambda.SQSEvents;

[assembly: LambdaSerializer(typeof(DefaultLambdaJsonSerializer))]

namespace FCG.Notifications.Lambda;

public sealed class NotificationsFunction
{
    // Até a LAM-04, falhar o lote inteiro evita confirmar mensagens sem processamento.
    public static SQSBatchResponse FunctionHandler(SQSEvent sqsEvent) =>
        throw new NotSupportedException("Processamento SQS ainda indisponível.");
}
