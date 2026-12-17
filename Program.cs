using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using PizzaWizard.Data;
using PizzaWizard.Endpoints;
using PizzaWizard.Pricing;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();

builder.Services.AddDbContext<PizzaWizardDbContext>(options =>
    options.UseSqlite(builder.Configuration.GetConnectionString("PizzaWizard")
        ?? "Data Source=pizzawizard.db"));

builder.Services.Configure<PricingOptions>(builder.Configuration.GetSection(PricingOptions.SectionName));
builder.Services.AddScoped<OrderPricer>();

// The order builder (PizzaWizard.Web) runs as a separate process on its own origin.
var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
    ?? ["http://localhost:5200"];
builder.Services.AddCors(o => o.AddDefaultPolicy(policy =>
    policy.WithOrigins(allowedOrigins).AllowAnyHeader().AllowAnyMethod()));

// Enums as strings in JSON ("NotStarted", "Percent") rather than numbers.
builder.Services.ConfigureHttpJsonOptions(o =>
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

var app = builder.Build();

// Create the SQLite database and seed the menu on first run. No migrations: if the model
// changes, delete pizzawizard.db and restart.
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<PizzaWizardDbContext>();
    db.Database.EnsureCreated();
}

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseCors();
app.UseHttpsRedirection();

app.MapMenuEndpoints();
app.MapOrderEndpoints();
app.MapKitchenEndpoints();

app.Run();

// Lets the test project start the API in memory with WebApplicationFactory<Program>.
public partial class Program { }
