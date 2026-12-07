using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;

// Usage: dotnet run --project loadtest/AsyncTickets.LoadTest -c Release -- [--label flag-on] [--requests 450] [--url http://localhost:5242] [--image-timeout 120]
var options = ParseArgs(args);
var label = options.GetValueOrDefault("label", "run");
var requests = int.Parse(options.GetValueOrDefault("requests", "450"));
var baseUrl = options.GetValueOrDefault("url", "http://localhost:5242").TrimEnd('/');
var imageTimeout = TimeSpan.FromSeconds(int.Parse(options.GetValueOrDefault("image-timeout", "120")));

var handler = new SocketsHttpHandler { MaxConnectionsPerServer = requests, PooledConnectionLifetime = TimeSpan.FromMinutes(5) };
using var http = new HttpClient(handler) { BaseAddress = new Uri(baseUrl), Timeout = TimeSpan.FromMinutes(5) };
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);

var concerts = await http.GetFromJsonAsync<List<ConcertDto>>("api/Concert/GetUpcomingConcerts/1", json);
if (concerts is null || concerts.Count == 0)
{
    Console.WriteLine("No upcoming concerts found. Is the API running and seeded?");
    return 1;
}
var concertId = concerts[0].Id;
var runId = Guid.NewGuid().ToString("N")[..8];
Console.WriteLine($"[{label}] {requests} concurrent purchases against concert {concertId} at {baseUrl} (run {runId})");

var results = new PurchaseResult[requests];
var start = new ManualResetEventSlim(false);
var overall = Stopwatch.StartNew();

var tasks = Enumerable.Range(0, requests).Select(i => Task.Run(async () =>
{
    var userId = $"load-{runId}-{i}";
    var body = new
    {
        userId,
        paymentDetails = new
        {
            nameOnCard = "Load Test",
            name = $"Load Test {i}",
            email = $"{userId}@example.com",
            phone = "5550100",
            cardNumber = "4111111111111111",
            securityCode = "123",
            cardType = 0,
            expirationMonthYear = DateTimeOffset.UtcNow.AddDays(90).ToString("MMyy")
        },
        concertIdsAndTicketCounts = new Dictionary<int, int> { [concertId] = 1 }
    };
    start.Wait();
    var sw = Stopwatch.StartNew();
    try
    {
        using var response = await http.PostAsJsonAsync("api/Ticket/Purchase", body, json);
        sw.Stop();
        results[i] = new PurchaseResult(userId, (int)response.StatusCode, sw.Elapsed, response.IsSuccessStatusCode);
    }
    catch (Exception)
    {
        sw.Stop();
        results[i] = new PurchaseResult(userId, 0, sw.Elapsed, false);
    }
})).ToArray();

start.Set();
overall.Restart();
await Task.WhenAll(tasks);
overall.Stop();

var ok = results.Where(r => r.Success).ToList();
Console.WriteLine();
Console.WriteLine($"HTTP responses: {ok.Count} ok, {results.Length - ok.Count} failed ({string.Join(", ", results.GroupBy(r => r.Status).Select(g => $"{g.Key}:{g.Count()}"))})");
Console.WriteLine($"Wall time: {overall.Elapsed.TotalSeconds:F2}s, throughput: {ok.Count / overall.Elapsed.TotalSeconds:F1} req/s");
PrintStats("Response time", ok.Select(r => r.Elapsed).ToList());

var pending = ok.ToDictionary(r => r.UserId, _ => (TimeSpan?)null);
var imageClock = Stopwatch.StartNew();
while (pending.Any(p => p.Value is null) && imageClock.Elapsed < imageTimeout)
{
    var open = pending.Where(p => p.Value is null).Select(p => p.Key).ToList();
    await Parallel.ForEachAsync(open, new ParallelOptions { MaxDegreeOfParallelism = 20 }, async (userId, ct) =>
    {
        try
        {
            var page = await http.GetFromJsonAsync<PagedDto>($"api/Ticket/ForUser/{userId}?skip=0&take=5", json, ct);
            if (page?.PageOfData.Count > 0 && page.PageOfData.All(t => !string.IsNullOrEmpty(t.ImageName)))
            {
                lock (pending) { pending[userId] = imageClock.Elapsed; }
            }
        }
        catch (Exception) { }
    });
    await Task.Delay(250);
}

var ready = pending.Values.Where(v => v is not null).Select(v => v!.Value).ToList();
Console.WriteLine();
Console.WriteLine($"Images ready: {ready.Count}/{ok.Count} (timeout {imageTimeout.TotalSeconds:F0}s, measured from the end of the HTTP phase)");
PrintStats("Time to image (after HTTP phase)", ready);
return ready.Count == ok.Count && ok.Count == results.Length ? 0 : 2;

static void PrintStats(string name, List<TimeSpan> values)
{
    if (values.Count == 0) { Console.WriteLine($"{name}: no data"); return; }
    var sorted = values.OrderBy(v => v).ToList();
    TimeSpan P(double p) => sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(p * sorted.Count) - 1)];
    Console.WriteLine($"{name}: p50 {P(0.5).TotalMilliseconds:F0} ms, p95 {P(0.95).TotalMilliseconds:F0} ms, max {sorted[^1].TotalMilliseconds:F0} ms");
}

static Dictionary<string, string> ParseArgs(string[] args)
{
    var map = new Dictionary<string, string>();
    for (var i = 0; i + 1 < args.Length; i += 2)
    {
        map[args[i].TrimStart('-')] = args[i + 1];
    }
    return map;
}

record PurchaseResult(string UserId, int Status, TimeSpan Elapsed, bool Success);
record ConcertDto(int Id);
record TicketDto(string? ImageName);
record PagedDto(List<TicketDto> PageOfData);
