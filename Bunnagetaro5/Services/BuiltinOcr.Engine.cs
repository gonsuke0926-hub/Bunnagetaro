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

/// <summary>PP-OCRv6 の検出（det）と認識（rec）。前処理・後処理は PaddleOCR の既定に合わせた（横書きの画面向けの作り）。</summary>
public sealed class PpOcrEngine : IDisposable
{
    private readonly InferenceSession _det, _rec;
    private readonly string _detIn, _recIn;
    internal readonly string[] Dict;

    // PaddleOCR の既定（det の inference.yml・PaddleOCR 3.x の既定値）
    internal const int DetLimitMin = 64, DetLimitMax = 4000;
    internal const float DetThresh = 0.2f, BoxThresh = 0.45f;
    internal const double UnclipRatio = 1.4;
    internal const int RecH = 48, RecMinW = 320, RecMaxW = 3200;

    /// <summary>rec（行の読み取り）に使っている仕組み（"DirectML" か "CPU"）。det はいつも CPU</summary>
    public string Backend { get; }

    public const string BackendGpu = "DirectML", BackendCpu = "CPU";

    /// <summary>rec を GPU で動かしている間は、入れる幅を決まった段に切り上げる</summary>
    private readonly bool _bucketRec;

    /// <summary>GPU 推論（DirectML）は入力サイズが変わるたびに、そのサイズ用に作った内部リソース（1つ 35〜100MB）を保持し続ける。
    /// 行の幅はばらばらなので、そのままでは使うほどメモリが増える（60枚で 約9GB）。
    /// rec の幅をこの段に切り上げれば、保持するのは最大でこの数だけになる（右の余りは 0 で埋める）</summary>
    internal static readonly int[] RecWidthSteps = { 320, 640, 960, 1280, 1920, 2560, 3200 };

    /// <summary>起動時の裏温めで先に通しておくよく使う幅の段</summary>
    internal static readonly int[] WarmWidthSteps = { 320, 640, 960, 1280, 1920 };

    private static readonly float[] DetLut0 = MakeLut(0.485f, 0.229f);
    private static readonly float[] DetLut1 = MakeLut(0.456f, 0.224f);
    private static readonly float[] DetLut2 = MakeLut(0.406f, 0.225f);
    private static readonly float[] RecLut = MakeLut(0.5f, 0.5f);

    private static float[] MakeLut(float mean, float std)
    {
        var t = new float[256];
        for (int i = 0; i < 256; i++) t[i] = (i / 255f - mean) / std;
        return t;
    }

    /// <summary>テスト用: rec に入れた幅（GPU なら段の数より増えない）</summary>
    private readonly HashSet<int> _recWidths = new();
    internal int[] RecWidthsSeen() { lock (_recWidths) return _recWidths.Where(w => w > 64).OrderBy(w => w).ToArray(); }

    internal static int BucketRecWidth(int w)
    {
        foreach (var s in RecWidthSteps)
            if (w <= s) return s;
        return RecWidthSteps[^1];
    }

    /// <summary>指定した幅の段を GPU 用に 1 回だけ空回ししてコンパイルしておく</summary>
    internal void WarmWidth(int w)
    {
        if (!_bucketRec) return;
        int W = BucketRecWidth(w);
        lock (_recWidths) { if (_recWidths.Contains(W)) return; }
        var input = new DenseTensor<float>(new[] { 1, 3, RecH, W });
        using var _ = _rec.Run(new[] { NamedOnnxValue.CreateFromTensor(_recIn, input) });
        lock (_recWidths) _recWidths.Add(W);
    }

    public PpOcrEngine(string detPath, string recPath, string dictYml) : this(detPath, recPath, dictYml, failGpuForTest: false) { }

    /// <summary>failGpuForTest: テスト用。GPU（DirectML）の用意がうまくいかなかったことにして、CPU へ戻る道を通す</summary>
    internal PpOcrEngine(string detPath, string recPath, string dictYml, bool failGpuForTest)
    {
        Dict = PpOcrPost.ParseDict(File.ReadLines(dictYml));
        // det（文字の場所を探す）はいつも CPU 実行。det に入れる大きさは窓の大きさで毎回変わり、
        // GPU だと大きさごとに約100MBずつ増え続ける（切り上げても組み合わせが多すぎる）
        using (var detSo = CpuOptions()) _det = new InferenceSession(detPath, detSo);
        // ここから後で失敗した時（rec のモデルが壊れているなど）に、先に作った det を残さない
        try
        {
            _detIn = _det.InputMetadata.Keys.First();
            // rec（行を読む。時間の大半）は、まず GPU（DirectML）で読む。幅は RecWidthSteps に切り上げる。
            // 用意か試しの1回がうまくいかなければ（古い CPU・足りない DLL など）、CPU 実行へ黙って戻す
            InferenceSession? rec = null;
            try
            {
                if (failGpuForTest) throw new InvalidOperationException("テストで GPU（DirectML）を止めた");
                using (var gpuSo = GpuOptions()) rec = new InferenceSession(recPath, gpuSo);
                (_rec, _recIn, _bucketRec) = (rec, rec.InputMetadata.Keys.First(), true);
                TryRun();
                Backend = BackendGpu;
                return;
            }
            catch (Exception ex)
            {
                rec?.Dispose();
                AppLog.Warning(Lang.T("内蔵の OCR: GPU（DirectML）が使えないので CPU で読みます（" + ex.GetType().Name + ": " + ex.Message + "）",
                                      "Built-in OCR: GPU (DirectML) unavailable, falling back to CPU (" + ex.GetType().Name + ": " + ex.Message + ")"));
            }
            using (var recSo = CpuOptions()) _rec = new InferenceSession(recPath, recSo);
            try { _recIn = _rec.InputMetadata.Keys.First(); }
            catch { _rec.Dispose(); throw; }
            _bucketRec = false;
            Backend = BackendCpu;
        }
        catch
        {
            _det.Dispose();
            throw;
        }
    }

    /// <summary>OCR の推論・前処理に使うスレッドの数。全コアを使い切ると、クイックぶん投げのマウス・キーの
    /// フック（QuickInputWatcher）の応答が遅れ、OS にフックを黙って外されることがあるので、1コアは空けておく</summary>
    internal static int WorkerThreads { get; } = Math.Max(1, Environment.ProcessorCount - 1);

    // 1行ずつ・アリーナ無しが速さと使うメモリの釣り合いが良い
    internal static SessionOptions CpuOptions() => new()
    {
        GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
        IntraOpNumThreads = Math.Clamp(WorkerThreads, 1, 8),
        EnableCpuMemArena = false,
        EnableMemoryPattern = false,
    };

    /// <summary>GPU（DirectML。Windows の DirectX 12 が使える GPU なら NVIDIA・AMD・Intel のどれでも）。
    /// DirectML は「メモリの使い方の先読み」と「並べて動かす」に対応しないので切る（ONNX Runtime の決まり）</summary>
    internal static SessionOptions GpuOptions()
    {
        var so = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            EnableMemoryPattern = false,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
        };
        so.AppendExecutionProvider_DML(0);
        return so;
    }

    /// <summary>白い小さな画像で det と rec を1回ずつ動かす（GPU は動かして初めて失敗することがあるので、用意の時に確かめる）</summary>
    private void TryRun()
    {
        var white = Enumerable.Repeat((byte)255, 64 * 64 * 3).ToArray();
        Detect(white, 64, 64);
        Recognize(white, 64, 64, new Rectangle(0, 16, 64, 32));
    }

    public void Dispose()
    {
        _det.Dispose();
        _rec.Dispose();
    }

    /// <summary>Items は行の箱と文（段落につなぐ時に使う）</summary>
    /// WordBoxes・WordTexts は行にまとめる前の箱と文（位置の反映で行を分け直す時に使う）
    public sealed record Result(List<string> Lines, double DetMs, double RecMs, int Boxes, List<(Rectangle R, string S)> Items,
        List<Rectangle>? WordBoxes = null, List<string>? WordTexts = null);

    public Result Read(byte[] bgr, int w, int h, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var boxes = Detect(bgr, w, h);
        double detMs = sw.Elapsed.TotalMilliseconds;
        ct.ThrowIfCancellationRequested();
        sw.Restart();
        // 全行ぶんの rec の入力（1行 184KB〜1.8MB。どれも大きな物の置き場 LOH）を先に一度に作らず、
        // WorkerThreads 行ずつ並べて作っては読む。入れ物は ArrayPool から借りて使い回す（Gen2 の GC を減らす）
        var texts = new List<string>(boxes.Count);
        int chunk = Math.Max(1, WorkerThreads);
        var batch = new RecInput[Math.Min(chunk, boxes.Count)];
        var opts = new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = WorkerThreads };
        for (int start = 0; start < boxes.Count; start += chunk)
        {
            int n = Math.Min(chunk, boxes.Count - start);
            try
            {
                if (n > 1) Parallel.For(0, n, opts, i => batch[i] = PrepareRecInput(bgr, w, h, boxes[start + i]));
                else batch[0] = PrepareRecInput(bgr, w, h, boxes[start]);
                for (int i = 0; i < n; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    texts.Add(RunRec(batch[i].Tensor));
                }
            }
            finally
            {
                for (int i = 0; i < n; i++) { batch[i]?.Dispose(); batch[i] = null!; }
            }
        }
        double recMs = sw.Elapsed.TotalMilliseconds;
        var items = PpOcrPost.GroupLineItems(boxes, texts);
        return new Result(items.Select(l => l.S).ToList(), detMs, recMs, boxes.Count, items, boxes, texts);
    }

    private List<Rectangle> Detect(byte[] bgr, int w, int h)
    {
        var (rw, rh) = PpOcrPost.DetSize(w, h);
        var rs = PpOcrPost.ResizeBilinear(bgr, w, h, rw, rh);
        int plane = rw * rh;
        var input = new DenseTensor<float>(new[] { 1, 3, rh, rw });
        var span = input.Buffer.Span;
        var p0 = span.Slice(0, plane);
        var p1 = span.Slice(plane, plane);
        var p2 = span.Slice(plane * 2, plane);
        for (int i = 0, j = 0; i < plane; i++, j += 3)
        {
            p0[i] = DetLut0[rs[j]];
            p1[i] = DetLut1[rs[j + 1]];
            p2[i] = DetLut2[rs[j + 2]];
        }
        using var res = _det.Run(new[] { NamedOnnxValue.CreateFromTensor(_detIn, input) });
        // 出力を配列へ写さず、そのまま読む（res を片づける前に箱を取り終える）
        var prob = ((DenseTensor<float>)res.First().AsTensor<float>()).Buffer.Span;
        return PpOcrPost.Boxes(prob, rw, rh, w, h);
    }

    private string Recognize(byte[] bgr, int w, int h, Rectangle r)
    {
        using var input = PrepareRecInput(bgr, w, h, r);
        return RunRec(input.Tensor);
    }

    /// <summary>rec の入力1行分。中身は ArrayPool から借りた配列で、Dispose で返す</summary>
    internal sealed class RecInput : IDisposable
    {
        private float[]? _arr;
        public DenseTensor<float> Tensor { get; }

        public RecInput(int w)
        {
            int len = 3 * RecH * w;
            _arr = System.Buffers.ArrayPool<float>.Shared.Rent(len);
            var mem = new Memory<float>(_arr, 0, len);
            mem.Span.Clear();   // 借りた配列は前の中身が残っている。右の余りは 0（PaddleOCR と同じ）
            Tensor = new DenseTensor<float>(mem, new[] { 1, 3, RecH, w });
        }

        public void Dispose()
        {
            var a = Interlocked.Exchange(ref _arr, null);
            if (a is not null) System.Buffers.ArrayPool<float>.Shared.Return(a);
        }
    }

    private RecInput PrepareRecInput(byte[] bgr, int w, int h, Rectangle r)
    {
        var crop = PpOcrPost.Crop(bgr, w, r);
        int cw = r.Width, chh = r.Height;
        if (chh >= cw * 1.5) (crop, cw, chh) = PpOcrPost.Rotate90Ccw(crop, cw, chh); // 縦長は横にして読む（PaddleOCR と同じ）
        int tw = Math.Clamp((int)Math.Ceiling(RecH * (double)cw / chh), 1, RecMaxW);
        int W = Math.Max(RecMinW, tw);
        if (_bucketRec) W = BucketRecWidth(W);   // GPU の覚える大きさを決まった数にする
        lock (_recWidths) _recWidths.Add(W);
        var rs = PpOcrPost.ResizeBilinear(crop, cw, chh, tw, RecH);
        var rec = new RecInput(W);   // 右の余りは 0（PaddleOCR と同じ）
        var span = rec.Tensor.Buffer.Span;
        int hw = RecH * W;
        var p0 = span.Slice(0, hw);
        var p1 = span.Slice(hw, hw);
        var p2 = span.Slice(hw * 2, hw);
        for (int y = 0; y < RecH; y++)
        {
            int dstRow = y * W;
            int srcRow = y * tw * 3;
            for (int x = 0; x < tw; x++)
            {
                int s = srcRow + x * 3;
                int d = dstRow + x;
                p0[d] = RecLut[rs[s]];
                p1[d] = RecLut[rs[s + 1]];
                p2[d] = RecLut[rs[s + 2]];
            }
        }
        return rec;
    }

    private string RunRec(DenseTensor<float> input)
    {
        using var res = _rec.Run(new[] { NamedOnnxValue.CreateFromTensor(_recIn, input) });
        var o = (DenseTensor<float>)res.First().AsTensor<float>();
        // 辞書とモデルの文字の数がずれると、番号がずれた所から先の字が抜ける。黙って読み違えない
        if (o.Dimensions[2] != Dict.Length)
            throw new OllamaException(Lang.T($"内蔵の OCR の辞書（{Dict.Length}字）とモデル（{o.Dimensions[2]}字）が合いません",
                $"The built-in OCR dictionary ({Dict.Length} chars) does not match the model ({o.Dimensions[2]} chars)"));
        return PpOcrPost.CtcDecode(o.Buffer.Span, o.Dimensions[1], o.Dimensions[2], Dict);
    }

}
