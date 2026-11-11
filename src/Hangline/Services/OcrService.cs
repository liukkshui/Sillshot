namespace Hangline.Services;

using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using Hangline.Diagnostics;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using WinBitmapFrame = System.Windows.Media.Imaging.BitmapFrame;
using WinBitmapDecoder = System.Windows.Media.Imaging.BitmapDecoder;
using RtBitmapDecoder = Windows.Graphics.Imaging.BitmapDecoder;

/// <summary>
/// 用 Windows 内置的 OCR 引擎识别图片文字（v0.3.2）。
///
/// 为什么用它：系统自带、**零运行时依赖**（不打包语言模型），中文识别依赖系统
/// 已装的中文 OCR 语言包。实测本机 `zh-Hans-CN` 可用，能从内存位图识别出
/// 「晾图测试 OCR 123」。
///
/// 关键约定：**引擎不可用时绝不抛异常、绝不崩溃**。用户机器可能一个 OCR 语言包
/// 都没装，那时按钮应当只是识别不出东西，而不是把程序带崩。
/// </summary>
public static class OcrService
{
    private static readonly Lazy<OcrEngine?> Engine = new(CreateEngine);

    /// <summary>本机是否具备可用的 OCR 引擎（识别语言包）。结果缓存。</summary>
    public static bool IsAvailable => Engine.Value is not null;

    /// <summary>当前引擎的识别语言 tag（如 zh-Hans-CN）；不可用时为空串。</summary>
    public static string LanguageTag
    {
        get
        {
            try { return Engine.Value?.RecognizerLanguage.LanguageTag ?? ""; }
            catch { return ""; }
        }
    }

    /// <summary>
    /// 识别一张位图里的文字；行之间用 <c>\n</c> 连接。
    /// 引擎不可用、或识别失败时返回空字符串（调用方据空串决定提示）。
    /// </summary>
    public static async Task<string> RecognizeAsync(BitmapSource source)
    {
        if (source is null) return "";
        var engine = Engine.Value;
        if (engine is null) return "";

        try
        {
            // v0.5.1 预处理：放大 + 对比度拉伸。
            // Windows 内置 OCR 对小字号、低对比度的截图识别率很差，
            // 先放大（短边 < 1000px 时最多 2 倍）再拉伸对比度，明显改善。
            var prepared = Prepare(source);

            // BitmapSource → SoftwareBitmap。OCR 要求 Bgra8 格式。
            var software = await ToSoftwareBitmapAsync(prepared).ConfigureAwait(false);
            if (software is null) return "";

            // WinRT 的 IAsyncOperation 没有 ConfigureAwait，用 AsTask() 转成 Task。
            var result = await engine.RecognizeAsync(software).AsTask().ConfigureAwait(false);
            var lines = result.Lines;
            if (lines.Count == 0) return "";

            var sb = new System.Text.StringBuilder();
            for (var i = 0; i < lines.Count; i++)
            {
                if (i > 0) sb.Append('\n');
                sb.Append(lines[i].Text);
            }
            return sb.ToString();
        }
        catch (Exception ex)
        {
            Log.Error("OCR 识别失败", ex);
            return "";
        }
    }

    /// <summary>把 WPF 位图编码成 PNG 再解码成 OCR 需要的 SoftwareBitmap（Bgra8）。</summary>
    private static async Task<SoftwareBitmap?> ToSoftwareBitmapAsync(BitmapSource source)
    {
        var png = new PngBitmapEncoder();
        png.Frames.Add(WinBitmapFrame.Create(source));

        using var ms = new MemoryStream();
        png.Save(ms);
        ms.Position = 0;

        var raStream = ms.AsRandomAccessStream();
        var decoder = await RtBitmapDecoder.CreateAsync(raStream).AsTask().ConfigureAwait(false);

        // GetSoftwareBitmapAsync 直接给 Bgra8 premultiplied，正好是 OCR 要的格式。
        return await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied).AsTask().ConfigureAwait(false);
    }

    /// <summary>
    /// v0.5.1 预处理：按需放大 + 对比度拉伸。
    ///
    /// 失败时**返回原图**而不是抛异常——宁可识别率低一点，也不能因为预处理把 OCR 搞挂。
    /// 放大倍数与对比度阈值都在 <see cref="Hangline.Core.OcrPreprocess"/> 里，
    /// 那边的规则有单元测试覆盖。
    /// </summary>
    private static BitmapSource Prepare(BitmapSource source)
    {
        try
        {
            BitmapSource current = source;

            // 1) 放大
            var scale = Hangline.Core.OcrPreprocess.SuggestedScale(
                source.PixelWidth, source.PixelHeight);

            if (scale > 1.0)
            {
                var factor = Math.Min(scale, Hangline.Core.OcrPreprocess.MaxUpscale);
                current = new TransformedBitmap(source,
                    new System.Windows.Media.ScaleTransform(factor, factor));
                Log.Debug($"OCR 预处理：放大 {factor:F2}x → {current.PixelWidth}x{current.PixelHeight}");
            }

            // 2) 对比度拉伸：BGRA 字节数组往返
            var converted = new FormatConvertedBitmap(
                current, System.Windows.Media.PixelFormats.Bgra32, null, 0);
            var w = converted.PixelWidth;
            var h = converted.PixelHeight;
            if (w <= 0 || h <= 0) return current;

            var stride = w * 4;
            var pixels = new byte[stride * h];
            converted.CopyPixels(pixels, stride, 0);

            Hangline.Core.OcrPreprocess.StretchContrast(pixels, w, h);

            var result = BitmapSource.Create(
                w, h, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, pixels, stride);
            result.Freeze();
            return result;
        }
        catch (Exception ex)
        {
            Log.Debug($"OCR 预处理失败，回退原图：{ex.GetType().Name}");
            return source;
        }
    }

    /// <summary>
    /// 创建引擎：优先简体/繁体中文，其次用户配置语言。任何异常都吞掉返回 null
    /// （这句是「不能崩」的落点）。
    /// </summary>
    private static OcrEngine? CreateEngine()
    {
        try
        {
            var langs = OcrEngine.AvailableRecognizerLanguages;
            if (langs.Count == 0)
            {
                Log.Error("本机没有可用的 OCR 识别语言包，识别图中文字将不可用");
                return null;
            }

            foreach (var l in langs)
            {
                if (l.LanguageTag.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                {
                    var zh = OcrEngine.TryCreateFromLanguage(l);
                    if (zh is not null) return zh;
                }
            }

            var fallback = OcrEngine.TryCreateFromUserProfileLanguages();
            if (fallback is null)
            {
                Log.Error("OCR 引擎创建失败（用户配置语言不可用）");
            }
            return fallback;
        }
        catch (Exception ex)
        {
            Log.Error("创建 OCR 引擎时异常", ex);
            return null;
        }
    }
}
