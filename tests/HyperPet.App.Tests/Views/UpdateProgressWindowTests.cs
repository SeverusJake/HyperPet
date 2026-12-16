using System.Windows.Controls;
using HyperPet.App.Tests.TestSupport;
using HyperPet.App.Views;

namespace HyperPet.App.Tests.Views;

[Collection("WPF UI")]
public sealed class UpdateProgressWindowTests
{
    [Fact]
    public Task Report_ShowsPercentThenInstalling() => StaThread.RunAsync(() =>
    {
        var window = new UpdateProgressWindow("0.8.1");
        try
        {
            var text = (TextBlock)window.FindName("StatusText");
            var bar = (ProgressBar)window.FindName("DownloadProgressBar");
            Assert.Equal("Downloading v0.8.1… 0%", text.Text);

            window.Report(45);
            Assert.Equal("Downloading v0.8.1… 45%", text.Text);
            Assert.Equal(45, bar.Value);
            Assert.False(bar.IsIndeterminate);

            window.Report(100);
            Assert.Equal("Installing v0.8.1… HyperPet will restart.", text.Text);
            Assert.True(bar.IsIndeterminate);
        }
        finally { window.Close(); }
    });
}
