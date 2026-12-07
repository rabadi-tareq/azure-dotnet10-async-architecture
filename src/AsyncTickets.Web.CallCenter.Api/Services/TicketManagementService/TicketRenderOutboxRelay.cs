// Copyright (c) Microsoft Corporation. All Rights Reserved.
// Licensed under the MIT License.

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using AsyncTickets.Messaging;
using AsyncTickets.Messaging.Messages;
using AsyncTickets.Web.Api.Services.SqlDatabaseConcertRepository;

namespace AsyncTickets.Web.CallCenter.Api.Services.TicketManagementService
{
    /// <summary>
    /// Relays pending transactional outbox rows to the render request queue.
    /// Delivery is at-least-once: if the process dies after publishing but before marking the row
    /// processed, the row is published again with the same MessageId. Renderer consumers are idempotent.
    /// Processed rows are not cleaned up (out of scope).
    /// </summary>
    internal sealed class TicketRenderOutboxRelay : BackgroundService
    {
        private const int BatchSize = 20;
        internal const int MaxAttempts = 10;
        private static readonly TimeSpan ProcessedRetention = TimeSpan.FromDays(7);
        private static readonly TimeSpan CleanupInterval = TimeSpan.FromHours(1);
        private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
        private DateTime lastCleanupUtc = DateTime.MinValue;

        private readonly IServiceProvider serviceProvider;
        private readonly IOptions<MessageBusOptions> options;
        private readonly IMessageBus messageBus;
        private readonly ILogger<TicketRenderOutboxRelay> logger;

        public TicketRenderOutboxRelay(
            IServiceProvider serviceProvider,
            IOptions<MessageBusOptions> options,
            IMessageBus messageBus,
            ILogger<TicketRenderOutboxRelay> logger)
        {
            this.serviceProvider = serviceProvider;
            this.options = options;
            this.messageBus = messageBus;
            this.logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            var queueName = options.Value.RenderRequestQueueName;
            if (string.IsNullOrEmpty(queueName))
            {
                logger.LogWarning("No render request queue name was specified. TicketRenderOutboxRelay will not start.");
                return;
            }

            var sender = messageBus.CreateMessageSender<TicketRenderRequestMessage>(queueName);

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var scope = serviceProvider.CreateScope();
                    var database = scope.ServiceProvider.GetRequiredService<ConcertDataContext>();
                    var processed = await ProcessBatchAsync(database, sender, logger, stoppingToken);
                    if (processed > 0)
                    {
                        continue;
                    }

                    if (DateTime.UtcNow - lastCleanupUtc >= CleanupInterval)
                    {
                        lastCleanupUtc = DateTime.UtcNow;
                        var cutoff = DateTime.UtcNow - ProcessedRetention;
                        var removed = await database.OutboxMessages
                            .Where(o => o.ProcessedUtc != null && o.ProcessedUtc < cutoff)
                            .ExecuteDeleteAsync(stoppingToken);
                        if (removed > 0)
                        {
                            logger.LogInformation("Removed {Count} processed outbox rows.", removed);
                        }
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Outbox relay iteration failed.");
                }

                try
                {
                    await Task.Delay(PollInterval, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        /// <summary>
        /// Publishes pending rows in creation order. Stops at the first failure so ordering is kept
        /// and the failed row is retried on the next poll. Returns the number of rows published.
        /// </summary>
        internal static async Task<int> ProcessBatchAsync(
            ConcertDataContext database,
            IMessageSender<TicketRenderRequestMessage> sender,
            ILogger logger,
            CancellationToken cancellationToken)
        {
            var pending = await database.OutboxMessages
                .Where(o => o.ProcessedUtc == null && o.Attempts < MaxAttempts)
                .OrderBy(o => o.CreatedUtc)
                .Take(BatchSize)
                .ToListAsync(cancellationToken);

            var published = 0;
            foreach (var row in pending)
            {
                var ticket = await database.Tickets
                    .Include(t => t.Concert)
                    .Include(t => t.User)
                    .Include(t => t.Customer)
                    .FirstOrDefaultAsync(t => t.Id == row.TicketId, cancellationToken);

                if (ticket is null)
                {
                    logger.LogWarning("Outbox message {OutboxId}: no ticket {TicketId}; marking processed.", row.Id, row.TicketId);
                    row.LastError = "Ticket not found";
                    row.ProcessedUtc = DateTime.UtcNow;
                    await database.SaveChangesAsync(cancellationToken);
                    continue;
                }

                try
                {
                    await sender.PublishAsync(new TicketRenderRequestMessage(row.Id, ticket, null, DateTime.UtcNow), cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    row.Attempts++;
                    var error = ex.Message;
                    row.LastError = error.Length > 1000 ? error[..1000] : error;
                    await database.SaveChangesAsync(cancellationToken);
                    logger.LogWarning(ex, "Outbox message {OutboxId} publish failed (attempt {Attempts}).", row.Id, row.Attempts);
                    if (row.Attempts >= MaxAttempts)
                    {
                        logger.LogError("Outbox message {OutboxId} reached {MaxAttempts} attempts and will no longer be retried.", row.Id, MaxAttempts);
                    }
                    break;
                }

                row.Attempts++;
                row.LastError = null;
                row.ProcessedUtc = DateTime.UtcNow;
                await database.SaveChangesAsync(cancellationToken);
                published++;
            }

            return published;
        }
    }
}
