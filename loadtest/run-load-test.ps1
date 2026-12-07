param(
    [Parameter(Mandatory = $true)][ValidateSet('flag-on', 'flag-off')][string]$Label,
    [int]$Requests = 450
)

# Runs one load test against the local profile and checks the outbox before and after.
# Start the local profile first. For flag-off, set the env var before running start-local.ps1:
#   $env:FeatureManagement__DistributedTicketRendering = 'false'

$root = Split-Path $PSScriptRoot -Parent
$password = (Get-Content (Join-Path $root 'local\.env') | Where-Object { $_ -like 'SQL_SA_PASSWORD=*' }) -replace '^SQL_SA_PASSWORD=', ''
$container = docker ps --filter 'ancestor=mcr.microsoft.com/mssql/server:2022-latest' --format '{{.Names}}' | Select-Object -First 1
if (-not $container) { throw 'SQL Server container not found. Is the local profile running?' }

function Invoke-Sql([string]$query) {
    docker exec $container /opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -P $password -d AsyncTickets -h -1 -W -Q "SET NOCOUNT ON; $query"
}

Write-Host "Clearing OutboxMessages before the run ..."
Invoke-Sql 'DELETE FROM OutboxMessages' | Out-Null

dotnet run --project (Join-Path $PSScriptRoot 'AsyncTickets.LoadTest') -c Release -- --label $Label --requests $Requests
$exitCode = $LASTEXITCODE

Write-Host ''
Write-Host 'Outbox check (rows, unprocessed, max attempts):'
Invoke-Sql 'SELECT COUNT(*), SUM(CASE WHEN ProcessedUtc IS NULL THEN 1 ELSE 0 END), ISNULL(MAX(Attempts), 0) FROM OutboxMessages'

if ($Label -eq 'flag-on') {
    $unprocessed = [int](Invoke-Sql 'SELECT COUNT(*) FROM OutboxMessages WHERE ProcessedUtc IS NULL' | Select-Object -First 1)
    if ($unprocessed -gt 0) {
        Write-Warning "$unprocessed outbox rows are still unprocessed. The run is INVALID (relay blocked or still draining)."
        exit 3
    }
}
else {
    $rows = [int](Invoke-Sql 'SELECT COUNT(*) FROM OutboxMessages' | Select-Object -First 1)
    if ($rows -gt 0) { Write-Warning "$rows outbox rows exist during a flag-off run. Check that the flag is really off." }
}
exit $exitCode
