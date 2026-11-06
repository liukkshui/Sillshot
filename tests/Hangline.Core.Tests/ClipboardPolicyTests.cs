using Hangline.Core;
using Xunit;

public class ClipboardPolicyTests
{
    private sealed class FakeClock : IClock
    {
        public DateTime Now { get; set; } =
            DateTime.SpecifyKind(new(2026, 1, 1, 12, 0, 0), DateTimeKind.Utc);
        public void Advance(TimeSpan d) => Now = Now.Add(d);
    }

    private static ClipboardPolicy NewPolicy(IClock clock) => new(clock);

    // 与 SystemClock(DateTime.Now, 本地时区) 一致的时钟实现，验证抑制/去重不依赖 UTC。
    private sealed class LocalClock : IClock
    {
        public DateTime Now { get; set; } = new(2026, 1, 1, 12, 0, 0);
        // 故意不加 SpecifyKind(Utc)——真实 SystemClock 返回本地时间 Kind.Unspecified/Local。
        public void Advance(TimeSpan d) => Now = Now.Add(d);
    }

    [Fact]
    public void SuppressionWorksWithLocalTimeClock()
    {
        var clock = new LocalClock();
        var policy = NewPolicy(clock);
        var until = clock.Now.AddSeconds(3);
        Assert.Null(policy.Evaluate("local-now-text", until)); // 抑制窗内
        clock.Advance(TimeSpan.FromSeconds(4));
        Assert.Equal("local-now-text", policy.Evaluate("local-now-text", until)); // 窗外放行
    }

    [Fact]
    public void DedupeWorksWithLocalTimeClock()
    {
        var clock = new LocalClock();
        var policy = NewPolicy(clock);
        Assert.Equal("dedupe-local", policy.Evaluate("dedupe-local", DateTime.MinValue));
        clock.Advance(TimeSpan.FromSeconds(3));
        Assert.Null(policy.Evaluate("dedupe-local", DateTime.MinValue)); // <5s 判重
    }

    [Fact]
    public void ReturnsValidText()
    {
        var clock = new FakeClock();
        var policy = NewPolicy(clock);
        Assert.Equal("hello", policy.Evaluate("hello", DateTime.MinValue));
    }

    [Fact]
    public void TruncatesOversizedTextToLimit()
    {
        var clock = new FakeClock();
        var policy = NewPolicy(clock);
        var longText = new string('a', ClipboardPolicy.MaxTextLength + 50);
        var result = policy.Evaluate(longText, DateTime.MinValue);
        Assert.NotNull(result);
        Assert.Equal(ClipboardPolicy.MaxTextLength, result!.Length);
        Assert.Equal(new string('a', ClipboardPolicy.MaxTextLength), result);
    }

    [Fact]
    public void KeepsExactlyAtLimitUnchanged()
    {
        var clock = new FakeClock();
        var policy = NewPolicy(clock);
        var text = new string('b', ClipboardPolicy.MaxTextLength);
        Assert.Equal(text, policy.Evaluate(text, DateTime.MinValue));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\r\n\t")]
    public void RejectsBlankText(string? text)
    {
        var clock = new FakeClock();
        var policy = NewPolicy(clock);
        Assert.Null(policy.Evaluate(text, DateTime.MinValue));
    }

    [Fact]
    public void SuppressesWithinSelfProducedWindow()
    {
        var clock = new FakeClock();
        var policy = NewPolicy(clock);
        // 自产抑制期间，即使是全新文本也不上绳。
        var until = clock.Now.AddSeconds(2);
        Assert.Null(policy.Evaluate("brand new", until));
    }

    [Fact]
    public void AcceptsAfterSuppressWindowExpires()
    {
        var clock = new FakeClock();
        var policy = NewPolicy(clock);
        var until = clock.Now.AddSeconds(2);
        Assert.Null(policy.Evaluate("ignored", until));
        clock.Advance(TimeSpan.FromSeconds(3));
        Assert.Equal("accepted", policy.Evaluate("accepted", until));
    }

    [Fact]
    public void DedupesSameTextWithinFiveSeconds()
    {
        var clock = new FakeClock();
        var policy = NewPolicy(clock);
        Assert.Equal("same", policy.Evaluate("same", DateTime.MinValue));
        clock.Advance(TimeSpan.FromSeconds(3));
        Assert.Null(policy.Evaluate("same", DateTime.MinValue)); // 3s < 5s 不重复
    }

    [Fact]
    public void AllowsSameTextAfterDedupeWindow()
    {
        var clock = new FakeClock();
        var policy = NewPolicy(clock);
        Assert.Equal("same", policy.Evaluate("same", DateTime.MinValue));
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal("same", policy.Evaluate("same", DateTime.MinValue)); // 正好 5s 允许
    }

    [Fact]
    public void AllowsDifferentTextImmediately()
    {
        var clock = new FakeClock();
        var policy = NewPolicy(clock);
        Assert.Equal("first", policy.Evaluate("first", DateTime.MinValue));
        Assert.Equal("second", policy.Evaluate("second", DateTime.MinValue));
    }

    [Fact]
    public void ResetsSuppressWhenDedupingExternallyCopiedSelfText()
    {
        // 先上绳的文本再被外部复制（非自产）：不在抑制窗口，应允许，除非 5s 去重。
        var clock = new FakeClock();
        var policy = NewPolicy(clock);
        Assert.Equal("text-a", policy.Evaluate("text-a", DateTime.MinValue));
        clock.Advance(TimeSpan.FromSeconds(6));
        Assert.Equal("text-a", policy.Evaluate("text-a", DateTime.MinValue));
    }

    [Fact]
    public void DedupeComparesRawTextNotTruncated()
    {
        var clock = new FakeClock();
        var policy = NewPolicy(clock);
        var longText = new string('x', ClipboardPolicy.MaxTextLength + 100);
        Assert.NotNull(policy.Evaluate(longText, DateTime.MinValue));
        // 同一原始长文本 3s 内再出现：截断结果相同，应判重。
        Assert.Null(policy.Evaluate(longText, DateTime.MinValue));
    }
}