// Copyright (c) Microsoft Corporation. All Rights Reserved.
// Licensed under the MIT License.

using System.Net.Sockets;
using Xunit;

namespace AsyncTickets.Messaging.EmulatorTests;

/// <summary>
/// A fact that runs only when the local Service Bus emulator (see local/docker-compose.yml) is reachable;
/// otherwise it is skipped, so the normal test run never depends on Docker.
/// </summary>
public sealed class EmulatorFactAttribute : FactAttribute
{
    public EmulatorFactAttribute()
    {
        if (!EmulatorSettings.IsReachable())
        {
            Skip = "Service Bus emulator is not running. Start it with local\\start-local.ps1 (docker compose) and rerun.";
        }
    }
}

internal static class EmulatorSettings
{
    public const string QueueName = "reliability-test";

    // Default matches local/docker-compose.yml (host port 5673). Override with SERVICEBUS_EMULATOR_CONNECTION_STRING.
    public static string ConnectionString =>
        Environment.GetEnvironmentVariable("SERVICEBUS_EMULATOR_CONNECTION_STRING")
        ?? "Endpoint=sb://localhost:5673;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;";

    public static bool IsReachable()
    {
        try
        {
            using var client = new TcpClient();
            return client.ConnectAsync("localhost", 5673).Wait(TimeSpan.FromMilliseconds(500)) && client.Connected;
        }
        catch
        {
            return false;
        }
    }
}
