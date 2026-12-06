using System.Text.Json;
using HelpdeskApi.Data;
using HelpdeskApi.Idempotency;
using HelpdeskApi.Tickets;
using Microsoft.Extensions.Options;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("Helpdesk")
    ?? throw new InvalidOperationException("ConnectionStrings:Helpdesk is not set.");

builder.Services.AddSingleton(new SqlConnectionFactory(connectionString));
builder.Services.AddSingleton<TicketRepository>();
builder.Services.AddSingleton(sp => sp.GetRequiredService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>().Value.SerializerOptions);
builder.Services.AddSingleton(sp => new IdempotentCreate(
    sp.GetRequiredService<SqlConnectionFactory>(),
    sp.GetRequiredService<JsonSerializerOptions>()));

// Every error leaves as RFC 9457 application/problem+json: thrown exceptions,
// framework 400/404/405/415 responses, and the ones the endpoints return themselves.
builder.Services.AddProblemDetails(options =>
    options.CustomizeProblemDetails = context =>
        context.ProblemDetails.Extensions["traceId"] = context.HttpContext.TraceIdentifier);
builder.Services.AddOpenApi();

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();

await SchemaRunner.ApplyAsync(
    connectionString,
    Path.Combine(AppContext.BaseDirectory, "sql"),
    app.Logger,
    app.Lifetime.ApplicationStopping);

app.MapOpenApi();
app.MapScalarApiReference("/docs");

app.MapGet("/health", () => TypedResults.Ok(new { status = "ok" })).WithTags("Health");
app.MapTickets();

// Forced 500 for the error-shape demo. Compiled in always, mapped only when
// ENABLE_FAULT_ROUTE=1 (set by docker-compose.fault.yml), so it never exists by accident.
if (app.Configuration["ENABLE_FAULT_ROUTE"] == "1")
{
    app.MapGet("/fault", IResult () => throw new InvalidOperationException("Deliberate failure for the error-shape demo."))
        .WithTags("Demo")
        .ExcludeFromDescription();
}

app.Run();
