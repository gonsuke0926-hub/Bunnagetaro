using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Bunnagetaro5.Services;

/// <summary>内蔵 OCR で読んだ段落1つ。X・Y・W・H は画像の幅・高さに対する割合（0〜1）</summary>
public sealed record OcrBlock(string Text, double X, double Y, double W, double H)
{
    /// <summary>画素の矩形 r（画像 w×h の中）から割合を作る。画像の外へはみ出した分は切る</summary>
    public static OcrBlock FromPixels(string text, Rectangle r, int w, int h)
    {
        if (w <= 0 || h <= 0) return new OcrBlock(text, 0, 0, 0, 0);
        double x0 = Math.Clamp(r.Left / (double)w, 0, 1), y0 = Math.Clamp(r.Top / (double)h, 0, 1);
        double x1 = Math.Clamp(r.Right / (double)w, 0, 1), y1 = Math.Clamp(r.Bottom / (double)h, 0, 1);
        return new OcrBlock(text, x0, y0, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0));
    }
}

/// <summary>
/// 内蔵の OCR（PP-OCRv6 medium / small を ONNX Runtime で動かす）。
/// プリセットの「モデル」に <see cref="ModelName"/> または <see cref="SmallModelName"/> を選ぶと、Ollama を使わずにここで文字を読む。
/// モデルは exe の横の Models\ppocrv6 と Models\ppocrv6-small（ビルドの時に落として同梱する）。初めて使う時に読み込み、
/// 終わるまで置いておく（約0.5GB）。読むのは1度に1枚ずつ（CPU を取り合わない）。
/// 読むのは GPU（DirectML）で、使えない PC では ONNX Runtime の CPU の作りへ戻す。
/// </summary>
public static class BuiltinOcr
{
    /// <summary>プリセットのモデル欄に出す名前（config.json にもこの名前で残る）。
    /// Ollama のモデル名は空白・全角かっこを含まないので重ならない。</summary>
    public const string ModelName = "PP-OCRv6（内蔵）";
    /// <summary>軽量・高速版の内蔵 OCR</summary>
    public const string SmallModelName = "PP-OCRv6 small（内蔵）";
    public static readonly string[] ModelNames = { ModelName, SmallModelName };
    public const string SizeSmall = "small", SizeMedium = "medium";

    public static string ModelForSize(string? size) => (size ?? "").Trim() == SizeMedium ? ModelName : SmallModelName;
    public static string SizeOfModel(string? model) => (model ?? "").Trim() == ModelName ? SizeMedium : SizeSmall;

    public static bool IsBuiltin(string? model)
    {
        var m = (model ?? "").Trim();
        return m == ModelName || m == SmallModelName;
    }

    internal static string NormalizeModel(string? model) => (model ?? "").Trim() == SmallModelName ? SmallModelName : ModelName;

    /// <summary>テストが別の場所のモデルを使う時だけ差し替える</summary>
    internal static string ModelDir { get; set; } = Path.Combine(AppContext.BaseDirectory, "Models", "ppocrv6");
    internal static string SmallModelDir { get; set; } = Path.Combine(AppContext.BaseDirectory, "Models", "ppocrv6-small");

    internal static string DirOf(string? model) => NormalizeModel(model) == SmallModelName ? SmallModelDir : ModelDir;

    private static readonly string[] Files = { "det.onnx", "rec.onnx", "rec.yml" };

    public static bool ModelsPresent(string? model = null)
    {
        var dir = DirOf(model);
        return Files.All(f => File.Exists(Path.Combine(dir, f)));
    }

    private static readonly object Gate = new();
    private static PpOcrEngine? _engine;
    private static string _engineModel = "";
    private static readonly SemaphoreSlim RunLock = new(1, 1);

    private static PpOcrEngine Engine(string? model = null)
    {
        string m = NormalizeModel(model);
        lock (Gate)
        {
            if (_engine is not null && _engineModel == m) return _engine;
            _engine?.Dispose();
            _engine = null;
            _engineModel = "";
            string dir = DirOf(m);
            if (!ModelsPresent(m))
                throw new OllamaException(Lang.T("内蔵の OCR のモデルが見つかりません（" + dir + "）。配布フォルダごと置き直してください",
                    "Built-in OCR model not found (" + dir + "). Re-extract all files from the zip folder"));
            var sw = Stopwatch.StartNew();
            _engine = new PpOcrEngine(Path.Combine(dir, "det.onnx"), Path.Combine(dir, "rec.onnx"),
                                      Path.Combine(dir, "rec.yml"));
            _engineModel = m;
            AppLog.Info(Lang.T("内蔵の OCR を読み込みました（" + m + "・" + _engine.Backend + "・" + sw.ElapsedMilliseconds + "ms）",
                               "Loaded built-in OCR (" + m.Replace("（内蔵）", " (built-in)") + ", " + _engine.Backend + ", " + sw.ElapsedMilliseconds + " ms)"));
            return _engine;
        }
    }

    /// <summary>裏で読み込んでおく（起動時・プリセットを切り替えた時。失敗は app.log だけ）。
    /// GPU の時はよく使う幅の段も 1 段ずつ空回ししておき、初回から遅くならないようにする</summary>
    public static Task WarmAsync(string? model = null) => Task.Run(async () =>
    {
        try
        {
            string m = NormalizeModel(model);
            PpOcrEngine eng;
            await RunLock.WaitAsync().ConfigureAwait(false);
            try { eng = Engine(m); }
            finally { RunLock.Release(); }
            if (eng.Backend != PpOcrEngine.BackendGpu) return;
            foreach (int w in PpOcrEngine.WarmWidthSteps)
            {
                await RunLock.WaitAsync().ConfigureAwait(false);
                try
                {
                    PpOcrEngine? cur;
                    lock (Gate) cur = _engineModel == m ? _engine : null;
                    if (cur is null || cur.Backend != PpOcrEngine.BackendGpu) return;
                    cur.WarmWidth(w);
                }
                finally { RunLock.Release(); }
            }
        }
        catch (Exception ex) { AppLog.Warning(Lang.T("内蔵の OCR の読み込みに失敗: ", "Failed to load the built-in OCR: ") + ex.Message); }
    });

    internal static int[] WarmedWidths(string? model = null) => Engine(model).RecWidthsSeen();

    public static bool Loaded { get { lock (Gate) return _engine is not null; } }

    /// <summary>読み込んだモデルを外す（アプリの終了時）。
    /// 読んでいる最中（ReadAsync・WarmAsync が RunLock を持っている間）に外すと推論中の物を壊すので、
    /// RunLock を待ってから外す。待っても空かない時は外さない（安全な方。終了ならプロセスごと片づく）</summary>
    public static bool Unload(int timeoutMs = 5000)
    {
        if (!RunLock.Wait(timeoutMs))
        {
            AppLog.Warning(Lang.T("内蔵の OCR: 読んでいる最中なのでモデルを外さなかった", "Built-in OCR: the model was not unloaded because a read is in progress"));
            return false;
        }
        try
        {
            lock (Gate)
            {
                _engine?.Dispose();
                _engine = null;
                _engineModel = "";
            }
            return true;
        }
        finally { RunLock.Release(); }
    }

    /// <summary>PNG（base64）の文字を読み、行ごとに改行でつないで返す。やめる時は OllamaCancelledException。
    /// paragraphs: 画面の折り返しで切れた行を段落の1行につなぐ（訳す前の書き起こし用）</summary>
    public static Task<string> ReadAsync(string imageB64, CancellationToken ct = default,
        Dictionary<string, object?>? diag = null, bool paragraphs = false, string? model = null) =>
        RunAsync(imageB64, ct, diag, model, (r, _, _) =>
        {
            var lines = paragraphs ? PpOcrPost.JoinParagraphs(r.Items) : r.Lines;
            if (diag is not null && paragraphs) diag["builtin_ocr_paragraphs"] = lines.Count;
            return string.Join("\n", lines);
        });

    /// <summary>段落ごとの文と位置。位置は画像の幅・高さに対する割合（0〜1）。
    /// 段落（区画）はレイアウトのモデル（PP-DocLayoutV3）が決める。
    /// まず区画を見つけて onRegions に渡し（文はまだ空。解答欄はその所をマスクする＝今そこを処理していると分かる）、
    /// 次に内蔵 OCR で行を読み、行を「いちばん重なる区画」に入れて区画ごとにつなぐ（AssignToRegions）。
    /// モデルが無い・動かない時は従来の段落のつなぎを使う。
    /// 送る前の画像の加工（ImagePrep.SendPrep）は縦横を同じ割合で変えるだけなので、割合なら撮った枠の中の位置と同じになる。
    /// やめる時は OllamaCancelledException</summary>
    public static Task<List<OcrBlock>> ReadBlocksAsync(string imageB64, CancellationToken ct = default,
        Dictionary<string, object?>? diag = null, string? model = null, Action<IReadOnlyList<OcrBlock>>? onRegions = null,
        float scoreThreshold = LayoutModel.ScoreThreshold, bool dropInside = true) =>
        RunCoreAsync(imageB64, ct, diag, model, (eng, bgr, w, h) =>
        {
            var regions = DetectRegions(bgr, w, h, diag, scoreThreshold, dropInside);
            if (regions is { Count: > 0 })
                onRegions?.Invoke(regions.Select(q => OcrBlock.FromPixels("", q.R, w, h)).ToList());
            ct.ThrowIfCancellationRequested();
            var r = ReadWith(eng, bgr, w, h, ct, diag, model);
            List<(Rectangle R, string S)> paras = regions is { Count: > 0 } && r.WordBoxes is not null && r.WordTexts is not null
                ? PpOcrPost.AssignToRegions(r.WordBoxes, r.WordTexts, regions)
                : PpOcrPost.JoinParagraphItems(r.Items);
            if (diag is not null) diag["builtin_ocr_paragraphs"] = paras.Count;
            return paras.Select(p => OcrBlock.FromPixels(p.S, p.R, w, h)).ToList();
        });

    /// <summary>読む本体（1度に1枚・やめる・diag は ReadAsync と ReadBlocksAsync で同じ）。post で結果の形を決める</summary>
    private static Task<T> RunAsync<T>(string imageB64, CancellationToken ct, Dictionary<string, object?>? diag,
        string? model, Func<PpOcrEngine.Result, int, int, T> post) =>
        RunCoreAsync(imageB64, ct, diag, model, (eng, bgr, w, h) => post(ReadWith(eng, bgr, w, h, ct, diag, model), w, h));

    private static PpOcrEngine.Result ReadWith(PpOcrEngine eng, byte[] bgr, int w, int h, CancellationToken ct,
        Dictionary<string, object?>? diag, string? model)
    {
        var r = eng.Read(bgr, w, h, ct);
        if (diag is not null)
        {
            diag["builtin_ocr_model"] = NormalizeModel(model);
            diag["builtin_ocr_det_ms"] = Math.Round(r.DetMs, 1);
            diag["builtin_ocr_rec_ms"] = Math.Round(r.RecMs, 1);
            diag["builtin_ocr_boxes"] = r.Boxes;
            diag["builtin_ocr_backend"] = eng.Backend;
        }
        return r;
    }

    /// <summary>1度に1枚だけ（RunLock）、画像を BGR にして body を動かす</summary>
    private static async Task<T> RunCoreAsync<T>(string imageB64, CancellationToken ct, Dictionary<string, object?>? diag,
        string? model, Func<PpOcrEngine, byte[], int, int, T> body)
    {
        byte[] png = Convert.FromBase64String(imageB64);
        string m = NormalizeModel(model);
        return await Task.Run(async () =>
        {
            try { await RunLock.WaitAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw new OllamaCancelledException(); }
            try
            {
                var eng = Engine(m);
                var (bgr, w, h) = DecodeBgr(png);
                return body(eng, bgr, w, h);
            }
            catch (OperationCanceledException) { throw new OllamaCancelledException(); }
            finally { RunLock.Release(); }
        }, CancellationToken.None).ConfigureAwait(false);
    }

    // ---- レイアウトのモデル（初めて使う時に読み込む。無い・読めない時は null のまま、従来のつなぎ方） ----
    private static LayoutModel? _layoutModel;
    private static bool _layoutTried;
    internal static string LayoutModelPath = LayoutModel.DefaultPath;

    /// <summary>区画を見つける（RunLock の中で呼ぶ）。モデルが使えなければ null</summary>
    internal static List<LayoutRegion>? DetectRegions(byte[] bgr, int w, int h, Dictionary<string, object?>? diag,
        float scoreThreshold = LayoutModel.ScoreThreshold, bool dropInside = true)
    {
        lock (Gate)
        {
            if (!_layoutTried)
            {
                _layoutTried = true;
                try
                {
                    if (File.Exists(LayoutModelPath))
                    {
                        var sw = Stopwatch.StartNew();
                        _layoutModel = new LayoutModel(LayoutModelPath);
                        AppLog.Info(Lang.T("レイアウトのモデルを読み込みました（" + _layoutModel.Backend + "・" + sw.ElapsedMilliseconds + "ms）",
                                           "Loaded layout model (" + _layoutModel.Backend + ", " + sw.ElapsedMilliseconds + " ms)"));
                    }
                    else AppLog.Warning(Lang.T("レイアウトのモデルがありません: ", "Layout model not found: ") + LayoutModelPath);
                }
                catch (Exception ex) { AppLog.Warning(Lang.T("レイアウトのモデルを読み込めません: ", "Could not load the layout model: ") + ex.Message); }
            }
        }
        if (_layoutModel is null) return null;
        try
        {
            var sw = Stopwatch.StartNew();
            var regions = _layoutModel.Detect(bgr, w, h, scoreThreshold, dropInside);
            if (diag is not null)
            {
                diag["layout_model_ms"] = Math.Round(sw.Elapsed.TotalMilliseconds, 1);
                diag["layout_model_backend"] = _layoutModel.Backend;
                diag["layout_regions"] = regions.Count;
                diag["layout_labels"] = string.Join(",", regions.Select(q => q.Label));
            }
            return regions;
        }
        catch (Exception ex)
        {
            AppLog.Warning(Lang.T("レイアウトのモデルで区画を探せません: ", "Could not find regions with the layout model: ") + ex.Message);
            return null;
        }
    }

    /// <summary>VLM で位置の反映をする時に使う。区画を見つけ、区画ごとに切り抜いた画像（PNG の base64）を返す。
    /// 区画が無い・モデルが使えない時は空。内蔵 OCR は使わない（読み込まない）</summary>
    public static Task<(List<OcrBlock> Blocks, List<string> Crops)> DetectRegionCropsAsync(string imageB64,
        CancellationToken ct = default, Dictionary<string, object?>? diag = null,
        float scoreThreshold = LayoutModel.ScoreThreshold, bool dropInside = true)
    {
        byte[] png = Convert.FromBase64String(imageB64);
        return Task.Run(async () =>
        {
            try { await RunLock.WaitAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw new OllamaCancelledException(); }
            try
            {
                var (bgr, w, h) = DecodeBgr(png);
                var regions = DetectRegions(bgr, w, h, diag, scoreThreshold, dropInside);
                var blocks = new List<OcrBlock>();
                var crops = new List<string>();
                if (regions is null) return (blocks, crops);
                foreach (var q in regions)
                {
                    // 字の端が切れないよう少しだけ広げて切り抜く
                    var r = Rectangle.Intersect(Rectangle.Inflate(q.R, 4, 4), new Rectangle(0, 0, w, h));
                    if (r.Width < 4 || r.Height < 4) continue;
                    blocks.Add(OcrBlock.FromPixels("", q.R, w, h));
                    crops.Add(EncodePngB64(bgr, w, r));
                }
                return (blocks, crops);
            }
            finally { RunLock.Release(); }
        }, CancellationToken.None);
    }

    /// <summary>BGR の画像の r の所を PNG（base64）にする</summary>
    internal static string EncodePngB64(byte[] bgr, int w, Rectangle r)
    {
        var crop = PpOcrPost.Crop(bgr, w, r);
        using var bmp = new Bitmap(r.Width, r.Height, PixelFormat.Format24bppRgb);
        var data = bmp.LockBits(new Rectangle(0, 0, r.Width, r.Height), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
        try
        {
            for (int y = 0; y < r.Height; y++)
                Marshal.Copy(crop, y * r.Width * 3, data.Scan0 + y * data.Stride, r.Width * 3);
        }
        finally { bmp.UnlockBits(data); }
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return Convert.ToBase64String(ms.ToArray());
    }

    /// <summary>PNG を BGR の並び（1画素3バイト・詰めた行）にする。WPF の画像はスレッドを選ぶので System.Drawing で読む。</summary>
    internal static (byte[] Bgr, int W, int H) DecodeBgr(byte[] png)
    {
        using var ms = new MemoryStream(png);
        using var src = new Bitmap(ms);
        int w = src.Width, h = src.Height;
        using var bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.White);   // 透過は白の上に置く
            g.DrawImage(src, new Rectangle(0, 0, w, h));
        }
        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            var o = new byte[w * h * 3];
            for (int y = 0; y < h; y++)
                Marshal.Copy(data.Scan0 + y * data.Stride, o, y * w * 3, w * 3);
            return (o, w, h);
        }
        finally { bmp.UnlockBits(data); }
    }
}
