// Copyright (c) Microsoft Corporation. All Rights Reserved.
// Licensed under the MIT License.

using AsyncTickets.Models.ConcertContext;

namespace AsyncTickets.Web.Api.Services.SqlDatabaseConcertRepository
{
    /// <summary>
    /// Transactional outbox row. Written in the same transaction as the ticket and
    /// later relayed to the render request queue. Id is used as the Service Bus MessageId.
    /// </summary>
    public class OutboxMessage
    {
        public Guid Id { get; set; }

        public int TicketId { get; set; }

        public Ticket? Ticket { get; set; }

        public DateTime CreatedUtc { get; set; }

        public DateTime? ProcessedUtc { get; set; }

        public int Attempts { get; set; }

        public string? LastError { get; set; }
    }
}
