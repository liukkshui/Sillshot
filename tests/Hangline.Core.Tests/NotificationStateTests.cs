using Hangline.Core;
using Xunit;

public class NotificationStateTests
{
    [Theory]
    [InlineData(0)]  // QUNS_NOT_PRESENT
    [InlineData(1)]  // QUNS_BUSY
    [InlineData(2)]  // QUNS_RUNNING_D3D_FULL_SCREEN 之前的普通运行态（QUNS_RUNNING_D3D_FULL_SCREEN 依实现而定）
    [InlineData(5)]  // 未知
    [InlineData(-1)]
    public void NotFullScreen(int state) =>
        Assert.False(NotificationState.IsFullScreen(state));

    [Theory]
    [InlineData(3)]  // QUNS_RUNNING_D3D_FULL_SCREEN
    [InlineData(4)]  // QUNS_PRESENTATION_MODE
    public void FullScreen(int state) =>
        Assert.True(NotificationState.IsFullScreen(state));
}