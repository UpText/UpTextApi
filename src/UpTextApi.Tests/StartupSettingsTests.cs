using Microsoft.Extensions.Configuration;
using UpTextApi.Configuration;

namespace UpTextApi.Tests;

public class StartupSettingsTests
{
    [Test]
    public void EvaluationGeneratesIndependentKeysAndDefaults()
    {
        var config = new ConfigurationManager { ["Services:api:SqlConnectionString"] = "Server=localhost" };
        var key = StartupSettings.Apply(config, "Evaluation");
        var secret = config["JWT_SECRET"];
        Assert.That(key, Is.EqualTo(config["SQLWEBAPI:HOMEKEY"]).And.Length.EqualTo(64));
        Assert.That(secret, Has.Length.EqualTo(64));
        Assert.That(secret, Is.Not.EqualTo(key));
        Assert.That(config["Services:api:SqlSchema"], Is.EqualTo("api"));
        Assert.That(config["JWT_ISSUER"], Is.EqualTo("UpTextApi"));
        Assert.That(config["JWT_AUDIENCE"], Is.EqualTo("UpTextApiClient"));
        Assert.That(config["JWT_HOURS"], Is.EqualTo("8"));
        config["Services:api:SqlSchema"] = "sales";
        Assert.That(StartupSettings.Apply(config, "Evaluation"), Is.Not.EqualTo(key));
        Assert.That(config["JWT_SECRET"], Is.Not.EqualTo(secret));
        Assert.That(config["Services:api:SqlSchema"], Is.EqualTo("sales"));
    }

    [TestCase("Production", "key", null)]
    [TestCase("Production", null, "secret")]
    [TestCase("Evaluation", null, null)]
    public void MissingRequiredSettingsFailStartup(string environment, string? key, string? secret)
    {
        var config = new ConfigurationManager { ["SQLWEBAPI:HOMEKEY"] = key, ["JWT_SECRET"] = secret };
        Assert.Throws<InvalidOperationException>(() => StartupSettings.Apply(config, environment));
    }

    [Test]
    public void ProductionPreservesExplicitSettingsAndReturnsNoKey()
    {
        var config = new ConfigurationManager
        {
            ["SQLWEBAPI:HOMEKEY"] = "private", ["JWT_SECRET"] = "secret", ["JWT_ISSUER"] = "custom"
        };
        Assert.That(StartupSettings.Apply(config, "Production"), Is.Null);
        Assert.That(config["SQLWEBAPI:HOMEKEY"], Is.EqualTo("private"));
        Assert.That(config["JWT_SECRET"], Is.EqualTo("secret"));
        Assert.That(config["JWT_ISSUER"], Is.EqualTo("custom"));
    }
}
