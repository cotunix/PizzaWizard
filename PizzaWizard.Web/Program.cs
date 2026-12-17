using System.Text.Json;

// The order builder: a static web front end, served as its own process. It talks to the order
// service (the PizzaWizard API) over HTTP; this process holds no pricing or order logic.
var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

var apiBaseUrl = (app.Configuration["ApiBaseUrl"] ?? "http://localhost:5135").TrimEnd('/');

// Tells the browser where the order service is.
app.MapGet("/config.js", (HttpContext http) =>
{
    http.Response.Headers.CacheControl = "no-cache";
    return Results.Text($"export const API_BASE_URL = {JsonSerializer.Serialize(apiBaseUrl)};", "text/javascript");
});

// "no-cache" makes the browser check with the server (a cheap 304 when unchanged) before using a
// stored copy, so an updated page or script is never skipped in favour of an old cached one.
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = context => context.Context.Response.Headers.CacheControl = "no-cache",
});

app.Run();
