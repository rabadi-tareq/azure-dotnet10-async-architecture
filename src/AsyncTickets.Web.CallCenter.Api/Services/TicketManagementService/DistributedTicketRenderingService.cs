// Copyright (c) Microsoft Corporation. All Rights Reserved.
// Licensed under the MIT License.

using AsyncTickets.Models.ConcertContext;
using AsyncTickets.Web.Api.Services.SqlDatabaseConcertRepository;

namespace AsyncTickets.Web.Api.Services.TicketManagementService
{
    /// <summary>
    /// Ticket rendering service that requests rendering from a remote service. Requests are
    /// written to a transactional outbox; TicketRenderOutboxRelay publishes them to the message bus.
    /// </summary>
    public class DistributedTicketRenderingService : ITicketRenderingService
    {
        private readonly ConcertDataContext database;
        private readonly ILogger<DistributedTicketRenderingService> logger;

        public DistributedTicketRenderingService(ConcertDataContext database, ILogger<DistributedTicketRenderingService> logger)
        {
            this.database = database;
            this.logger = logger;
        }

        public bool TryStageTicketImageRequest(Ticket ticket)
        {
            database.OutboxMessages.Add(new OutboxMessage
            {
                Id = Guid.NewGuid(),
                Ticket = ticket,
                CreatedUtc = DateTime.UtcNow
            });
            return true;
        }

        public async Task CreateTicketImageAsync(int ticketId)
        {
            database.OutboxMessages.Add(new OutboxMessage
            {
                Id = Guid.NewGuid(),
                TicketId = ticketId,
                CreatedUtc = DateTime.UtcNow
            });
            await database.SaveChangesAsync();
            logger.LogInformation("Queued ticket rendering request for ticket {TicketId} in the outbox.", ticketId);
        }
    }
}
