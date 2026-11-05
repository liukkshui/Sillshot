using Hangline.Core;
using Microsoft.Win32;
using Xunit;

public class SessionSwitchClassifierTests
{
    [Theory]
    [InlineData(SessionSwitchReason.SessionLock)]
    [InlineData(SessionSwitchReason.ConsoleDisconnect)]
    [InlineData(SessionSwitchReason.RemoteDisconnect)]
    public void IsLockedReasons(SessionSwitchReason reason) =>
        Assert.True(SessionSwitchClassifier.IsLocked(reason));

    [Theory]
    [InlineData(SessionSwitchReason.SessionUnlock)]
    [InlineData(SessionSwitchReason.ConsoleConnect)]
    [InlineData(SessionSwitchReason.RemoteConnect)]
    public void IsUnlockedReasons(SessionSwitchReason reason) =>
        Assert.True(SessionSwitchClassifier.IsUnlocked(reason));

    [Theory]
    [InlineData(SessionSwitchReason.SessionLogon)]
    [InlineData(SessionSwitchReason.SessionLogoff)]
    [InlineData(SessionSwitchReason.SessionRemoteControl)]
    public void OtherReasonsAreNotLockedOrUnlocked(SessionSwitchReason reason)
    {
        Assert.False(SessionSwitchClassifier.IsLocked(reason));
        Assert.False(SessionSwitchClassifier.IsUnlocked(reason));
    }
}