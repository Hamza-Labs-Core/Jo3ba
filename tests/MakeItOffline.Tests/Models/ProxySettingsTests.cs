using System;
using System.Collections.Generic;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using Xunit;

namespace MakeItOffline.Tests.Models;

public class ProxySettingsTests
{
    [Fact]
    public void Constructor_ShouldInitializeWithDefaults()
    {
        // Act
        var settings = new ProxySettings();

        // Assert
        settings.ProxyType.Should().Be(ProxyType.None);
        settings.Host.Should().BeEmpty();
        settings.Port.Should().Be(0);
        settings.Username.Should().BeNull();
        settings.Password.Should().BeNull();
        settings.IsEnabled.Should().BeFalse();
        settings.BypassLocal.Should().BeTrue();
        settings.NoProxyHosts.Should().NotBeNull();
        settings.NoProxyHosts.Should().BeEmpty();
    }

    [Fact]
    public void GetProxyUrl_WhenDisabled_ShouldReturnNull()
    {
        // Arrange
        var settings = new ProxySettings
        {
            IsEnabled = false,
            ProxyType = ProxyType.Http,
            Host = "proxy.example.com",
            Port = 8080
        };

        // Act
        var result = settings.GetProxyUrl();

        // Assert
        result.Should().BeNull();
    }

    [Fact]
    public void GetProxyUrl_WhenTypeIsNone_ShouldReturnNull()
    {
        // Arrange
        var settings = new ProxySettings
        {
            IsEnabled = true,
            ProxyType = ProxyType.None,
            Host = "proxy.example.com",
            Port = 8080
        };

        // Act
        var result = settings.GetProxyUrl();

        // Assert
        result.Should().BeNull();
    }

    [Theory]
    [InlineData(ProxyType.Http, "proxy.example.com", 8080, "http://proxy.example.com:8080")]
    [InlineData(ProxyType.Https, "proxy.example.com", 8443, "https://proxy.example.com:8443")]
    [InlineData(ProxyType.Socks4, "proxy.example.com", 1080, "socks4://proxy.example.com:1080")]
    [InlineData(ProxyType.Socks5, "proxy.example.com", 1080, "socks5://proxy.example.com:1080")]
    [InlineData(ProxyType.Socks4a, "proxy.example.com", 1080, "socks4a://proxy.example.com:1080")]
    [InlineData(ProxyType.Socks5h, "proxy.example.com", 1080, "socks5h://proxy.example.com:1080")]
    public void GetProxyUrl_WithoutCredentials_ShouldFormatCorrectly(
        ProxyType proxyType,
        string host,
        int port,
        string expectedUrl)
    {
        // Arrange
        var settings = new ProxySettings
        {
            IsEnabled = true,
            ProxyType = proxyType,
            Host = host,
            Port = port
        };

        // Act
        var result = settings.GetProxyUrl();

        // Assert
        result.Should().Be(expectedUrl);
    }

    [Theory]
    [InlineData(ProxyType.Http, "proxy.example.com", 8080, "user", "pass", "http://user:pass@proxy.example.com:8080")]
    [InlineData(ProxyType.Https, "proxy.example.com", 8443, "admin", "secret", "https://admin:secret@proxy.example.com:8443")]
    [InlineData(ProxyType.Socks5, "proxy.example.com", 1080, "testuser", "testpass", "socks5://testuser:testpass@proxy.example.com:1080")]
    public void GetProxyUrl_WithCredentials_ShouldFormatCorrectly(
        ProxyType proxyType,
        string host,
        int port,
        string username,
        string password,
        string expectedUrl)
    {
        // Arrange
        var settings = new ProxySettings
        {
            IsEnabled = true,
            ProxyType = proxyType,
            Host = host,
            Port = port,
            Username = username,
            Password = password
        };

        // Act
        var result = settings.GetProxyUrl();

        // Assert
        result.Should().Be(expectedUrl);
    }

    [Fact]
    public void GetProxyUrl_WithUsernameOnly_ShouldIncludeUsername()
    {
        // Arrange
        var settings = new ProxySettings
        {
            IsEnabled = true,
            ProxyType = ProxyType.Http,
            Host = "proxy.example.com",
            Port = 8080,
            Username = "user",
            Password = null
        };

        // Act
        var result = settings.GetProxyUrl();

        // Assert
        result.Should().Be("http://user@proxy.example.com:8080");
    }

    [Fact]
    public void GetProxyUrl_WithSpecialCharactersInCredentials_ShouldUrlEncode()
    {
        // Arrange
        var settings = new ProxySettings
        {
            IsEnabled = true,
            ProxyType = ProxyType.Http,
            Host = "proxy.example.com",
            Port = 8080,
            Username = "user@domain",
            Password = "p@ss:word"
        };

        // Act
        var result = settings.GetProxyUrl();

        // Assert
        result.Should().Be("http://user%40domain:p%40ss%3Aword@proxy.example.com:8080");
    }

    [Fact]
    public void Validate_WhenDisabled_ShouldReturnValid()
    {
        // Arrange
        var settings = new ProxySettings
        {
            IsEnabled = false,
            ProxyType = ProxyType.None,
            Host = "",
            Port = 0
        };

        // Act
        var result = settings.Validate();

        // Assert
        result.IsValid.Should().BeTrue();
        result.Errors.Should().BeEmpty();
    }

    [Fact]
    public void Validate_WhenEnabledWithoutHost_ShouldReturnInvalid()
    {
        // Arrange
        var settings = new ProxySettings
        {
            IsEnabled = true,
            ProxyType = ProxyType.Http,
            Host = "",
            Port = 8080
        };

        // Act
        var result = settings.Validate();

        // Assert
        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain("Host is required when proxy is enabled");
    }

    [Fact]
    public void Validate_WhenEnabledWithInvalidPort_ShouldReturnInvalid()
    {
        // Arrange
        var settings = new ProxySettings
        {
            IsEnabled = true,
            ProxyType = ProxyType.Http,
            Host = "proxy.example.com",
            Port = 0
        };

        // Act
        var result = settings.Validate();

        // Assert
        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain("Port must be between 1 and 65535");
    }

    [Fact]
    public void Validate_WhenEnabledWithPortTooHigh_ShouldReturnInvalid()
    {
        // Arrange
        var settings = new ProxySettings
        {
            IsEnabled = true,
            ProxyType = ProxyType.Http,
            Host = "proxy.example.com",
            Port = 70000
        };

        // Act
        var result = settings.Validate();

        // Assert
        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain("Port must be between 1 and 65535");
    }

    [Fact]
    public void Validate_WhenEnabledWithTypeNone_ShouldReturnInvalid()
    {
        // Arrange
        var settings = new ProxySettings
        {
            IsEnabled = true,
            ProxyType = ProxyType.None,
            Host = "proxy.example.com",
            Port = 8080
        };

        // Act
        var result = settings.Validate();

        // Assert
        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain("Proxy type must be specified when proxy is enabled");
    }

    [Fact]
    public void Validate_WhenEnabledWithValidSettings_ShouldReturnValid()
    {
        // Arrange
        var settings = new ProxySettings
        {
            IsEnabled = true,
            ProxyType = ProxyType.Http,
            Host = "proxy.example.com",
            Port = 8080
        };

        // Act
        var result = settings.Validate();

        // Assert
        result.IsValid.Should().BeTrue();
        result.Errors.Should().BeEmpty();
    }

    [Fact]
    public void Validate_WhenEnabledWithValidSettingsAndCredentials_ShouldReturnValid()
    {
        // Arrange
        var settings = new ProxySettings
        {
            IsEnabled = true,
            ProxyType = ProxyType.Http,
            Host = "proxy.example.com",
            Port = 8080,
            Username = "user",
            Password = "password"
        };

        // Act
        var result = settings.Validate();

        // Assert
        result.IsValid.Should().BeTrue();
        result.Errors.Should().BeEmpty();
    }

    [Theory]
    [InlineData("localhost")]
    [InlineData("127.0.0.1")]
    [InlineData("*.local")]
    [InlineData("192.168.1.0/24")]
    public void NoProxyHosts_ShouldAcceptVariousPatterns(string pattern)
    {
        // Arrange
        var settings = new ProxySettings
        {
            NoProxyHosts = new List<string> { pattern }
        };

        // Act & Assert
        settings.NoProxyHosts.Should().Contain(pattern);
    }

    [Fact]
    public void Clone_ShouldCreateDeepCopy()
    {
        // Arrange
        var original = new ProxySettings
        {
            IsEnabled = true,
            ProxyType = ProxyType.Http,
            Host = "proxy.example.com",
            Port = 8080,
            Username = "user",
            Password = "password",
            BypassLocal = false,
            NoProxyHosts = new List<string> { "localhost", "*.local" }
        };

        // Act
        var clone = original.Clone();

        // Assert
        clone.Should().NotBeSameAs(original);
        clone.IsEnabled.Should().Be(original.IsEnabled);
        clone.ProxyType.Should().Be(original.ProxyType);
        clone.Host.Should().Be(original.Host);
        clone.Port.Should().Be(original.Port);
        clone.Username.Should().Be(original.Username);
        clone.Password.Should().Be(original.Password);
        clone.BypassLocal.Should().Be(original.BypassLocal);
        clone.NoProxyHosts.Should().BeEquivalentTo(original.NoProxyHosts);
        clone.NoProxyHosts.Should().NotBeSameAs(original.NoProxyHosts);
    }

    [Fact]
    public void GetDescription_WhenDisabled_ShouldReturnDisabledMessage()
    {
        // Arrange
        var settings = new ProxySettings
        {
            IsEnabled = false
        };

        // Act
        var description = settings.GetDescription();

        // Assert
        description.Should().Be("Proxy disabled");
    }

    [Theory]
    [InlineData(ProxyType.Http, "proxy.example.com", 8080, "HTTP proxy: proxy.example.com:8080")]
    [InlineData(ProxyType.Https, "secure.proxy.com", 8443, "HTTPS proxy: secure.proxy.com:8443")]
    [InlineData(ProxyType.Socks5, "socks.proxy.com", 1080, "SOCKS5 proxy: socks.proxy.com:1080")]
    [InlineData(ProxyType.Socks4a, "socks.proxy.com", 1080, "SOCKS4A proxy: socks.proxy.com:1080")]
    [InlineData(ProxyType.Socks5h, "socks.proxy.com", 1080, "SOCKS5H proxy: socks.proxy.com:1080")]
    public void GetDescription_WhenEnabled_ShouldReturnProxyDetails(
        ProxyType proxyType,
        string host,
        int port,
        string expectedDescription)
    {
        // Arrange
        var settings = new ProxySettings
        {
            IsEnabled = true,
            ProxyType = proxyType,
            Host = host,
            Port = port
        };

        // Act
        var description = settings.GetDescription();

        // Assert
        description.Should().Be(expectedDescription);
    }

    [Fact]
    public void GetDescription_WithAuthentication_ShouldIndicateAuth()
    {
        // Arrange
        var settings = new ProxySettings
        {
            IsEnabled = true,
            ProxyType = ProxyType.Http,
            Host = "proxy.example.com",
            Port = 8080,
            Username = "user",
            Password = "password"
        };

        // Act
        var description = settings.GetDescription();

        // Assert
        description.Should().Be("HTTP proxy: proxy.example.com:8080 (authenticated)");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(80)]
    [InlineData(8080)]
    [InlineData(3128)]
    [InlineData(65535)]
    public void Port_ShouldAcceptValidPortNumbers(int port)
    {
        // Arrange
        var settings = new ProxySettings
        {
            IsEnabled = true,
            ProxyType = ProxyType.Http,
            Host = "proxy.example.com",
            Port = port
        };

        // Act
        var result = settings.Validate();

        // Assert
        result.IsValid.Should().BeTrue();
        settings.Port.Should().Be(port);
    }
}
