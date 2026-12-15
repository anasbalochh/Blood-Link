using BloodLink.Application.Abstractions;
using BloodLink.Application.Agents;
using BloodLink.Infrastructure.External;
using BloodLink.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BloodLink.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        var cs = config.GetConnectionString("DefaultConnection")
                 ?? "Server=(localdb)\\MSSQLLocalDB;Database=BloodLink;Trusted_Connection=True;MultipleActiveResultSets=true;TrustServerCertificate=True";
        services.AddDbContext<AppDbContext>(o => o.UseSqlServer(cs, sql => sql.EnableRetryOnFailure(3)));
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());

        services.AddMemoryCache();
        const string userAgent = "BloodLink/1.0 (semester project)";

        services.AddHttpClient<IGeocodingClient, NominatimClient>(c =>
        {
            c.BaseAddress = new Uri(config["Integrations:NominatimBaseUrl"] ?? "https://nominatim.openstreetmap.org/");
            c.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
            c.Timeout = TimeSpan.FromSeconds(10);
        });
        services.AddHttpClient<IWeatherClient, OpenMeteoClient>(c =>
        {
            c.BaseAddress = new Uri(config["Integrations:OpenMeteoBaseUrl"] ?? "https://api.open-meteo.com/");
            c.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
            c.Timeout = TimeSpan.FromSeconds(10);
        });

        services.Configure<SmtpOptions>(config.GetSection(SmtpOptions.Section));
        services.AddTransient<IEmailSender, SmtpEmailSender>();
        services.AddScoped<DbSeeder>();

        // Agentic AI: with an Anthropic API key, Claude plans which sub-agents to call; without one the rule-based planner runs.
        services.Configure<ClaudeOptions>(config.GetSection(ClaudeOptions.Section));
        var key = config[$"{ClaudeOptions.Section}:ApiKey"];
        if (string.IsNullOrWhiteSpace(key)) key = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
        if (!string.IsNullOrWhiteSpace(key))
        {
            services.PostConfigure<ClaudeOptions>(o => o.ApiKey ??= key);
            services.AddScoped<IAgentPlanner, ClaudeAgentPlanner>();
        }
        return services;
    }
}
