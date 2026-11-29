// Copyright (c) Microsoft Corporation. All Rights Reserved.
// Licensed under the MIT License.

namespace AsyncTickets.Messaging;

/// <summary>
/// Thrown by a message handler when a message can never be processed successfully
/// (for example, the content is invalid), so retrying it would be pointless.
/// The message processor dead-letters such messages immediately instead of abandoning them.
/// </summary>
public class PermanentMessageFailureException : Exception
{
    public PermanentMessageFailureException(string message) : base(message)
    {
    }

    public PermanentMessageFailureException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
