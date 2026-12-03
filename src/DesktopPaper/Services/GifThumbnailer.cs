using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DesktopPaper.Services;

/// <summary>
/// 从预览 GIF 里挑一张"完整的、清晰的"静帧。
///
/// 为什么不能直接取某一帧：
///  1. Wallpaper Engine 的 preview.gif 多为帧间差量编码——后一帧往往只画了"变化的那一小块"，
///     其余像素是透明索引。单取一帧会得到"半张图"（用户看到的"只挑了一个图层"）。
///  2. 动画里存在淡入淡出、运动模糊、闪白帧，只按亮度挑会挑到过渡帧，糊。
///
/// 所以这里自己做合成：按 GIF 规范逐帧叠加（处理 disposal / 帧偏移 / 透明索引），
/// 再在"亮度接近中位数"的候选里用拉普拉斯能量（边缘锐度）挑最清晰的一帧。
/// </summary>
internal static class GifThumbnailer
{
    public static BitmapSource? Load(string path, int maxWidth)
    {
        GifInfo? info = null;
        GifBitmapDecoder? decoder = null;
        try
        {
            info = GifInfo.Parse(path);
            decoder = new GifBitmapDecoder(new Uri(path), BitmapCreateOptions.IgnoreColorProfile,
                BitmapCacheOption.OnLoad);
        }
        catch
        {
            return null;
        }

        if (info is null || info.Frames.Count == 0 || decoder.Frames.Count != info.Frames.Count)
            return FallbackByLuma(decoder, maxWidth);

        int w = info.Width, h = info.Height;
        if (w <= 0 || h <= 0) return FallbackByLuma(decoder, maxWidth);

        int n = info.Frames.Count;
        var lumas = new double[n];
        var edges = new double[n];

        var canvas = NewCanvas(w, h);
        byte[]? restore = null;

        for (int i = 0; i < n; i++)
        {
            var f = info.Frames[i];
            Step(canvas, restore, info, i, decoder, ref restore);
            var (luma, edge) = Score(canvas, w, h);
            lumas[i] = luma;
            edges[i] = edge;
        }

        int pick = ChooseFrame(lumas, edges);

        // 复现到选中那一帧
        var final = NewCanvas(w, h);
        restore = null;
        for (int i = 0; i <= pick; i++)
            Step(final, restore, info, i, decoder, ref restore);

        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, final, w * 4);
        bmp.Freeze();
        return Fit(bmp, maxWidth);
    }

    // ------------------------------------------------------------------ 合成

    private static void Step(byte[] canvas, byte[]? restore, GifInfo info, int i,
        GifBitmapDecoder decoder, ref byte[]? restoreSnapshot)
    {
        var f = info.Frames[i];

        if (i > 0)
        {
            var pf = info.Frames[i - 1];
            if (pf.Disposal == 2) ClearRect(canvas, info.Width, info.Height, pf);
            else if (pf.Disposal == 3 && restore != null) Array.Copy(restore, canvas, canvas.Length);
        }

        if (f.Disposal == 3) restoreSnapshot = (byte[])canvas.Clone();

        var src = Decode(decoder.Frames[i], out int fw, out int fh);
        bool inPlace = fw == f.Width && fh == f.Height;
        Blit(canvas, info.Width, info.Height, src, fw, fh, inPlace ? f.Left : 0, inPlace ? f.Top : 0);
    }

    private static byte[] NewCanvas(int w, int h)
    {
        var buf = new byte[w * h * 4];
        for (int i = 0; i < buf.Length; i += 4)
        {
            buf[i] = 26; buf[i + 1] = 28; buf[i + 2] = 32; buf[i + 3] = 255;
        }
        return buf;
    }

    private static byte[] Decode(BitmapSource frame, out int w, out int h)
    {
        BitmapSource src = frame;
        if (frame.Format != PixelFormats.Bgra32)
            src = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        w = src.PixelWidth;
        h = src.PixelHeight;
        var buf = new byte[w * h * 4];
        src.CopyPixels(buf, w * 4, 0);
        return buf;
    }

    private static void ClearRect(byte[] canvas, int w, int h, GifFrameInfo f)
    {
        int x0 = Math.Max(0, f.Left), y0 = Math.Max(0, f.Top);
        int x1 = Math.Min(w, f.Left + f.Width), y1 = Math.Min(h, f.Top + f.Height);
        for (int y = y0; y < y1; y++)
        {
            int p = (y * w + x0) * 4;
            for (int x = x0; x < x1; x++, p += 4)
            {
                canvas[p] = 26; canvas[p + 1] = 28; canvas[p + 2] = 32; canvas[p + 3] = 255;
            }
        }
    }

    private static void Blit(byte[] canvas, int w, int h, byte[] src, int fw, int fh, int left, int top)
    {
        for (int y = 0; y < fh; y++)
        {
            int cy = top + y;
            if (cy < 0 || cy >= h) continue;
            int si = y * fw * 4;
            int ci = (cy * w + left) * 4;
            for (int x = 0; x < fw; x++, si += 4, ci += 4)
            {
                int cx = left + x;
                if (cx < 0 || cx >= w) continue;
                int a = src[si + 3];
                if (a == 0) continue;
                if (a == 255)
                {
                    canvas[ci] = src[si];
                    canvas[ci + 1] = src[si + 1];
                    canvas[ci + 2] = src[si + 2];
                }
                else
                {
                    canvas[ci] = (byte)((src[si] * a + canvas[ci] * (255 - a)) / 255);
                    canvas[ci + 1] = (byte)((src[si + 1] * a + canvas[ci + 1] * (255 - a)) / 255);
                    canvas[ci + 2] = (byte)((src[si + 2] * a + canvas[ci + 2] * (255 - a)) / 255);
                }
            }
        }
    }

    // ------------------------------------------------------------------ 打分

    /// <summary>返回平均亮度与平均拉普拉斯能量（后者越大越锐）。</summary>
    private static (double luma, double edge) Score(byte[] canvas, int w, int h)
    {
        var lum = new byte[w * h];
        long sum = 0;
        for (int i = 0, p = 0; i < lum.Length; i++, p += 4)
        {
            int v = (canvas[p] * 77 + canvas[p + 1] * 151 + canvas[p + 2] * 28) >> 8;
            lum[i] = (byte)v;
            sum += v;
        }

        double mean = (double)sum / lum.Length;
        double acc = 0;
        int count = 0;
        for (int y = 1; y < h - 1; y++)
        {
            int row = y * w;
            for (int x = 1; x < w - 1; x++)
            {
                int i = row + x;
                int lap = 4 * lum[i] - lum[i - 1] - lum[i + 1] - lum[i - w] - lum[i + w];
                acc += lap < 0 ? -lap : lap;
                count++;
            }
        }
        return (mean, count == 0 ? 0 : acc / count);
    }

    /// <summary>
    /// 挑选规则：避开片头片尾（常有标题淡入）、亮度必须在正常范围、
    /// 且亮度不能偏离全片中位数太多（避开闪白/黑场过渡），
    /// 最后在这些"稳"的帧里取最锐利的。
    /// </summary>
    private static int ChooseFrame(double[] lumas, double[] edges)
    {
        int n = lumas.Length;
        if (n <= 1) return 0;

        int lo = Math.Max(1, (int)(n * 0.08));
        int hi = Math.Min(n - 1, (int)(n * 0.92));
        if (hi < lo) { lo = 0; hi = n - 1; }

        var candidates = new List<int>(hi - lo + 1);
        for (int i = lo; i <= hi; i++) candidates.Add(i);

        var lit = candidates.Where(i => lumas[i] > 18 && lumas[i] < 246).ToList();
        if (lit.Count == 0)
            lit = Enumerable.Range(0, n).Where(i => lumas[i] > 6).ToList();
        if (lit.Count == 0) return 0;

        var sorted = lit.OrderBy(i => lumas[i]).ToList();
        double median = lumas[sorted[sorted.Count / 2]];

        var steady = lit.Where(i => Math.Abs(lumas[i] - median) <= 45).ToList();
        if (steady.Count == 0) steady = lit;

        int best = steady[0];
        double bestEdge = edges[best];
        foreach (var i in steady)
        {
            if (edges[i] > bestEdge) { bestEdge = edges[i]; best = i; }
        }
        return best;
    }

    // ------------------------------------------------------------------ 兜底

    /// <summary>结构解析失败时的旧策略：按亮度挑一帧，聊胜于无。</summary>
    private static BitmapSource? FallbackByLuma(GifBitmapDecoder decoder, int maxWidth)
    {
        if (decoder.Frames.Count == 0) return null;
        BitmapSource chosen = decoder.Frames[0];
        foreach (var frac in new[] { 1.0 / 3, 0.5, 0.16, 0.75 })
        {
            int idx = Math.Clamp((int)Math.Round((decoder.Frames.Count - 1) * frac), 0,
                decoder.Frames.Count - 1);
            if (MeanLuma(decoder.Frames[idx]) > 10) { chosen = decoder.Frames[idx]; break; }
        }
        return Fit(chosen, maxWidth);
    }

    private static double MeanLuma(BitmapSource source)
    {
        const int sample = 24;
        var small = new TransformedBitmap(source,
            new ScaleTransform((double)sample / source.PixelWidth, (double)sample / source.PixelHeight));
        var gray = new FormatConvertedBitmap(small, PixelFormats.Gray8, null, 0);
        var pixels = new byte[gray.PixelWidth * gray.PixelHeight];
        gray.CopyPixels(pixels, gray.PixelWidth, 0);
        if (pixels.Length == 0) return 255;
        long sum = 0;
        foreach (var b in pixels) sum += b;
        return (double)sum / pixels.Length;
    }

    /// <summary>只缩小、不放大：预览图本来就小，放大交给 WPF 的 Fant 缩放（更锐）。</summary>
    private static BitmapSource Fit(BitmapSource src, int maxWidth)
    {
        BitmapSource result = src;
        if (src.PixelWidth > maxWidth)
        {
            double s = (double)maxWidth / src.PixelWidth;
            result = new TransformedBitmap(src, new ScaleTransform(s, s));
        }
        var cached = new CachedBitmap(result, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        cached.Freeze();
        return cached;
    }
}

internal sealed class GifFrameInfo
{
    public int Left, Top, Width, Height;
    public int Disposal = 1;      // 0 未指定 / 1 保留 / 2 还原背景 / 3 还原上一帧
    public bool HasTransparency;
    public int Delay;             // 1/100 秒
}

internal sealed class GifInfo
{
    public int Width, Height;
    public List<GifFrameInfo> Frames { get; } = new();

    /// <summary>只读 GIF 的块结构（帧矩形/处置方式/透明标记），像素交给 WPF 解码。</summary>
    public static GifInfo? Parse(string path)
    {
        byte[] d;
        try { d = File.ReadAllBytes(path); }
        catch { return null; }
        if (d.Length < 14) return null;
        if (d[0] != 'G' || d[1] != 'I' || d[2] != 'F') return null;

        var info = new GifInfo
        {
            Width = d[6] | (d[7] << 8),
            Height = d[8] | (d[9] << 8),
        };
        if (info.Width <= 0 || info.Height <= 0) return null;

        int flags = d[10];
        int pos = 13;
        if ((flags & 0x80) != 0) pos += 3 * (1 << ((flags & 7) + 1));

        int disposal = 0, delay = 0;
        bool transparent = false;

        while (pos + 1 < d.Length)
        {
            byte b = d[pos++];

            if (b == 0x21)                          // 扩展块
            {
                if (pos >= d.Length) break;
                byte label = d[pos++];
                bool done = false;
                while (pos < d.Length && !done)
                {
                    int len = d[pos++];
                    if (len == 0) break;
                    if (pos + len > d.Length) return info;
                    if (label == 0xF9 && len >= 4)   // 图形控制扩展
                    {
                        int packed = d[pos];
                        disposal = (packed >> 2) & 7;
                        transparent = (packed & 1) != 0;
                        delay = d[pos + 1] | (d[pos + 2] << 8);
                    }
                    pos += len;
                    if (pos >= d.Length) done = true;
                }
            }
            else if (b == 0x2C)                     // 图像描述符
            {
                if (pos + 9 > d.Length) break;
                var f = new GifFrameInfo
                {
                    Left = d[pos] | (d[pos + 1] << 8),
                    Top = d[pos + 2] | (d[pos + 3] << 8),
                    Width = d[pos + 4] | (d[pos + 5] << 8),
                    Height = d[pos + 6] | (d[pos + 7] << 8),
                    Disposal = disposal == 0 ? 1 : disposal,
                    HasTransparency = transparent,
                    Delay = delay,
                };
                int imgFlags = d[pos + 8];
                pos += 9;
                if ((imgFlags & 0x80) != 0) pos += 3 * (1 << ((imgFlags & 7) + 1));
                pos++;                                // LZW 最小码长
                while (pos < d.Length)
                {
                    int len = d[pos++];
                    if (len == 0) break;
                    pos += len;
                }
                info.Frames.Add(f);
                disposal = 0; delay = 0; transparent = false;
            }
            else if (b == 0x3B) break;                // 结束符
            else break;
        }

        return info;
    }
}
