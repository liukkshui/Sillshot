namespace Sillshot.Services;

using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using Sillshot.Diagnostics;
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
/// 「Sillshot 测试 OCR 123」。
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
            // BitmapSource → SoftwareBitmap。OCR 要求 Bgra8 格式。
            var software = await ToSoftwareBitmapAsync(source).ConfigureAwait(false);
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
