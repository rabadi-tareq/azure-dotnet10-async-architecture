// Copyright (c) Microsoft Corporation. All Rights Reserved.
// Licensed under the MIT License.

using Azure.Messaging.ServiceBus;

namespace AsyncTickets.TicketRenderer.TestHelpers;

public class TestServiceBusReceiver : ServiceBusReceiver
{
    public IList<ServiceBusReceivedMessage> DeadLetters { get; } = [];

    public IList<ServiceBusReceivedMessage> Completed { get; } = [];

    public IList<ServiceBusReceivedMessage> Abandoned { get; } = [];

    public Exception? CompleteException { get; set; }

    public override string FullyQualifiedNamespace => "TestNamespace";

    public override string EntityPath => "TestPath";

    public override Task CompleteMessageAsync(ServiceBusReceivedMessage message, CancellationToken cancellationToken = default)
    {
        if (CompleteException is not null)
        {
            return Task.FromException(CompleteException);
        }

        Completed.Add(message);
        return Task.CompletedTask;
    }

    public override Task AbandonMessageAsync(ServiceBusReceivedMessage message, IDictionary<string, object>? propertiesToModify = null, CancellationToken cancellationToken = default)
    {
        Abandoned.Add(message);
        return Task.CompletedTask;
    }

    public override Task DeadLetterMessageAsync(ServiceBusReceivedMessage message, string deadLetterReason, string? deadLetterErrorDescription = null, CancellationToken cancellationToken = default)
    {
        DeadLetters.Add(message);
        return Task.CompletedTask;
    }
}
