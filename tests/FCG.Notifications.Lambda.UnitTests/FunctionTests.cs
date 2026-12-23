using Amazon.Lambda.Serialization.SystemTextJson;
using Amazon.Lambda.SQSEvents;

namespace FCG.Notifications.Lambda.UnitTests;

public class FunctionTests
{
    [Fact]
    public void Handler_provisorio_nao_confirma_mensagem_sem_processamento()
    {
        using var input = new MemoryStream(
            """{"Records":[{"messageId":"msg-01","body":"{}"}]}"""u8.ToArray());
        var batch = new DefaultLambdaJsonSerializer().Deserialize<SQSEvent>(input);

        Assert.Equal("msg-01", Assert.Single(batch.Records).MessageId);
        Assert.Throws<NotSupportedException>(() => NotificationsFunction.FunctionHandler(batch));
    }
}
