using System.Text.Json.Serialization;
using Furrowbox.Api.Endpoints;
using Furrowbox.Api.Errors;
using Furrowbox.Api.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new()
    {
        Title = "Furrowbox",
        Version = "v1",
        Description = "Farm share (CSA) members, weekly harvests, fair box packing, holds, and pickups."
    });
});
builder.Services.AddProblemDetails();

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ShareFarm>();

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        var origins = builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? ["*"];
        if (origins.Length == 1 && origins[0] == "*")
        {
            policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod();
        }
        else
        {
            policy.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod().AllowCredentials();
        }
    });
});

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
    app.Services.GetRequiredService<ShareFarm>().SeedDemo();
}

app.UseExceptionHandler(errorApp =>
{
    errorApp.Run(async context =>
    {
        var feature = context.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>();
        var exception = feature?.Error;

        var (status, title) = exception switch
        {
            NotFoundException => (StatusCodes.Status404NotFound, "Not Found"),
            ValidationException => (StatusCodes.Status400BadRequest, "Validation Error"),
            ConflictException => (StatusCodes.Status409Conflict, "Conflict"),
            BadHttpRequestException => (StatusCodes.Status400BadRequest, "Bad Request"),
            _ => (StatusCodes.Status500InternalServerError, "Server Error")
        };

        context.Response.StatusCode = status;
        await context.Response.WriteAsJsonAsync(new
        {
            title,
            detail = status == StatusCodes.Status500InternalServerError
                ? "An unexpected error occurred."
                : exception?.Message,
            status
        });
    });
});

app.UseCors();

app.MapGet("/", () => Results.Ok(new
{
    service = "Furrowbox",
    version = "1.0.0",
    docs = "/swagger",
    health = "/health",
    sites = "/api/v1/sites",
    members = "/api/v1/members",
    weeks = "/api/v1/weeks/{monday}"
}))
.ExcludeFromDescription();

app.MapGet("/health", () => Results.Ok(new
{
    status = "ok",
    service = "Furrowbox",
    env = app.Environment.EnvironmentName
}))
.WithTags("Health")
.WithName("Health");

app.MapFarmEndpoints();

app.Run();

public partial class Program;
