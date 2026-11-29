// Copyright (c) Microsoft Corporation. All Rights Reserved.
// Licensed under the MIT License.

using Microsoft.EntityFrameworkCore;
using AsyncTickets.Web.Api.Services.SqlDatabaseConcertRepository;
using AsyncTickets.Web.CallCenter.Api.Services.TicketManagementService;

namespace AsyncTickets.Web.CallCenter.Api.Tests;

public class TicketRenderOutboxRelayTests
{
    private static async Task<ConcertDataContext> CreateDatabaseWithOutboxAsync(params int[] ticketIds)
    {
        var database = await TestHelpers.CreateTestDatabaseAsync();
        var created = DateTime.UtcNow;
        foreach (var id in ticketIds)
        {
            database.OutboxMessages.Add(new OutboxMessage { Id = Guid.NewGuid(), TicketId = id, CreatedUtc = created.AddSeconds(id) });
        }
        await database.SaveChangesAsync();
        return database;
    }

    [Fact]
    public async Task ProcessBatchAsync_PublishesPendingRowsWithOutboxIdAndMarksProcessed()
    {
        var database = await CreateDatabaseWithOutboxAsync(10, 11);
        var sender = Substitute.For<IMessageSender<TicketRenderRequestMessage>>();
        var ids = database.OutboxMessages.Select(o => o.Id).ToList();

        var count = await TicketRenderOutboxRelay.ProcessBatchAsync(database, sender, Substitute.For<ILogger>(), CancellationToken.None);

        Assert.Equal(2, count);
        await sender.Received(2).PublishAsync(Arg.Is<TicketRenderRequestMessage>(m => ids.Contains(m.MessageId)), Arg.Any<CancellationToken>());
        Assert.All(await database.OutboxMessages.ToListAsync(), o => Assert.NotNull(o.ProcessedUtc));
    }

    [Fact]
    public async Task ProcessBatchAsync_PublishFailure_LeavesRowPendingAndRecordsError()
    {
        var database = await CreateDatabaseWithOutboxAsync(10, 11);
        var sender = Substitute.For<IMessageSender<TicketRenderRequestMessage>>();
        sender.PublishAsync(Arg.Any<TicketRenderRequestMessage>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new InvalidOperationException("broker down")));

        var count = await TicketRenderOutboxRelay.ProcessBatchAsync(database, sender, Substitute.For<ILogger>(), CancellationToken.None);

        Assert.Equal(0, count);
        var rows = await database.OutboxMessages.ToListAsync();
        Assert.All(rows, o => Assert.Null(o.ProcessedUtc));
        Assert.Single(rows, o => o.Attempts == 1 && o.LastError == "broker down");
    }

    [Fact]
    public async Task ProcessBatchAsync_AfterFailureRecovers_PublishesOnNextRun()
    {
        var database = await CreateDatabaseWithOutboxAsync(10);
        var sender = Substitute.For<IMessageSender<TicketRenderRequestMessage>>();
        sender.PublishAsync(Arg.Any<TicketRenderRequestMessage>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new InvalidOperationException("down")), Task.CompletedTask);
        var logger = Substitute.For<ILogger>();

        await TicketRenderOutboxRelay.ProcessBatchAsync(database, sender, logger, CancellationToken.None);
        var count = await TicketRenderOutboxRelay.ProcessBatchAsync(database, sender, logger, CancellationToken.None);

        Assert.Equal(1, count);
        var row = Assert.Single(database.OutboxMessages);
        Assert.NotNull(row.ProcessedUtc);
        Assert.Equal(2, row.Attempts);
    }

    [Fact]
    public async Task ProcessBatchAsync_AlreadyProcessedRows_AreNotPublishedAgain()
    {
        var database = await CreateDatabaseWithOutboxAsync(10);
        var sender = Substitute.For<IMessageSender<TicketRenderRequestMessage>>();
        var logger = Substitute.For<ILogger>();

        await TicketRenderOutboxRelay.ProcessBatchAsync(database, sender, logger, CancellationToken.None);
        await TicketRenderOutboxRelay.ProcessBatchAsync(database, sender, logger, CancellationToken.None);

        await sender.Received(1).PublishAsync(Arg.Any<TicketRenderRequestMessage>(), Arg.Any<CancellationToken>());
    }
}
