// Copyright (c) Microsoft Corporation. All Rights Reserved.
// Licensed under the MIT License.

using Azure.Messaging.ServiceBus;

namespace AsyncTickets.Messaging.ServiceBus;

/// <summary>Summary of a dead-lettered message.</summary>
public sealed record DeadLetterInfo(
    string? MessageId,
    string? Reason,
    string? Description,
    int DeliveryCount,
    DateTimeOffset EnqueuedTime);

/// <summary>
/// Minimal dead-letter queue tooling: inspect (peek) and resubmit dead-lettered messages to the source queue.
/// Resubmit sends a copy first and completes the dead-letter message afterwards, so a crash in between
/// can produce a duplicate (never a loss); consumers are idempotent.
/// </summary>
public sealed class DeadLetterQueueManager(ServiceBusClient client)
{
    public async Task<IReadOnlyList<DeadLetterInfo>> PeekAsync(string queueName, int maxMessages = 50, CancellationToken cancellationToken = default)
    {
        await using var receiver = client.CreateReceiver(queueName, new ServiceBusReceiverOptions { SubQueue = SubQueue.DeadLetter });
        var messages = await receiver.PeekMessagesAsync(maxMessages, cancellationToken: cancellationToken);
        return messages
            .Select(m => new DeadLetterInfo(m.MessageId, m.DeadLetterReason, m.DeadLetterErrorDescription, m.DeliveryCount, m.EnqueuedTime))
            .ToList();
    }

    /// <summary>Resubmits up to maxMessages dead-lettered messages to the source queue. Returns the number resubmitted.</summary>
    public async Task<int> ResubmitAsync(string queueName, int maxMessages = 50, CancellationToken cancellationToken = default)
    {
        await using var receiver = client.CreateReceiver(queueName, new ServiceBusReceiverOptions { SubQueue = SubQueue.DeadLetter });
        await using var sender = client.CreateSender(queueName);

        var resubmitted = 0;
        while (resubmitted < maxMessages)
        {
            var message = await receiver.ReceiveMessageAsync(TimeSpan.FromSeconds(2), cancellationToken);
            if (message is null)
            {
                break;
            }

            var copy = new ServiceBusMessage(message)
            {
                MessageId = message.MessageId
            };
            await sender.SendMessageAsync(copy, cancellationToken);
            await receiver.CompleteMessageAsync(message, cancellationToken);
            resubmitted++;
        }

        return resubmitted;
    }
}
