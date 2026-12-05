using System;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration;
using Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration.Groups;
using Jellyfin.Plugin.MediathekViewDL.Services;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Tasks;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class StrmCleanupTaskTests
{
    private readonly Mock<IUrlValidationService> _validationMock;
    private readonly Mock<IConfigurationProvider> _configProviderMock;
    private readonly StrmCleanupTask _task;

    public StrmCleanupTaskTests()
    {
        _validationMock = new Mock<IUrlValidationService>();
        _configProviderMock = new Mock<IConfigurationProvider>();
        _configProviderMock.Setup(x => x.ConfigurationOrNull).Returns(new PluginConfiguration
        {
            Maintenance = new MaintenanceOptions { EnableStrmCleanup = true }
        });
        _task = new StrmCleanupTask(new Mock<ILogger<StrmCleanupTask>>().Object, _validationMock.Object, _configProviderMock.Object);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldSkipWithoutFailing_WhenCleanupIsEnabled()
    {
        // Arrange
        var progress = new Progress<double>();

        // Act
        var exception = await Record.ExceptionAsync(() => _task.ExecuteAsync(progress, CancellationToken.None));

        // Assert
        Assert.Null(exception);
        _validationMock.VerifyNoOtherCalls();
    }
}
