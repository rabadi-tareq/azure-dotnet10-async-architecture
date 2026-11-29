// Copyright (c) Microsoft Corporation. All Rights Reserved.
// Licensed under the MIT License.

using Microsoft.EntityFrameworkCore;
using AsyncTickets.Web.Api.Services.SqlDatabaseConcertRepository;

namespace AsyncTickets.Web.CallCenter.Api.Tests;

public class DistributedTicketRenderingServiceTests
{
    [Fact]
    public async Task CreateTicketImageAsync_WritesOutboxRow()
    {
        var database = await TestHelpers.CreateTestDatabaseAsync();
        var logger = Substitute.For<ILogger<DistributedTicketRenderingService>>();
        var service = new DistributedTicketRenderingService(database, logger);

        await service.CreateTicketImageAsync(11);

        var row = Assert.Single(database.OutboxMessages);
        Assert.Equal(11, row.TicketId);
        Assert.Null(row.ProcessedUtc);
    }

    [Fact]
    public async Task TryStageTicketImageRequest_DoesNotSaveUntilCallerSaves()
    {
        var database = await TestHelpers.CreateTestDatabaseAsync();
        var logger = Substitute.For<ILogger<DistributedTicketRenderingService>>();
        ITicketRenderingService service = new DistributedTicketRenderingService(database, logger);
        var ticket = database.Tickets.First(t => t.Id == 11);

        Assert.True(service.TryStageTicketImageRequest(ticket));
        Assert.Empty(await database.OutboxMessages.AsNoTracking().ToListAsync());

        await database.SaveChangesAsync();
        Assert.Single(await database.OutboxMessages.AsNoTracking().ToListAsync());
    }
}
