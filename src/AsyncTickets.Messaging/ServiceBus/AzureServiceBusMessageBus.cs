// Copyright (c) Microsoft Corporation. All Rights Reserved.
// Licensed under the MIT License.

using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace AsyncTickets.Messaging.ServiceBus;

/// <summary>
/// Implements message bus functionality using Azure Service Bus.
/// </summary>
internal class AzureServiceBusMessageBus(ILoggerFactory loggerFactory, ServiceBusClient serviceBusClient) : IMessageBus
{
    // The queue lock (LockDuration) is short (1 minute by default); the processor keeps renewing it while a handler runs.
    // Handlers that run longer than this lose the lock and the message is redelivered, so handlers must be idempotent.
    internal static readonly TimeSpan MaxAutoLockRenewalDuration = TimeSpan.FromMinutes(10);

    // This class uses a logger factory so that it can generate the typed loggers
    // needed by the message senders and processors it creates.
    readonly ILogger<AzureServiceBusMessageBus> logger = loggerFactory.CreateLogger<AzureServiceBusMessageBus>();

    public IMessageSender<T> CreateMessageSender<T>(string path)
    {
        logger.LogDebug("Creating message sender for {Namespace}/{Path}.", serviceBusClient.FullyQualifiedNamespace, path);

        // Create an AzureServiceBusMessageSender for the given queue/topic path that can be used to publish messages
        var sender = serviceBusClient.CreateSender(path);
        return new AzureServiceBusMessageSender<T>(loggerFactory.CreateLogger<AzureServiceBusMessageSender<T>>(), sender);
    }

    public async Task<IMessageProcessor> SubscribeAsync<T>(
        Func<T, CancellationToken, Task> messageHandler, 
        Func<Exception, CancellationToken, Task>? errorHandler, 
        string path, 
        CancellationToken cancellationToken)
    {
        logger.LogDebug("Subscribing to messages from {Namespace}/{Path}.", serviceBusClient.FullyQualifiedNamespace, path);
        
        // Create a processor for the given queue that will process incoming messages
        var processor = serviceBusClient.CreateProcessor(path, new ServiceBusProcessorOptions
        {
            // Settlement is explicit: the processor completes, abandons or dead-letters each message itself,
            // so that "no exception" is never silently treated as success for a message that was not handled.
            AutoCompleteMessages = false,

            // PeekLock mode provides reliability in that unsettled messages will be redelivered on failure
            ReceiveMode = ServiceBusReceiveMode.PeekLock,

            // Containerized processors can scale at the container level and need not scale via the processor options
            MaxConcurrentCalls = 1,
            PrefetchCount = 0,

            // Set explicitly rather than relying on the SDK default.
            MaxAutoLockRenewalDuration = MaxAutoLockRenewalDuration
        });

        // Called for each message received by the processor
        processor.ProcessMessageAsync += async args =>
        {
            logger.LogInformation("Processing message {MessageId} from {ServiceBusNamespace}/{Path}", args.Message.MessageId, args.FullyQualifiedNamespace, args.EntityPath);

            // Success completes the message. Invalid or permanently failing messages are dead-lettered immediately.
            // Any other failure abandons the message so it is redelivered; the broker dead-letters it after MaxDeliveryCount.
            try
            {
                try
                {
                    var message = args.Message.Body.ToObjectFromJson<T>();
                    await messageHandler(message, args.CancellationToken);
                    await args.CompleteMessageAsync(args.Message, args.CancellationToken);
                    logger.LogInformation("Successfully processed message {MessageId} from {ServiceBusNamespace}/{Path}", args.Message.MessageId, args.FullyQualifiedNamespace, args.EntityPath);
                }
                catch (JsonException)
                {
                    logger.LogError("Invalid message body for message {MessageId}; could not be deserialized to {Type}", args.Message.MessageId, typeof(T));
                    await args.DeadLetterMessageAsync(args.Message, $"Invalid message body; could not be deserialized to {typeof(T)}", cancellationToken: args.CancellationToken);
                }
                catch (PermanentMessageFailureException ex)
                {
                    logger.LogError(ex, "Message {MessageId} failed permanently and will be dead-lettered", args.Message.MessageId);
                    await args.DeadLetterMessageAsync(args.Message, "Permanent processing failure", ex.Message, args.CancellationToken);
                }
                catch (Exception ex) when (ex is not ServiceBusException { Reason: ServiceBusFailureReason.MessageLockLost })
                {
                    logger.LogError(ex, "Failed to process message {MessageId} (delivery {DeliveryCount}); abandoning for redelivery", args.Message.MessageId, args.Message.DeliveryCount);
                    await args.AbandonMessageAsync(args.Message, cancellationToken: args.CancellationToken);
                }
            }
            catch (ServiceBusException ex) when (ex.Reason == ServiceBusFailureReason.MessageLockLost)
            {
                // The lock expired (for example the handler outlived MaxAutoLockRenewalDuration), so the message can no longer
                // be settled by this consumer. The broker redelivers it; the handler tolerates that because it is idempotent.
                logger.LogWarning(ex, "Lock lost for message {MessageId} (delivery {DeliveryCount}); it will be redelivered", args.Message.MessageId, args.Message.DeliveryCount);
            }
        };

        // Called when an unhandled exception occurs in the processor
        processor.ProcessErrorAsync += async args =>
        {
            logger.LogError(
                args.Exception, 
                "Error processing message from {ServiceBusNamespace}/{Path}: {ErrorSource} - {Exception}", 
                args.FullyQualifiedNamespace, 
                args.EntityPath, 
                args.ErrorSource,
                args.Exception);

            if (errorHandler != null)
            {
                await errorHandler(args.Exception, args.CancellationToken);
            }
        };

        await processor.StartProcessingAsync(cancellationToken);

        return new AzureServiceBusMessageProcessor(loggerFactory.CreateLogger<AzureServiceBusMessageProcessor>(), processor);
    }
}
