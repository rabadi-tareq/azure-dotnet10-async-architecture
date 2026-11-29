// Copyright (c) Microsoft Corporation. All Rights Reserved.
// Licensed under the MIT License.

namespace AsyncTickets.Messaging.Messages;

/// <summary>
/// A message that carries a stable identifier. The message sender copies it to the
/// Service Bus MessageId so that logs, dead-letter inspection and duplicate detection
/// can all refer to the same value.
/// </summary>
public interface IIdentifiedMessage
{
    Guid MessageId { get; }
}
