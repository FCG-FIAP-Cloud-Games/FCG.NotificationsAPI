using FCG.Notifications.Lambda.Configuration;

namespace FCG.Notifications.Lambda.UnitTests;

public class SqsOptionsTests
{
    private const string UserArn = "arn:aws:sqs:us-east-1:000000000000:users";
    private const string PaymentArn = "arn:aws:sqs:us-east-1:000000000000:payments";

    [Fact]
    public void Carrega_apenas_as_duas_variaveis_previstas()
    {
        var environment = new Dictionary<string, string>
        {
            ["Sqs__UserCreatedQueueArn"] = UserArn,
            ["Sqs__PaymentProcessedQueueArn"] = PaymentArn
        };

        var options = SqsOptions.Load(key => environment[key]);

        Assert.Equal(UserArn, options.UserCreatedQueueArn);
        Assert.Equal(PaymentArn, options.PaymentProcessedQueueArn);
    }

    [Fact]
    public void Aceita_cadastro_sem_exigir_gatilho_de_pagamento()
    {
        var options = SqsOptions.Load(key => key == "Sqs__UserCreatedQueueArn" ? UserArn : null);

        Assert.Equal(UserArn, options.UserCreatedQueueArn);
        Assert.Null(options.PaymentProcessedQueueArn);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("arn:aws:sns:us-east-1:000000000000:users")]
    [InlineData("arn:aws:sqs:us-east-1:123:users")]
    [InlineData("arn:aws:sqs:us-east-1:000000000000:")]
    public void Rejeita_arn_invalido_sem_expor_o_valor(string invalid)
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            SqsOptions.Load(key => key == "Sqs__PaymentProcessedQueueArn" ? invalid : null));

        Assert.Equal("ARN de fila SQS Standard inválido em Sqs__PaymentProcessedQueueArn.", error.Message);
    }

    [Fact]
    public void Rejeita_mesma_fila_para_dois_eventos() =>
        Assert.Throws<InvalidOperationException>(() => SqsOptions.Load(_ => UserArn));
}
