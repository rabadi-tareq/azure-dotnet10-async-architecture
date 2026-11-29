// Copyright (c) Microsoft Corporation. All Rights Reserved.
// Licensed under the MIT License.

using Renderer = AsyncTickets.TicketRenderer.Services.TicketRenderer;

namespace AsyncTickets.TicketRenderer.Tests;

public class TicketRenderRequestMessageHandlerTests
{
    [Fact]
    public async Task CompletionIsPublishedOnlyAfterBlobUploadHasFinished()
    {
        // Arrange: the upload takes a while; the completion message must not be sent until it has finished.
        var events = new List<string>();
        var storage = Substitute.For<IImageStorage>();
        storage.StoreImageAsync(Arg.Any<Stream>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            lock (events) { events.Add("upload-started"); }
            await Task.Delay(100);
            lock (events) { events.Add("upload-finished"); }
            return true;
        });

        var context = CreateContextWithRealRenderer(storage, out var getHandler);
        context.Sender.PublishAsync(Arg.Any<TicketRenderCompleteMessage>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            lock (events) { events.Add("completion-published"); }
            return Task.CompletedTask;
        });
        await context.CreateHandler().StartAsync(CancellationToken.None);

        // Act
        await getHandler()(CreateValidRequest(), CancellationToken.None);

        // Assert
        Assert.Equal(["upload-started", "upload-finished", "completion-published"], events);
    }

    [Fact]
    public async Task FailedBlobUpload_PropagatesAndPublishesNoCompletion()
    {
        // Arrange: the upload fails part-way through; no completion may be sent, so the API never learns of a blob.
        var storage = Substitute.For<IImageStorage>();
        storage.StoreImageAsync(Arg.Any<Stream>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<bool>(new IOException("connection lost during upload")));

        var context = CreateContextWithRealRenderer(storage, out var getHandler);
        await context.CreateHandler().StartAsync(CancellationToken.None);

        // Act & Assert: the exception propagates so the processor abandons the message for redelivery.
        await Assert.ThrowsAsync<IOException>(() => getHandler()(CreateValidRequest(), CancellationToken.None));
        await context.Sender.DidNotReceive().PublishAsync(Arg.Any<TicketRenderCompleteMessage>(), Arg.Any<CancellationToken>());
    }

    private static TestContext CreateContextWithRealRenderer(IImageStorage storage, out Func<Func<TicketRenderRequestMessage, CancellationToken, Task>> getHandler)
    {
        Func<TicketRenderRequestMessage, CancellationToken, Task>? captured = null;
        var renderer = new Renderer(Substitute.For<ILogger<Renderer>>(), storage, new TestBarcodeGenerator(615));
        var context = new TestContext(ticketRenderer: renderer);

        context.MessageBus.SubscribeAsync(
            Arg.Any<Func<TicketRenderRequestMessage, CancellationToken, Task>>(),
            Arg.Any<Func<Exception, CancellationToken, Task>>(),
            Arg.Any<string>(),
            Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                captured = callInfo.Arg<Func<TicketRenderRequestMessage, CancellationToken, Task>>();
                return context.Processor;
            });

        getHandler = () => captured!;
        return context;
    }

    private static TicketRenderRequestMessage CreateValidRequest() =>
        new(Guid.NewGuid(),
            new Ticket
            {
                Id = 7,
                User = new(),
                Customer = new() { Email = "customer@example.com" },
                Concert = new()
                {
                    Location = "The Releclouds Arena",
                    Artist = "The Releclouds",
                    StartTime = new DateTimeOffset(2024, 04, 02, 19, 0, 0, TimeSpan.Zero),
                    Price = 42
                }
            },
            "ticket-7.png",
            new DateTime());

    [Fact]
    public async Task StartAsync_WhenNoQueueNameIsSpecified_ShouldNotStart()
    {
        // Arrange
        var options = Options.Create(new MessageBusOptions
        {
            Host = "test-namespace",
            RenderRequestQueueName = null
        });

        var context = new TestContext(options: options);
        var handler = context.CreateHandler();

        // Act
        await handler.StartAsync(CancellationToken.None);

        // Assert
        // Verify that the message bus was not used to subscribe to any queues or create any message senders
        context.MessageBus.DidNotReceive().CreateMessageSender<TicketRenderCompleteMessage>(Arg.Any<string>());
        await context.MessageBus.DidNotReceive().SubscribeAsync(
            Arg.Any<Func<TicketRenderRequestMessage, CancellationToken, Task>>(), 
            Arg.Any<Func<Exception, CancellationToken, Task>>(), 
            Arg.Any<string>(), 
            Arg.Any<CancellationToken>());
    }

    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("test-response-queue", true)]
    [Theory]
    public async Task StartAsync_SenderCalledOnlyIfResponseQueueSupplied(string? responseQueueName, bool senderUsed)
    {
        // Arrange
        var options = Options.Create(new MessageBusOptions
        {
            Host = "test-namespace",
            RenderRequestQueueName = "test-queue",

            // Use a response queue name to verify that the sender is instantiated
            RenderCompleteQueueName = responseQueueName
        });

        var ct = new CancellationToken();
        var context = new TestContext(options: options);
        var handler = context.CreateHandler();

        // Act
        await handler.StartAsync(ct);

        // Assert
        // Verify that the message bus was used to subscribe to the queue
        await context.MessageBus.Received(1).SubscribeAsync(
            Arg.Any<Func<TicketRenderRequestMessage, CancellationToken, Task>>(),
            Arg.Any<Func<Exception, CancellationToken, Task>>(),
            "test-queue",
            ct);

        // Verify that the message bus was used to create a message sender if a response queue name was specified
        context.MessageBus.Received(senderUsed ? 1 : 0).CreateMessageSender<TicketRenderCompleteMessage>(responseQueueName!);
    }

    [InlineData(null, false)]
    [InlineData("test-response-queue", true)]
    [Theory]
    public async Task StartAsync_SubscriptionCallbackShouldCallRenderTicket(string? responseQueueName, bool senderUsed)
    {
        // Arrange
        var options = Options.Create(new MessageBusOptions
        {
            Host = "test-namespace",
            RenderRequestQueueName = "test-queue",

            // Use a response queue name to verify that the sender is instantiated
            RenderCompleteQueueName = responseQueueName
        });

        var context = new TestContext(options: options);
        Func<TicketRenderRequestMessage, CancellationToken, Task>? messageHandler = null;

        context.MessageBus.SubscribeAsync(
            Arg.Any<Func<TicketRenderRequestMessage, CancellationToken, Task>>(), 
            Arg.Any<Func<Exception, CancellationToken, Task>>(), 
            Arg.Any<string>(), 
            Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                // Capture the message handler callback passed to SubscribeAsync so that we can call it
                messageHandler = callInfo.Arg<Func<TicketRenderRequestMessage, CancellationToken, Task>>();
                return context.Processor;
            });

        context.TicketRenderer.RenderTicketAsync(Arg.Any<TicketRenderRequestMessage>(), Arg.Any<CancellationToken>())
            .Returns("outputPath");

        var request = new TicketRenderRequestMessage(Guid.NewGuid(), new Ticket() {  Id = 11 }, "path", new DateTime());
        var ct = new CancellationToken();
        var handler = context.CreateHandler();

        // Act
        await handler.StartAsync(CancellationToken.None);
        messageHandler?.Invoke(request, ct);

        // Assert
        // Verify that the ticket renderer was called with the request and cancellation token
        await context.TicketRenderer.Received(1).RenderTicketAsync(request, ct);
        await context.Sender.Received(senderUsed ? 1 : 0).PublishAsync(Arg.Is<TicketRenderCompleteMessage>(e => e.TicketId == 11 && e.OutputPath.Equals("outputPath")), ct);
    }

    [Fact]
    public async Task StartAsync_RedeliveredRequestProducesCompletionMessageWithSameId()
    {
        // Arrange
        var options = Options.Create(new MessageBusOptions
        {
            Host = "test-namespace",
            RenderRequestQueueName = "test-queue",
            RenderCompleteQueueName = "test-response-queue"
        });

        var context = new TestContext(options: options);
        Func<TicketRenderRequestMessage, CancellationToken, Task>? messageHandler = null;

        context.MessageBus.SubscribeAsync(
            Arg.Any<Func<TicketRenderRequestMessage, CancellationToken, Task>>(),
            Arg.Any<Func<Exception, CancellationToken, Task>>(),
            Arg.Any<string>(),
            Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                messageHandler = callInfo.Arg<Func<TicketRenderRequestMessage, CancellationToken, Task>>();
                return context.Processor;
            });

        context.TicketRenderer.RenderTicketAsync(Arg.Any<TicketRenderRequestMessage>(), Arg.Any<CancellationToken>())
            .Returns("outputPath");

        var request = new TicketRenderRequestMessage(Guid.NewGuid(), new Ticket() { Id = 11 }, "path", new DateTime());
        var handler = context.CreateHandler();
        await handler.StartAsync(CancellationToken.None);

        // Act: the same request is delivered twice
        await messageHandler!(request, CancellationToken.None);
        await messageHandler(request, CancellationToken.None);

        // Assert: both completion messages carry the request's id
        await context.Sender.Received(2).PublishAsync(Arg.Is<TicketRenderCompleteMessage>(m => m.MessageId == request.MessageId), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartAsync_CompletionSendFailure_PropagatesAndRetrySendsSameCompletionMessage()
    {
        // Arrange
        var options = Options.Create(new MessageBusOptions
        {
            Host = "test-namespace",
            RenderRequestQueueName = "test-queue",
            RenderCompleteQueueName = "test-response-queue"
        });

        var context = new TestContext(options: options);
        Func<TicketRenderRequestMessage, CancellationToken, Task>? messageHandler = null;

        context.MessageBus.SubscribeAsync(
            Arg.Any<Func<TicketRenderRequestMessage, CancellationToken, Task>>(),
            Arg.Any<Func<Exception, CancellationToken, Task>>(),
            Arg.Any<string>(),
            Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                messageHandler = callInfo.Arg<Func<TicketRenderRequestMessage, CancellationToken, Task>>();
                return context.Processor;
            });

        context.TicketRenderer.RenderTicketAsync(Arg.Any<TicketRenderRequestMessage>(), Arg.Any<CancellationToken>())
            .Returns("outputPath");

        // The first completion send fails; the second succeeds.
        context.Sender.PublishAsync(Arg.Any<TicketRenderCompleteMessage>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new InvalidOperationException("send failed")), Task.CompletedTask);

        var request = new TicketRenderRequestMessage(Guid.NewGuid(), new Ticket() { Id = 11 }, "path", new DateTime());
        var handler = context.CreateHandler();
        await handler.StartAsync(CancellationToken.None);

        // Act & Assert: the failure propagates so the processor abandons the message for redelivery...
        await Assert.ThrowsAsync<InvalidOperationException>(() => messageHandler!(request, CancellationToken.None));

        // ...and the redelivery re-renders (the blob write is an overwrite) and sends the same completion message.
        await messageHandler!(request, CancellationToken.None);

        await context.TicketRenderer.Received(2).RenderTicketAsync(request, Arg.Any<CancellationToken>());
        await context.Sender.Received(2).PublishAsync(
            Arg.Is<TicketRenderCompleteMessage>(m => m.MessageId == request.MessageId && m.TicketId == 11 && m.OutputPath == "outputPath"),
            Arg.Any<CancellationToken>());
    }

    [InlineData(null, false)]
    [InlineData("test-response-queue", true)]
    [Theory]
    public async Task DisposeAsync_DisposesProcessorAndSenderOnce(string? responseQueueName, bool senderUsed)
    {
        // Arrange
        var options = Options.Create(new MessageBusOptions
        {
            Host = "test-namespace",
            RenderRequestQueueName = "test-queue",

            // Use a response queue name to verify that the sender is instantiated
            RenderCompleteQueueName = responseQueueName
        });

        var context = new TestContext(options: options);
        var handler = context.CreateHandler();

        // Act
        await handler.DisposeAsync();
        await handler.StartAsync(CancellationToken.None);
        await handler.DisposeAsync();
        await handler.DisposeAsync();

        // Assert
        // Verify that the processor and sender were disposed once each
        await context.Processor.Received(1).DisposeAsync();
        await context.Sender.Received(senderUsed ? 1 : 0).DisposeAsync();
    }

    [InlineData(null, false)]
    [InlineData("test-response-queue", true)]
    [Theory]
    public async Task StopAsync_StopsProcessorAndSenderOnce(string? responseQueueName, bool senderUsed)
    {
        // Arrange
        var options = Options.Create(new MessageBusOptions
        {
            Host = "test-namespace",
            RenderRequestQueueName = "test-queue",

            // Use a response queue name to verify that the sender is instantiated
            RenderCompleteQueueName = responseQueueName
        });

        var ct = new CancellationToken();
        var context = new TestContext(options: options);
        var handler = context.CreateHandler();

        // Act
        await handler.StopAsync(ct);
        await handler.StartAsync(CancellationToken.None);
        await handler.StopAsync(ct);

        // Assert
        // Verify that the processor and sender were both stopped (but only after starting)
        await context.Processor.Received(1).StopAsync(ct);
        await context.Sender.Received(senderUsed ? 1 : 0).CloseAsync(ct);
    }
}
