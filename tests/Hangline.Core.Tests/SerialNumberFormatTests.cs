using Hangline.Core;
using Xunit;

/// <summary>
/// 序号文本格式化的纯逻辑（v0.4.1 序号标注）。
///
/// 五种风格：阿拉伯数字、罗马数字（含减法记法）、小写/大写字母（Excel 列名式滚动）、
/// 中文数字（不写"一十"、中间补零、末尾不补零）。
/// 非正数一律退化成 "0"——序号永远从 1 开始，0 只作为兜底显示。
/// </summary>
public class SerialNumberFormatTests
{
    [Theory]
    [InlineData(1, "1")]
    [InlineData(9, "9")]
    [InlineData(10, "10")]
    [InlineData(0, "0")]
    public void ArabicIsPlainDigits(long n, string expected)
        => Assert.Equal(expected, SerialNumberFormat.ToText(n, NumericStyle.Arabic));

    [Theory]
    [InlineData(1, "I")]
    [InlineData(2, "II")]
    [InlineData(3, "III")]
    [InlineData(4, "IV")]      // 减法记法
    [InlineData(5, "V")]
    [InlineData(8, "VIII")]
    [InlineData(9, "IX")]      // 减法记法
    [InlineData(10, "X")]
    [InlineData(14, "XIV")]
    [InlineData(40, "XL")]     // 减法记法
    [InlineData(49, "XLIX")]
    [InlineData(90, "XC")]     // 减法记法
    [InlineData(100, "C")]
    [InlineData(400, "CD")]
    [InlineData(900, "CM")]
    [InlineData(1000, "M")]
    [InlineData(3999, "MMMCMXCIX")]
    [InlineData(4000, "4000")]     // 超 3999 退化为阿拉伯数字
    public void RomanUsesSubtractiveNotation(long n, string expected)
        => Assert.Equal(expected, SerialNumberFormat.ToText(n, NumericStyle.Roman));

    [Theory]
    [InlineData(1, "a")]
    [InlineData(2, "b")]
    [InlineData(26, "z")]
    [InlineData(27, "aa")]     // 溢出到两位
    [InlineData(52, "az")]
    [InlineData(53, "ba")]
    public void LowercaseLettersRollOver(long n, string expected)
        => Assert.Equal(expected, SerialNumberFormat.ToText(n, NumericStyle.LowercaseLetters));

    [Theory]
    [InlineData(1, "A")]
    [InlineData(26, "Z")]
    [InlineData(27, "AA")]
    public void UppercaseLettersRollOver(long n, string expected)
        => Assert.Equal(expected, SerialNumberFormat.ToText(n, NumericStyle.UppercaseLetters));

    [Theory]
    [InlineData(1, "一")]
    [InlineData(2, "二")]
    [InlineData(9, "九")]
    [InlineData(10, "十")]      // 十不写成"一十"
    [InlineData(11, "十一")]
    [InlineData(19, "十九")]
    [InlineData(20, "二十")]
    [InlineData(99, "九十九")]
    [InlineData(100, "一百")]
    [InlineData(101, "一百零一")]
    [InlineData(110, "一百一十")]
    [InlineData(111, "一百一十一")]
    [InlineData(1000, "一千")]
    [InlineData(1001, "一千零一")]
    [InlineData(9999, "九千九百九十九")]
    [InlineData(10000, "10000")]   // 超 9999 退化为阿拉伯数字
    public void ChineseNumbers(long n, string expected)
        => Assert.Equal(expected, SerialNumberFormat.ToText(n, NumericStyle.Chinese));

    [Fact]
    public void NonPositiveFallsBackToZero()
    {
        Assert.Equal("0", SerialNumberFormat.ToText(0, NumericStyle.Arabic));
        Assert.Equal("0", SerialNumberFormat.ToText(-5, NumericStyle.Roman));
        Assert.Equal("0", SerialNumberFormat.ToText(-5, NumericStyle.Chinese));
    }
}
