using Xunit;
using Zenith.Server;

namespace Zenith.Tests;

/// <summary>ADR §197: the config is immutable; one pure step normalizes and validates it, and nothing derived depends on that step having run.</summary>
public class ServerConfigImmutabilityTests
{
    [Fact]
    public void Validating_returns_a_new_config_and_leaves_the_source_unchanged()
    {
        var source = new ServerConfig { Network = new() { Transport = " RakNet " }, Auth = new() { Accept = [" OFFLINE ", "xbox"] } };

        var validated = source.Validated();

        Assert.NotSame(source, validated);
        Assert.False(source.IsValidated);
        Assert.True(validated.IsValidated);
        Assert.Equal(" RakNet ", source.Network.Transport);
        Assert.Equal("raknet", validated.Network.Transport);
        Assert.Equal([" OFFLINE ", "xbox"], source.Auth.Accept);
        Assert.Equal(["xbox", "offline"], validated.Auth.Accept);
    }

    [Fact]
    public void Auth_answers_the_same_before_and_after_validation()
    {
        var unvalidated = new ServerConfig { Auth = new() { Accept = ["xbox"] } };
        var validated = unvalidated.Validated();

        foreach (var auth in new[] { unvalidated.Auth, validated.Auth })
        {
            Assert.True(auth.AllowsXbox);
            Assert.False(auth.AllowsSelfSigned);
            Assert.False(auth.AllowsOfflineFallback);
            Assert.True(auth.RequireStrictXbox);
        }

        Assert.True(new ServerConfig().Auth.AllowsOfflineFallback); // the LAN default, with no validation step
    }

    [Fact]
    public void The_loaded_config_is_validated_once_and_the_server_keeps_it()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"zenith-config-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var loaded = ServerConfigLoader.Load(Path.Combine(dir, ServerConfigLoader.DefaultFileName));
            Assert.True(loaded.IsValidated);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Only_the_loader_and_the_server_validate()
    {
        var callers = Directory.EnumerateFiles(RepoPaths.Source(), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Where(f => File.ReadAllText(f).Contains(".Validated(") || File.ReadAllText(f).Contains(".ValidatedForRuntime("))
            .Select(f => Path.GetRelativePath(RepoPaths.Source(), f).Replace(Path.DirectorySeparatorChar, '/'))
            .Order()
            .ToArray();
        Assert.Equal(["Server/ServerConfig.cs", "Server/ZenithServer.cs"], callers);
    }
}
