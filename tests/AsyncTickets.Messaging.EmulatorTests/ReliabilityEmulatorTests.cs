// Copyright (c) Microsoft Corporation. All Rights Reserved.
// Licensed under the MIT License.

using Azure.Messaging.ServiceBus;
using System.Diagnostics;
using AsyncTickets.Messaging.Messages;
using AsyncTickets.Messaging.ServiceBus;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace AsyncTickets.Messaging.EmulatorTests;

/// <summary>
/// Proves broker-side behavior that in-memory fakes cannot: delivery counting, dead-lettering and lock expiry.
/// The "reliability-test" queue (local/servicebus-config.json) has LockDuration PT10S and MaxDeliveryCount 3.
/// </summary>
public class ReliabilityEmulatorTests
{
    [EmulatorFact]
    public async Task HandlerThatAlwaysThrows_IsRetriedThenDeadLetteredAfterMaxDeliveryCount()
    {
        await using var client = new ServiceBusClient(EmulatorSettings.ConnectionString);
        await DrainAsync(client);

        await using var provider = BuildProvider();
        var bus = provider.GetRequiredService<IMessageBus>();
        var deliveries = 0;

        await using var sender = bus.CreateMessageSender<TicketRenderCompleteMessage>(EmulatorSettings.QueueName);
        var message = new TicketRenderCompleteMessage(Guid.NewGuid(), 1, "path.png", DateTime.UtcNow);
        await sender.PublishAsync(message, CancellationToken.None);

        var processor = await bus.SubscribeAsync<TicketRenderCompleteMessage>(
            (_, _) => { Interlocked.Increment(ref deliveries); throw new InvalidOperationException("render failed"); },
            null,
            EmulatorSettings.QueueName,
            CancellationToken.None);

        try
        {
            await using var dlqReceiver = client.CreateReceiver(EmulatorSettings.QueueName, new ServiceBusReceiverOptions { SubQueue = SubQueue.DeadLetter });
            var deadLettered = await dlqReceiver.ReceiveMessageAsync(TimeSpan.FromSeconds(30));

            Assert.NotNull(deadLettered);
            Assert.Equal(message.MessageId.ToString(), deadLettered.MessageId);
            Assert.Equal("MaxDeliveryCountExceeded", deadLettered.DeadLetterReason);
            Assert.Equal(3, Volatile.Read(ref deliveries));
            await dlqReceiver.CompleteMessageAsync(deadLettered);
        }
        finally
        {
            await processor.StopAsync(CancellationToken.None);
            await processor.DisposeAsync();
        }
    }

    [EmulatorFact]
    public async Task TraceContext_FlowsFromPublisherToConsumer()
    {
        await using var client = new ServiceBusClient(EmulatorSettings.ConnectionString);
        await DrainAsync(client);

        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name.StartsWith("Azure.", StringComparison.Ordinal) || source.Name == "Test.Root",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(listener);

        await using var provider = BuildProvider();
        var bus = provider.GetRequiredService<IMessageBus>();
        var consumerActivity = new TaskCompletionSource<Activity?>(TaskCreationOptions.RunContinuationsAsynchronously);

        var processor = await bus.SubscribeAsync<TicketRenderCompleteMessage>(
            (_, _) => { consumerActivity.TrySetResult(Activity.Current); return Task.CompletedTask; },
            null,
            EmulatorSettings.QueueName,
            CancellationToken.None);

        try
        {
            using var rootSource = new ActivitySource("Test.Root");
            using var root = rootSource.StartActivity("publisher-request");
            Assert.NotNull(root);

            await using var sender = bus.CreateMessageSender<TicketRenderCompleteMessage>(EmulatorSettings.QueueName);
            await sender.PublishAsync(new TicketRenderCompleteMessage(Guid.NewGuid(), 1, "path.png", DateTime.UtcNow), CancellationToken.None);

            var consumed = await consumerActivity.Task.WaitAsync(TimeSpan.FromSeconds(30));

            // The consumer's activity is either a child of the publisher's trace or links to it.
            Assert.NotNull(consumed);
            var sameTrace = consumed.TraceId == root.TraceId
                || consumed.Links.Any(link => link.Context.TraceId == root.TraceId);
            Assert.True(sameTrace, $"Consumer trace {consumed.TraceId} is not connected to publisher trace {root.TraceId}.");
        }
        finally
        {
            await processor.StopAsync(CancellationToken.None);
            await processor.DisposeAsync();
        }
    }

    [EmulatorFact]
    public async Task DeadLetteredMessage_CanBeInspectedAndResubmitted()
    {
        await using var client = new ServiceBusClient(EmulatorSettings.ConnectionString);
        await DrainAsync(client);

        await using (var sender = client.CreateSender(EmulatorSettings.QueueName))
        {
            await sender.SendMessageAsync(new ServiceBusMessage("payload") { MessageId = "dlq-resubmit-test" });
        }

        await using (var receiver = client.CreateReceiver(EmulatorSettings.QueueName))
        {
            var message = await receiver.ReceiveMessageAsync(TimeSpan.FromSeconds(10));
            Assert.NotNull(message);
            await receiver.DeadLetterMessageAsync(message, "TestReason", "test description");
        }

        var manager = new DeadLetterQueueManager(client);
        var peeked = await manager.PeekAsync(EmulatorSettings.QueueName);
        var info = Assert.Single(peeked);
        Assert.Equal("dlq-resubmit-test", info.MessageId);
        Assert.Equal("TestReason", info.Reason);

        Assert.Equal(1, await manager.ResubmitAsync(EmulatorSettings.QueueName));
        Assert.Empty(await manager.PeekAsync(EmulatorSettings.QueueName));

        await using var consumer = client.CreateReceiver(EmulatorSettings.QueueName);
        var resubmitted = await consumer.ReceiveMessageAsync(TimeSpan.FromSeconds(10));
        Assert.NotNull(resubmitted);
        Assert.Equal("dlq-resubmit-test", resubmitted.MessageId);
        Assert.Equal("payload", resubmitted.Body.ToString());
        await consumer.CompleteMessageAsync(resubmitted);
    }

    [EmulatorFact]
    public async Task MessageNotSettledBeforeLockExpires_IsRedeliveredAndStaleLockCannotSettle()
    {
        await using var client = new ServiceBusClient(EmulatorSettings.ConnectionString);
        await DrainAsync(client);

        await using var sender = client.CreateSender(EmulatorSettings.QueueName);
        await sender.SendMessageAsync(new ServiceBusMessage("payload") { MessageId = "lock-expiry-test" });

        await using var receiver = client.CreateReceiver(EmulatorSettings.QueueName);
        var first = await receiver.ReceiveMessageAsync(TimeSpan.FromSeconds(10));
        Assert.NotNull(first);
        Assert.Equal(1, first.DeliveryCount);

        // Simulate a render that outlives the lock (PT10S) without renewing it.
        await Task.Delay(TimeSpan.FromSeconds(12));

        // The stale lock can no longer settle the message...
        var ex = await Assert.ThrowsAsync<ServiceBusException>(() => receiver.CompleteMessageAsync(first));
        Assert.Equal(ServiceBusFailureReason.MessageLockLost, ex.Reason);

        // ...and the broker redelivers the same message, which is why handlers must be idempotent.
        var second = await receiver.ReceiveMessageAsync(TimeSpan.FromSeconds(10));
        Assert.NotNull(second);
        Assert.Equal("lock-expiry-test", second.MessageId);
        Assert.Equal(2, second.DeliveryCount);
        await receiver.CompleteMessageAsync(second);
    }

    private static ServiceProvider BuildProvider()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["MessageBus:ConnectionString"] = EmulatorSettings.ConnectionString,
                ["MessageBus:RenderRequestQueueName"] = EmulatorSettings.QueueName
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddAzureServiceBusMessageBus("MessageBus", null);
        return services.BuildServiceProvider();
    }

    // Removes leftovers from earlier runs so each test starts with an empty queue and dead-letter queue.
    private static async Task DrainAsync(ServiceBusClient client)
    {
        foreach (var subQueue in new[] { SubQueue.None, SubQueue.DeadLetter })
        {
            await using var receiver = client.CreateReceiver(EmulatorSettings.QueueName, new ServiceBusReceiverOptions { SubQueue = subQueue });
            while (true)
            {
                var messages = await receiver.ReceiveMessagesAsync(50, TimeSpan.FromSeconds(1));
                if (messages.Count == 0)
                {
                    break;
                }

                foreach (var message in messages)
                {
                    await receiver.CompleteMessageAsync(message);
                }
            }
        }
    }
}
