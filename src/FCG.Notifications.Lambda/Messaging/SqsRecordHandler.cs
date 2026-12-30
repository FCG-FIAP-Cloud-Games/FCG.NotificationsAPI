using Amazon.Lambda.SQSEvents;

namespace FCG.Notifications.Lambda.Messaging;

internal delegate Task SqsRecordHandler(SQSEvent.SQSMessage record);
