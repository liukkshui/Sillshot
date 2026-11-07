namespace Hangline.Core;

/// <summary>序号的数字风格（参考 Snow Shot 的 SnowCanvasSerialNumberNumericType）。</summary>
public enum NumericStyle
{
    Arabic,
    Roman,
    LowercaseLetters,
    UppercaseLetters,
    Chinese,
}

/// <summary>序号文本格式化（纯逻辑，可单测）。</summary>
public static class SerialNumberFormat
{
    public static string ToText(long n, NumericStyle style)
    {
        if (n <= 0) return "0";
        return style switch
        {
            NumericStyle.Roman => Roman(n),
            NumericStyle.LowercaseLetters => Letters(n, 'a'),
            NumericStyle.UppercaseLetters => Letters(n, 'A'),
            NumericStyle.Chinese => Chinese(n),
            _ => n.ToString(),
        };
    }

    private static readonly (int Value, string Symbol)[] RomanTable =
    {
        (1000, "M"), (900, "CM"), (500, "D"), (400, "CD"),
        (100, "C"), (90, "XC"), (50, "L"), (40, "XL"),
        (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I"),
    };

    /// <summary>罗马数字（含减法记法 IV/IX/XL/XC/CD/CM）。超过 3999 时退化为阿拉伯数字。</summary>
    private static string Roman(long n)
    {
        if (n > 3999) return n.ToString();

        var sb = new System.Text.StringBuilder();
        foreach (var (value, symbol) in RomanTable)
        {
            while (n >= value)
            {
                sb.Append(symbol);
                n -= value;
            }
        }
        return sb.ToString();
    }

    /// <summary>字母序号：1→a, 26→z, 27→aa, 53→ba（Excel 列名式）。</summary>
    private static string Letters(long n, char first)
    {
        var sb = new System.Text.StringBuilder();
        while (n > 0)
        {
            n--;                              // 转 0 基
            sb.Insert(0, (char)(first + (int)(n % 26)));
            n /= 26;
        }
        return sb.ToString();
    }

    private static readonly string[] ChineseDigits =
        { "零", "一", "二", "三", "四", "五", "六", "七", "八", "九" };

    private static readonly string[] ChineseUnits =
        { "", "十", "百", "千" };

    /// <summary>
    /// 中文数字（到 9999）。规则：
    /// - 十位为 1 时不写"一十"（10→十、11→十一）；
    /// - 中间有 0 的位补"零"（101→一百零一）；
    /// - 末尾的 0 不写（110→一百一十，不是"一百一十零"）。
    /// 超过 9999 时退化为阿拉伯数字。
    /// </summary>
    private static string Chinese(long n)
    {
        if (n > 9999) return n.ToString();
        if (n < 10) return ChineseDigits[n];

        var digits = new int[4];              // 千、百、十、个
        var rest = (int)n;
        for (var i = 0; i < 4; i++)
        {
            var unit = (int)Math.Pow(10, 3 - i);
            digits[i] = rest / unit;
            rest %= unit;
        }

        var sb = new System.Text.StringBuilder();
        var pendingZero = false;

        for (var i = 0; i < 4; i++)
        {
            var d = digits[i];
            if (d == 0)
            {
                if (sb.Length > 0) pendingZero = true;   // 前面已有数字，后面若有非零位要补零
                continue;
            }

            if (pendingZero)
            {
                sb.Append('零');
                pendingZero = false;
            }

            // 十位为 1 且是最高位时不写"一"（10→十、11→十一）
            if (!(i == 2 && d == 1 && sb.Length == 0))
            {
                sb.Append(ChineseDigits[d]);
            }
            sb.Append(ChineseUnits[3 - i]);
        }

        return sb.ToString();
    }
}
