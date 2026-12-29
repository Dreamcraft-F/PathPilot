using PathPilot.Core.Dwell;
using Xunit;

namespace PathPilot.Tests;

public sealed class DwellTrackerTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvalidatePath_SuppressesSamePathUntilLeave_ThenConfirmsAgain(bool prefixMatch)
    {
        const string parent = @"C:\Projects";
        const string path = parent + @"\Demo";
        using var tracker = new DwellTracker(minDwellMs: 0);
        var confirmed = new List<string>();
        var flushed = new List<string>();
        tracker.PathConfirmed += (displayPath, _, _) => confirmed.Add(displayPath);
        tracker.DwellFlushed += (displayPath, _) => flushed.Add(displayPath);

        tracker.Observe(path);
        Assert.Equal(path, Assert.Single(confirmed));
        await Task.Delay(250); // 超过 200 ms 结算门槛，确保删除后不会补记停留时间。

        tracker.InvalidatePath(prefixMatch ? parent : path, prefixMatch);
        tracker.Observe(path);
        Assert.Single(confirmed);
        Assert.Empty(flushed);

        tracker.Observe(null);
        Assert.Empty(flushed);
        tracker.Observe(path);
        Assert.Equal(new[] { path, path }, confirmed);
    }
}
