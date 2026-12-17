using Microsoft.EntityFrameworkCore;
using PizzaWizard.Data;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();

builder.Services.AddDbContext<PizzaWizardDbContext>(options =>
    options.UseSqlite(builder.Configuration.GetConnectionString("PizzaWizard")
        ?? "Data Source=pizzawizard.db"));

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

app.UseHttpsRedirection();

app.Run();
