using HyperPet.App.Update;

namespace HyperPet.App.Tests.Update;

public sealed class UpdateProgressTextTests
{
    [Theory]
    [InlineData(0, "Downloading v0.8.1… 0%")]
    [InlineData(45, "Downloading v0.8.1… 45%")]
    [InlineData(-5, "Downloading v0.8.1… 0%")]
    [InlineData(100, "Installing v0.8.1… HyperPet will restart.")]
    [InlineData(130, "Installing v0.8.1… HyperPet will restart.")]
    public void Format_ShowsPercentThenInstalling(int percent, string expected)
    {
        Assert.Equal(expected, UpdateProgressText.Format("0.8.1", percent));
    }
}
