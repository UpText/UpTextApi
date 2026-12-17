using System.Security.Cryptography;
using UpTextApi.Endpoints;

namespace UpTextApi.Configuration;

public static class StartupSettings
{
    public const string Evaluation = "Evaluation";

    // Return only a newly generated evaluation HomeKey for the startup console.
    public static string? Apply(IConfiguration config, string environment)
    {
        config["JWT_ISSUER"] ??= "UpTextApi";
        config["JWT_AUDIENCE"] ??= "UpTextApiClient";
        config["JWT_HOURS"] ??= "8";

        if (environment.Equals(Evaluation, StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(config["Services:api:SqlConnectionString"]))
                throw new InvalidOperationException("Evaluation requires Services__api__SqlConnectionString.");

            config["Services:api:SqlSchema"] ??= "api";
            config["JWT_SECRET"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var homeKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            config["SQLWEBAPI:HOMEKEY"] = homeKey;
            return homeKey;
        }

        if (environment.Equals(Environments.Development, StringComparison.OrdinalIgnoreCase))
        {
            if (!HomeProtection.IsConfigured(config))
                config["SQLWEBAPI:HOMEKEY"] = "DemoKey";
            return null;
        }

        if (!HomeProtection.IsConfigured(config) ||
            string.IsNullOrWhiteSpace(SecretResolver.Default.Resolve(config["JWT_SECRET"] ?? "")))
            throw new InvalidOperationException("Configure SQLWEBAPI__HOMEKEY and JWT_SECRET before starting UpTextApi.");

        return null;
    }
}
