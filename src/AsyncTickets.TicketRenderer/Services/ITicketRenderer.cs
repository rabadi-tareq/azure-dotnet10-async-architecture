// Copyright (c) Microsoft Corporation. All Rights Reserved.
// Licensed under the MIT License.

using AsyncTickets.Messaging.Messages;

namespace AsyncTickets.TicketRenderer.Services;

public interface ITicketRenderer
{
    /// <summary>
    /// Renders a ticket and returns the path to the rendered image.
    /// </summary>
    /// <param name="request">A message definition describing the ticket to render.</param>
    /// <returns>The path to the rendered ticket in storage.</returns>
    /// <exception cref="AsyncTickets.Messaging.PermanentMessageFailureException">The request can never be rendered (invalid ticket).</exception>
    /// <exception cref="InvalidOperationException">The image could not be stored; the request may succeed if retried.</exception>
    Task<string> RenderTicketAsync(TicketRenderRequestMessage request, CancellationToken cancellation);
}
