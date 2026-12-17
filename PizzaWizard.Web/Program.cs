using System.Text.Json;

// The order builder: a static web front end, served as its own process. It talks to the order
// service (the PizzaWizard API) over HTTP; this process holds no pricing or order logic.
var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

var apiBaseUrl = (app.Configuration["ApiBaseUrl"] ?? "http://localhost:5135").TrimEnd('/');

// Tells the browser where the order service is.
app.MapGet("/config.js", () => Results.Text(
    $"export const API_BASE_URL = {JsonSerializer.Serialize(apiBaseUrl)};",
    "text/javascript"));

app.UseDefaultFiles();
app.UseStaticFiles();

app.Run();
