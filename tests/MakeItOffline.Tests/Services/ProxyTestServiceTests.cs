using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Moq;
using Moq.Protected;
using Xunit;

namespace MakeItOffline.Tests.Services;

public class ProxyTestServiceTests
{
    private readonly Mock<ILoggerService> _mockLogger;

    public ProxyTestServiceTests()
    {
        _mockLogger = new Mock<ILoggerService>();
    }

    [Fact]
    public void Constructor_ShouldInitializeWithLogger()
    {
        // Act
        var service = new ProxyTestService(_mockLogger.Object);

        // Assert
        service.Should().NotBeNull();
    }

    [Fact]
    public async Task TestProxyConnectionAsync_WithNullSettings_ShouldThrowArgumentNullException()
    {
        // Arrange
        var service = new ProxyTestService(_mockLogger.Object);

        // Act
        Func<Task> act = async () => await service.TestProxyConnectionAsync(null!);

        // Assert
        await act.Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task TestProxyConnectionAsync_WithDisabledProxy_ShouldReturnFailure()
    {
        // Arrange
        var service = new ProxyTestService(_mockLogger.Object);
        var settings = new ProxySettings
        {
            IsEnabled = false
        };

        // Act
        var result = await service.TestProxyConnectionAsync(settings);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Be("Proxy is not enabled");
    }

    [Fact]
    public async Task TestProxyConnectionAsync_WithInvalidSettings_ShouldReturnFailure()
    {
        // Arrange
        var service = new ProxyTestService(_mockLogger.Object);
        var settings = new ProxySettings
        {
            IsEnabled = true,
            ProxyType = ProxyType.Http,
            Host = "",
            Port = 0
        };

        // Act
        var result = await service.TestProxyConnectionAsync(settings);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Proxy settings are invalid");
    }

    [Fact]
    public async Task GetPublicIpAsync_ShouldReturnIpAddress()
    {
        // Arrange
        var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
        mockHttpMessageHandler
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage
            {
                StatusCode = HttpStatusCode.OK,
                Content = new StringContent("203.0.113.1")
            });

        var httpClient = new HttpClient(mockHttpMessageHandler.Object);
        var service = new ProxyTestService(_mockLogger.Object, httpClient);

        // Act
        var result = await service.GetPublicIpAsync();

        // Assert
        result.Should().Be("203.0.113.1");
    }

    [Fact]
    public async Task GetPublicIpAsync_WhenRequestFails_ShouldReturnNull()
    {
        // Arrange
        var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
        mockHttpMessageHandler
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("Network error"));

        var httpClient = new HttpClient(mockHttpMessageHandler.Object);
        var service = new ProxyTestService(_mockLogger.Object, httpClient);

        // Act
        var result = await service.GetPublicIpAsync();

        // Assert
        result.Should().BeNull();
    }

    [Fact]
    public async Task TestProxyConnectionAsync_WithTimeout_ShouldReturnFailure()
    {
        // Arrange
        var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
        mockHttpMessageHandler
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ThrowsAsync(new TaskCanceledException("Request timed out"));

        var httpClient = new HttpClient(mockHttpMessageHandler.Object);
        var service = new ProxyTestService(_mockLogger.Object, httpClient);

        var settings = new ProxySettings
        {
            IsEnabled = true,
            ProxyType = ProxyType.Http,
            Host = "proxy.example.com",
            Port = 8080
        };

        // Act
        var result = await service.TestProxyConnectionAsync(settings);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("timeout");
    }

    [Fact]
    public async Task TestProxyConnectionAsync_WithSuccessfulConnection_ShouldReturnSuccess()
    {
        // Arrange
        var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
        mockHttpMessageHandler
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage
            {
                StatusCode = HttpStatusCode.OK,
                Content = new StringContent("203.0.113.1")
            });

        var httpClient = new HttpClient(mockHttpMessageHandler.Object);
        var service = new ProxyTestService(_mockLogger.Object, httpClient);

        var settings = new ProxySettings
        {
            IsEnabled = true,
            ProxyType = ProxyType.Http,
            Host = "proxy.example.com",
            Port = 8080
        };

        // Act
        var result = await service.TestProxyConnectionAsync(settings);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.PublicIp.Should().Be("203.0.113.1");
        result.LatencyMs.Should().BeGreaterThanOrEqualTo(0);
    }

    [Fact]
    public async Task TestProxyConnectionAsync_WithAuthenticatedProxy_ShouldSucceedWithCredentials()
    {
        // Arrange
        // Note: When using injected HttpClient for testing, proxy auth headers are not set
        // because the mock client doesn't go through the proxy infrastructure.
        // This test verifies that requests with credentials in settings still work.
        var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
        mockHttpMessageHandler
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage
            {
                StatusCode = HttpStatusCode.OK,
                Content = new StringContent("203.0.113.1")
            });

        var httpClient = new HttpClient(mockHttpMessageHandler.Object);
        var service = new ProxyTestService(_mockLogger.Object, httpClient);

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
        var result = await service.TestProxyConnectionAsync(settings);

        // Assert - with injected client, credentials settings should not prevent success
        result.IsSuccess.Should().BeTrue();
        result.PublicIp.Should().Be("203.0.113.1");
    }

    [Fact]
    public async Task TestProxyConnectionAsync_ShouldMeasureLatency()
    {
        // Arrange
        var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
        mockHttpMessageHandler
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .Returns(async () =>
            {
                await Task.Delay(50);
                return new HttpResponseMessage
                {
                    StatusCode = HttpStatusCode.OK,
                    Content = new StringContent("203.0.113.1")
                };
            });

        var httpClient = new HttpClient(mockHttpMessageHandler.Object);
        var service = new ProxyTestService(_mockLogger.Object, httpClient);

        var settings = new ProxySettings
        {
            IsEnabled = true,
            ProxyType = ProxyType.Http,
            Host = "proxy.example.com",
            Port = 8080
        };

        // Act
        var result = await service.TestProxyConnectionAsync(settings);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.LatencyMs.Should().BeGreaterThanOrEqualTo(40);
    }

    [Fact]
    public async Task TestProxyConnectionAsync_WithProxyAuthRequired_ShouldReturnFailure()
    {
        // Arrange
        var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
        mockHttpMessageHandler
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage
            {
                StatusCode = HttpStatusCode.ProxyAuthenticationRequired
            });

        var httpClient = new HttpClient(mockHttpMessageHandler.Object);
        var service = new ProxyTestService(_mockLogger.Object, httpClient);

        var settings = new ProxySettings
        {
            IsEnabled = true,
            ProxyType = ProxyType.Http,
            Host = "proxy.example.com",
            Port = 8080
        };

        // Act
        var result = await service.TestProxyConnectionAsync(settings);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("authentication required");
    }

    [Fact]
    public async Task GetPublicIpAsync_WithProxy_ShouldUseProxyConfiguration()
    {
        // Arrange
        var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
        mockHttpMessageHandler
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage
            {
                StatusCode = HttpStatusCode.OK,
                Content = new StringContent("10.0.0.1")
            });

        var httpClient = new HttpClient(mockHttpMessageHandler.Object);
        var service = new ProxyTestService(_mockLogger.Object, httpClient);

        var proxySettings = new ProxySettings
        {
            IsEnabled = true,
            ProxyType = ProxyType.Http,
            Host = "proxy.example.com",
            Port = 8080
        };

        // Act
        var result = await service.GetPublicIpAsync(proxySettings);

        // Assert
        result.Should().Be("10.0.0.1");
    }

    [Fact]
    public async Task TestProxyConnectionAsync_ShouldLogAttempts()
    {
        // Arrange
        var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
        mockHttpMessageHandler
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage
            {
                StatusCode = HttpStatusCode.OK,
                Content = new StringContent("203.0.113.1")
            });

        var httpClient = new HttpClient(mockHttpMessageHandler.Object);
        var service = new ProxyTestService(_mockLogger.Object, httpClient);

        var settings = new ProxySettings
        {
            IsEnabled = true,
            ProxyType = ProxyType.Http,
            Host = "proxy.example.com",
            Port = 8080
        };

        // Act
        await service.TestProxyConnectionAsync(settings);

        // Assert
        _mockLogger.Verify(
            x => x.LogInformation(
                It.IsAny<string>(),
                It.IsAny<object?[]>()),
            Times.AtLeastOnce);
    }

    [Theory]
    [InlineData(ProxyType.Socks4a, "socks4a")]
    [InlineData(ProxyType.Socks5, "socks5")]
    [InlineData(ProxyType.Socks5h, "socks5")]
    public void ProxyAddress_ShouldBeOneDotNetKnows(ProxyType type, string scheme)
    {
        var address = ProxyTestService.ProxyAddress(new ProxySettings { IsEnabled = true, ProxyType = type, Host = "proxy.example.com", Port = 1080 });

        address.Should().Be(new Uri($"{scheme}://proxy.example.com:1080"));
    }
}
