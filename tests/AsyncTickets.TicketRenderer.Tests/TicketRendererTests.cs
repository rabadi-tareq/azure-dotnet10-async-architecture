// Copyright (c) Microsoft Corporation. All Rights Reserved.
// Licensed under the MIT License.

using Renderer = AsyncTickets.TicketRenderer.Services.TicketRenderer;

namespace AsyncTickets.TicketRenderer.Tests;

public class TicketRendererTests
{
    [Fact]
    public async Task RenderTicketAsync_ThrowsPermanentFailureWhenTicketIsInvalid()
    {
        // Arrange
        var requests = new[]
        {
            new TicketRenderRequestMessage(Guid.Empty, null!, "TicketImagePath", new DateTime()),
            new TicketRenderRequestMessage(Guid.Empty, new Ticket { User = new User(), Customer = new Customer() }, "TicketImagePath", new DateTime()),
            new TicketRenderRequestMessage(Guid.Empty, new Ticket { User = new User(), Concert = new Concert() }, "TicketImagePath", new DateTime()),
            new TicketRenderRequestMessage(Guid.Empty, new Ticket { Customer = new Customer(), Concert = new Concert() }, "TicketImagePath", new DateTime()),
        };
        var ticketRenderer = new Renderer(Substitute.For<ILogger<Renderer>>(), Substitute.For<IImageStorage>(), Substitute.For<IBarcodeGenerator>());

        // Act
        var results = requests.Select(r => ticketRenderer.RenderTicketAsync(r, CancellationToken.None));

        // Assert
        foreach (var result in results)
        {
            await Assert.ThrowsAsync<PermanentMessageFailureException>(() => result);
        }
    }

    [InlineData("TicketImagePath", "TicketImagePath")]
    [InlineData(null, "ticket-0.png")]
    [Theory]
    public async Task RenderTicketAsync_ReturnsExpectedPath(string requestPathName, string expectedReturn)
    {
        // Arrange
        var ticket = new Ticket { Id = 0, User = new User(), Customer = new Customer { Email = "a@test.com" }, Concert = GetConcert() };
        var request = new TicketRenderRequestMessage(Guid.NewGuid(), ticket, requestPathName, new DateTime());
        var barcodeGenerator = Substitute.For<IBarcodeGenerator>();
        var imageStorage = Substitute.For<IImageStorage>();
        imageStorage.StoreImageAsync(Arg.Any<Stream>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(true));
        var ticketRenderer = new Renderer(Substitute.For<ILogger<Renderer>>(), imageStorage, barcodeGenerator);

        // Act
        var result = await ticketRenderer.RenderTicketAsync(request, CancellationToken.None);

        // Assert
        Assert.Equal(expectedReturn, result);
        barcodeGenerator.Received(1).GenerateBarcode(ticket);
    }

    [InlineData("TicketImagePath")]
    [InlineData(null)]
    [Theory]
    public async Task RenderTicketAsync_ThrowsWhenStoringImageFails(string requestPathName)
    {
        // Arrange
        var ticket = new Ticket { Id = 0, User = new User(), Customer = new Customer { Email = "a@test.com" }, Concert = GetConcert() };
        var request = new TicketRenderRequestMessage(Guid.NewGuid(), ticket, requestPathName, new DateTime());
        var imageStorage = Substitute.For<IImageStorage>();
        imageStorage.StoreImageAsync(Arg.Any<Stream>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(false));
        var ticketRenderer = new Renderer(Substitute.For<ILogger<Renderer>>(), imageStorage, Substitute.For<IBarcodeGenerator>());

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(() => ticketRenderer.RenderTicketAsync(request, CancellationToken.None));
    }

    [Fact]
    public async Task RenderTicketAsync_StoreImageWithCorrectData()
    {
        // Arrange
        var expectedImage = AsyncTicketsTestHelpers.GetTestImageStream();
        var imagesEquivalent = false;
        var request = new TicketRenderRequestMessage(
            Guid.NewGuid(), 
            new Ticket 
            { 
                Id = 0, 
                User = new(), 
                Customer = new() 
                { 
                    Email = "customer@example.com" 
                }, 
                Concert = new()
                {
                    Location = "The Releclouds Arena",
                    Artist = "The Releclouds",
                    StartTime = new DateTimeOffset(2024, 04, 02, 19, 0, 0, TimeSpan.Zero),
                    Price = 42
                }
            }, "ticket-path.png",
            new DateTime());
        var imageStorage = Substitute.For<IImageStorage>();
        imageStorage.StoreImageAsync(Arg.Any<Stream>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(callInfo =>
        {
            // When StoreImageAsync is called, assert that the image data is correct.
            var actualImage = callInfo.Arg<Stream>();
            imagesEquivalent = AsyncTicketsTestHelpers.AssertStreamsEquivalent(expectedImage, actualImage);
            return Task.FromResult(imagesEquivalent);
        });
        var ticketRenderer = new Renderer(Substitute.For<ILogger<Renderer>>(), imageStorage, new TestBarcodeGenerator(615));

        // Act
        var result = await ticketRenderer.RenderTicketAsync(request, CancellationToken.None);

        // Assert
        await imageStorage.Received(1).StoreImageAsync(Arg.Any<Stream>(), "ticket-path.png", CancellationToken.None);
        Assert.Equal(request.OutputPath, result);
        Assert.True(imagesEquivalent);
    }

    private static Concert GetConcert() =>
        new()
        {
            Artist = "Test Artist",
            Location = "Test Location",
            StartTime = new DateTime(2024, 1, 1, 12, 0, 0),
            Price = 100
        };
}
