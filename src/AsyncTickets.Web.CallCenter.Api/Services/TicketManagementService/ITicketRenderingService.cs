// Copyright (c) Microsoft Corporation. All Rights Reserved.
// Licensed under the MIT License.

using AsyncTickets.Models.ConcertContext;

namespace AsyncTickets.Web.Api.Services.TicketManagementService
{
    public interface ITicketRenderingService
    {
        public Task CreateTicketImageAsync(int ticketId);

        /// <summary>
        /// Stages a render request in the current unit of work (without saving) so it commits
        /// atomically with the ticket. Returns false if this service does not support staging,
        /// in which case the caller must use CreateTicketImageAsync after saving.
        /// </summary>
        public bool TryStageTicketImageRequest(Ticket ticket) => false;
    }
}
