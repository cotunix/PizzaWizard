using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

// The restaurant side, as a console app. It talks to the order service over HTTP like any other
// client: it lists orders and moves one to its next status when you press its number.
//
//   dotnet run --project PizzaWizard.Kitchen [order-service-url]
//
// The URL defaults to http://localhost:5135, or the PIZZAWIZARD_API environment variable.
var apiBase = args.FirstOrDefault()
    ?? Environment.GetEnvironmentVariable("PIZZAWIZARD_API")
    ?? "http://localhost:5135";

await new KitchenConsole(new Uri(apiBase.TrimEnd('/') + "/")).RunAsync();

sealed class KitchenConsole(Uri apiBase)
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(2);
    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");

    private static readonly Dictionary<string, string> Labels = new()
    {
        ["NotStarted"] = "Not started",
        ["Started"] = "Started",
        ["ReadyForPickup"] = "Ready for pickup",
        ["Delivered"] = "Delivered",
        ["Cancelled"] = "Cancelled",
    };

    // The next status for each active status, and what pressing the key does.
    private static readonly Dictionary<string, (string Status, string Action)> NextStep = new()
    {
        ["NotStarted"] = ("Started", "start"),
        ["Started"] = ("ReadyForPickup", "mark ready"),
        ["ReadyForPickup"] = ("Delivered", "mark delivered"),
    };

    private const int MaxSlots = 9;      // keys 1-9
    private const int FinishedToShow = 5;

    private readonly Uri _apiBase = apiBase;
    private readonly HttpClient _http = new() { BaseAddress = apiBase, Timeout = TimeSpan.FromSeconds(5) };
    private readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    private List<KitchenOrder> _orders = [];
    private bool _showFinished;
    private string _message = "";
    private string? _connectionProblem;
    private DateTime? _lastRefresh;
    private int _lastLineCount;

    public async Task RunAsync()
    {
        if (Console.IsInputRedirected)
        {
            Console.Error.WriteLine("The kitchen console needs an interactive terminal.");
            return;
        }

        SetCursorVisible(false);
        Console.CancelKeyPress += (_, _) => SetCursorVisible(true);
        Console.Clear();

        try
        {
            var nextRefresh = DateTime.MinValue;
            while (true)
            {
                if (DateTime.UtcNow >= nextRefresh)
                {
                    await RefreshAsync();
                    Render();
                    nextRefresh = DateTime.UtcNow + RefreshInterval;
                }

                while (Console.KeyAvailable)
                {
                    var key = Console.ReadKey(intercept: true);
                    if (key.Key is ConsoleKey.Q or ConsoleKey.Escape)
                        return;

                    await HandleKeyAsync(key);
                    await RefreshAsync();
                    Render();
                    nextRefresh = DateTime.UtcNow + RefreshInterval;
                }

                await Task.Delay(50);
            }
        }
        finally
        {
            SetCursorVisible(true);
            Console.Clear();
            Console.WriteLine("Kitchen console closed.");
        }
    }

    // ------------------------------------------------------------------ orders

    /// <summary>Orders the kitchen still has to act on, oldest first: this is the queue.</summary>
    private List<KitchenOrder> ActiveOrders() => _orders
        .Where(o => NextStep.ContainsKey(o.Status))
        .OrderBy(o => o.CreatedAtUtc)
        .ToList();

    private List<KitchenOrder> FinishedOrders() => _orders
        .Where(o => !NextStep.ContainsKey(o.Status))
        .OrderByDescending(o => o.CreatedAtUtc)
        .Take(FinishedToShow)
        .ToList();

    private async Task RefreshAsync()
    {
        try
        {
            _orders = await _http.GetFromJsonAsync<List<KitchenOrder>>("api/kitchen/orders", _json) ?? new List<KitchenOrder>();
            _connectionProblem = null;
            _lastRefresh = DateTime.Now;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            _connectionProblem = $"Waiting for the order service at {_apiBase} ...";
        }
    }

    private async Task HandleKeyAsync(ConsoleKeyInfo key)
    {
        var c = char.ToLowerInvariant(key.KeyChar);
        if (c is >= '1' and <= '9')
        {
            var slot = c - '1';
            var active = ActiveOrders();
            if (slot < Math.Min(active.Count, MaxSlots))
                await AdvanceAsync(active[slot]);
            else
                _message = $"There's no order {c} in the queue.";
        }
        else if (c == 'f')
        {
            _showFinished = !_showFinished;
            _message = "";
        }
        else if (c == 'r')
        {
            _message = "Refreshed.";
        }
        else
        {
            _message = "Press 1-9 to advance an order, F to show finished orders, R to refresh, Q to quit.";
        }
    }

    private async Task AdvanceAsync(KitchenOrder order)
    {
        var (nextStatus, _) = NextStep[order.Status];
        try
        {
            using var response = await _http.PutAsJsonAsync(
                $"api/kitchen/orders/{order.Id}/status", new { status = nextStatus }, _json);

            _message = response.IsSuccessStatusCode
                ? $"Order {Short(order.Id)}: {Labels[order.Status]} -> {Labels[nextStatus]}"
                : $"Order {Short(order.Id)}: {await ProblemDetailAsync(response)}";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            // Setting a status is safe to repeat, so the cook can just press the key again.
            _message = $"Couldn't reach the order service. Press {Short(order.Id)}'s number again to retry.";
        }
    }

    private static async Task<string> ProblemDetailAsync(HttpResponseMessage response)
    {
        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            if (doc.RootElement.TryGetProperty("detail", out var detail) && detail.GetString() is { Length: > 0 } text)
                return text;
        }
        catch (JsonException)
        {
        }
        return $"The order service returned {(int)response.StatusCode}.";
    }

    // ------------------------------------------------------------------ drawing

    private void Render()
    {
        var width = ConsoleWidth();
        var lines = new List<string>();
        var rule = new string('-', Math.Min(width, 100));

        lines.Add($"PizzaWizard Kitchen  |  {_apiBase}  |  " +
                  (_lastRefresh is { } t ? $"updated {t:h:mm:ss tt}" : "connecting..."));
        lines.Add(rule);

        if (_connectionProblem is not null)
            lines.Add(_connectionProblem);

        var active = ActiveOrders();
        lines.Add($"{"Key",-4}{"Placed",-10}{"Order",-10}{"Status",-18}{"Total",10}  {"Press key to",-16}Pizzas");
        if (active.Count == 0)
            lines.Add("    No orders waiting.");

        for (var i = 0; i < Math.Min(active.Count, MaxSlots); i++)
            AddOrderLines(lines, active[i], $"[{i + 1}]", NextStep[active[i].Status].Action);

        if (active.Count > MaxSlots)
            lines.Add($"    +{active.Count - MaxSlots} more waiting. They move up as earlier orders are delivered.");

        if (_showFinished)
        {
            lines.Add("");
            lines.Add("Recently finished:");
            var finished = FinishedOrders();
            if (finished.Count == 0)
                lines.Add("    None yet.");
            foreach (var order in finished)
                AddOrderLines(lines, order, "", "");
        }

        lines.Add(rule);
        lines.Add(_message);
        lines.Add($"Keys: 1-9 advance that order  |  F {(_showFinished ? "hide" : "show")} finished  |  R refresh  |  Q quit");

        // Redraw in place instead of clearing, to avoid flicker. Blank out leftover lines.
        var output = new StringBuilder();
        foreach (var line in lines)
            output.AppendLine(Fit(line, width));
        for (var i = lines.Count; i < _lastLineCount; i++)
            output.AppendLine(new string(' ', width));
        _lastLineCount = lines.Count;

        try { Console.SetCursorPosition(0, 0); } catch (IOException) { Console.Clear(); }
        Console.Write(output.ToString());
    }

    private static void AddOrderLines(List<string> lines, KitchenOrder order, string key, string action)
    {
        var placed = DateTime.SpecifyKind(order.CreatedAtUtc, DateTimeKind.Utc).ToLocalTime();
        var pizzas = order.Description.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var total = (order.Totals.TotalCents / 100m).ToString("C", Us);

        lines.Add($"{key,-4}{placed.ToString("h:mm tt", Us),-10}{Short(order.Id),-10}{Labels.GetValueOrDefault(order.Status, order.Status),-18}{total,10}  {action,-16}{pizzas.FirstOrDefault()}");
        foreach (var extra in pizzas.Skip(1))
            lines.Add($"{"",-70}{extra}");
    }

    private static string Short(Guid id) => id.ToString()[..8];

    private static string Fit(string line, int width) =>
        line.Length > width ? line[..width] : line.PadRight(width);

    private static int ConsoleWidth()
    {
        try { return Math.Max(40, Console.WindowWidth - 1); }
        catch (IOException) { return 120; }
    }

    private static void SetCursorVisible(bool visible)
    {
        try { Console.CursorVisible = visible; }
        catch (Exception ex) when (ex is IOException or PlatformNotSupportedException) { }
    }
}

/// <summary>The parts of the order service's order response the kitchen needs.</summary>
sealed record KitchenOrder(Guid Id, string Status, string Description, KitchenTotals Totals, DateTime CreatedAtUtc);

sealed record KitchenTotals(long TotalCents);
