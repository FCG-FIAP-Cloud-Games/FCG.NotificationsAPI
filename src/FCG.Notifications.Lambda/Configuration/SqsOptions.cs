namespace FCG.Notifications.Lambda.Configuration;

internal sealed class SqsOptions
{
    private const string UserCreatedKey = "Sqs__UserCreatedQueueArn";
    private const string PaymentProcessedKey = "Sqs__PaymentProcessedQueueArn";

    private SqsOptions(string? userCreated, string? paymentProcessed)
    {
        UserCreatedQueueArn = ValidateArn(userCreated, UserCreatedKey);
        PaymentProcessedQueueArn = ValidateArn(paymentProcessed, PaymentProcessedKey);

        if (userCreated is not null && string.Equals(userCreated, paymentProcessed, StringComparison.Ordinal))
            throw new InvalidOperationException("As filas de cadastro e pagamento devem ser distintas.");
    }

    public string? UserCreatedQueueArn { get; }
    public string? PaymentProcessedQueueArn { get; }

    internal static SqsOptions FromEnvironment() => Load(Environment.GetEnvironmentVariable);

    internal static SqsOptions Load(Func<string, string?> read) =>
        new(read(UserCreatedKey), read(PaymentProcessedKey));

    private static string? ValidateArn(string? value, string key)
    {
        // A configuração de cada gatilho é opcional enquanto o handler é provisório.
        if (value is null)
            return null;

        var parts = value.Split(':');
        if (parts is not ["arn", _, "sqs", _, _, _] ||
            !IsSegment(parts[1]) || !IsSegment(parts[3]) ||
            parts[4].Length != 12 || !parts[4].All(char.IsAsciiDigit) ||
            parts[5].Length is < 1 or > 80 ||
            !parts[5].All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            throw new InvalidOperationException($"ARN de fila SQS Standard inválido em {key}.");

        return value;
    }

    private static bool IsSegment(string value) =>
        value.Length > 0 && value.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');
}
