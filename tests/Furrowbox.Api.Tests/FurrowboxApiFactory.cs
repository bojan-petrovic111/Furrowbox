using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Furrowbox.Api.Services;

namespace Furrowbox.Api.Tests;

public sealed class FurrowboxApiFactory : WebApplicationFactory<Program>
{
    public ManualTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 11, 11, 10, 0, 0, TimeSpan.Zero));

    public ShareFarm Farm { get; }

    public FurrowboxApiFactory()
    {
        Farm = new ShareFarm(Clock);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");

        builder.ConfigureServices(services =>
        {
            Remove<TimeProvider>(services);
            Remove<ShareFarm>(services);

            services.AddSingleton<TimeProvider>(Clock);
            services.AddSingleton(Farm);
        });
    }

    private static void Remove<T>(IServiceCollection services)
    {
        var descriptor = services.SingleOrDefault(d => d.ServiceType == typeof(T));
        if (descriptor is not null)
        {
            services.Remove(descriptor);
        }
    }
}
