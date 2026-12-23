using Amazon.Lambda.Core;

namespace FCG.Notifications.Lambda.UnitTests;

internal sealed class TestLambdaContext : ILambdaContext, ILambdaLogger
{
    public List<string> Logs { get; } = [];
    public ILambdaLogger Logger => this;
    public void Log(string message) => Logs.Add(message);
    public void LogLine(string message) => Logs.Add(message);

    public string AwsRequestId => "request";
    public IClientContext ClientContext => throw new NotSupportedException();
    public string FunctionName => throw new NotSupportedException();
    public string FunctionVersion => throw new NotSupportedException();
    public ICognitoIdentity Identity => throw new NotSupportedException();
    public string InvokedFunctionArn => throw new NotSupportedException();
    public string LogGroupName => throw new NotSupportedException();
    public string LogStreamName => throw new NotSupportedException();
    public int MemoryLimitInMB => throw new NotSupportedException();
    public TimeSpan RemainingTime { get; set; } = TimeSpan.FromSeconds(5);
}
