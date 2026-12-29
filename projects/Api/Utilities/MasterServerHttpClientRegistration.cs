namespace Api.Utilities;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

public static class MasterServerHttpClientRegistration
{
    private const string ClientName = "master-server";

    public static void Add(IServiceCollection services, IHostEnvironment environment)
    {
        if (environment.IsDevelopment())
        {
            // Local development can use self-signed certificates when ASPNETCORE_ENVIRONMENT=Development.
            services.AddHttpClient(ClientName, SetTimeout).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
            });
            return;
        }

        services.AddHttpClient(ClientName, SetTimeout);
    }

    // An admin action checks its access on the master server while it holds off the tick, so a hung master must not be waited on for long.
    private static void SetTimeout(HttpClient client) => client.Timeout = TimeSpan.FromSeconds(15);
}
