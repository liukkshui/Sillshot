using Hangline.Core;
using Xunit;

public class ImageFileFilterTests
{
    [Fact]
    public void AcceptsTheSupportedExtensionsCaseInsensitively()
    {
        Assert.True(ImageFileFilter.IsSupported(@"C:\shots\a.png"));
        Assert.True(ImageFileFilter.IsSupported(@"C:\shots\a.JPG"));
        Assert.True(ImageFileFilter.IsSupported(@"C:\shots\a.JpEg"));
        Assert.True(ImageFileFilter.IsSupported(@"C:\shots\a.bmp"));
        Assert.True(ImageFileFilter.IsSupported(@"C:\shots\a.gif"));
        Assert.True(ImageFileFilter.IsSupported(@"C:\shots\a.webp"));
    }

    [Theory]
    [InlineData(@"C:\shots\a.txt")]
    [InlineData(@"C:\shots\a.png.txt")]
    [InlineData(@"C:\shots\noextension")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void RejectsEverythingElse(string? path)
    {
        Assert.False(ImageFileFilter.IsSupported(path));
    }

    [Fact]
    public void FirstSupportedSkipsUnsupportedEntries()
    {
        var paths = new[] { @"C:\shots\readme.txt", @"C:\shots\a.PNG", @"C:\shots\b.jpg" };

        Assert.Equal(@"C:\shots\a.PNG", ImageFileFilter.FirstSupported(paths));
    }

    [Fact]
    public void FirstSupportedReturnsNullWhenNothingMatches()
    {
        Assert.Null(ImageFileFilter.FirstSupported(new[] { @"C:\shots\a.txt", @"C:\shots\b.doc" }));
        Assert.Null(ImageFileFilter.FirstSupported(Array.Empty<string>()));
        Assert.Null(ImageFileFilter.FirstSupported(null));
    }

    [Fact]
    public void SupportedExtensionsAreTheDocumentedSix()
    {
        Assert.Equal(
            new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp" },
            ImageFileFilter.SupportedExtensions);
    }
}
