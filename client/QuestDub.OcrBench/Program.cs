using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using QuestDub.App.Services;
using QuestDub.Core.Matching;
using QuestDub.Core.Models;
using Windows.Graphics.Imaging;
using Windows.Storage;

Console.OutputEncoding = Encoding.UTF8;

string root = @"D:\Workspace\genshin-quest-dub";
var profile = JsonSerializer.Deserialize<GameProfile>(File.ReadAllText(Path.Combine(root, "profiles", "hoyoverse.genshin_impact.json")))!;
var script = JsonSerializer.Deserialize<QuestScript>(File.ReadAllText(Path.Combine(root, "workspace", "chapter_10283_full_script.json")))!;
string benchDir = Path.Combine(root, "workspace", "ocr_bench");
var cases = JsonSerializer.Deserialize<List<BenchCase>>(File.ReadAllText(Path.Combine(benchDir, "cases.json")))!;

var ocr = new WindowsOcrService();
Console.WriteLine($"OCR Engine: {ocr.EngineName} | Total Cases: {cases.Count} | Script Lines: {script.Lines.Count}");

double[] dlgRect = profile.Regions["dialogue"].Rect;
double[] spkRect = profile.Regions["speaker"].Rect;

// 预加载全部 110 帧到内存
var frames = new Dictionary<string, CapturedFrame>();
foreach (var c in cases)
{
    using var fs = File.OpenRead(Path.Combine(benchDir, c.File));
    using var stream = fs.AsRandomAccessStream();
    var dec = await BitmapDecoder.CreateAsync(stream);
    var pd = await dec.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, new BitmapTransform(), ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
    frames[c.File] = new CapturedFrame((int)dec.PixelWidth, (int)dec.PixelHeight, pd.DetachPixelData());
}

// 对比三种策略：1) Fixed WhiteSubtitle  2) Raw 原图 2x  3) Smart Dual (Raw 优先，未命中再退 WhiteSubtitle)
foreach (var strat in new[] { "WhiteSubtitle", "Raw", "Dual(Raw->White)" })
{
    Console.WriteLine($"\n================ Strategy: {strat} ================");
    var byScenario = cases.GroupBy(c => c.Scenario);
    var allOcrMs = new List<double>();
    var allMatchMs = new List<double>();
    int totalPos = 0, totalHit = 0, totalNoise = 0, totalFp = 0;

    foreach (var grp in byScenario)
    {
        int n = 0, hit = 0, fp = 0;
        var scOcrMs = new List<double>();
        var misses = new List<string>();

        foreach (var c in grp)
        {
            // 每条用例重置游标，测最严苛的全局匹配（实机有游标还会更准更快）
            var matcher = new DialogueMatcher(script, profile.Matching);
            var frame = frames[c.File];

            var swOcr = Stopwatch.StartNew();
            string dlg = "", spk = "";
            MatchResult? m = null;
            var swMatch = new Stopwatch();

            if (strat == "WhiteSubtitle")
            {
                dlg = await ocr.RecognizeRoiAsync(frame, dlgRect, OcrPreprocessMode.WhiteSubtitle);
                spk = string.IsNullOrWhiteSpace(dlg) ? "" : await ocr.RecognizeRoiAsync(frame, spkRect, OcrPreprocessMode.GoldSpeaker);
                swOcr.Stop();
                swMatch.Start();
                m = string.IsNullOrWhiteSpace(dlg) ? null : matcher.Match(dlg, spk);
                swMatch.Stop();
            }
            else if (strat == "Raw")
            {
                dlg = await ocr.RecognizeRoiAsync(frame, dlgRect, OcrPreprocessMode.Raw);
                spk = string.IsNullOrWhiteSpace(dlg) ? "" : await ocr.RecognizeRoiAsync(frame, spkRect, OcrPreprocessMode.Raw);
                swOcr.Stop();
                swMatch.Start();
                m = string.IsNullOrWhiteSpace(dlg) ? null : matcher.Match(dlg, spk);
                swMatch.Stop();
            }
            else
            {
                // Dual: Raw 优先（保抗锯齿+黑描边），未命中再跑 WhiteSubtitle 兜底
                dlg = await ocr.RecognizeRoiAsync(frame, dlgRect, OcrPreprocessMode.Raw);
                spk = string.IsNullOrWhiteSpace(dlg) ? "" : await ocr.RecognizeRoiAsync(frame, spkRect, OcrPreprocessMode.Raw);
                swMatch.Start();
                m = string.IsNullOrWhiteSpace(dlg) ? null : matcher.Match(dlg, spk);
                swMatch.Stop();
                if (m is null)
                {
                    var dlg2 = await ocr.RecognizeRoiAsync(frame, dlgRect, OcrPreprocessMode.WhiteSubtitle);
                    var spk2 = string.IsNullOrWhiteSpace(dlg2) ? spk : await ocr.RecognizeRoiAsync(frame, spkRect, OcrPreprocessMode.GoldSpeaker);
                    if (!string.IsNullOrWhiteSpace(dlg2))
                    {
                        dlg = dlg2; spk = spk2;
                        swMatch.Start();
                        m = matcher.Match(dlg2, spk2);
                        swMatch.Stop();
                    }
                }
                swOcr.Stop();
            }

            scOcrMs.Add(swOcr.Elapsed.TotalMilliseconds);
            allOcrMs.Add(swOcr.Elapsed.TotalMilliseconds);
            allMatchMs.Add(swMatch.Elapsed.TotalMilliseconds);
            n++;

            if (c.IsNoise)
            {
                totalNoise++;
                if (m is not null) { fp++; totalFp++; }
            }
            else
            {
                totalPos++;
                if (m is not null && m.Line.Id == c.ExpectedId)
                {
                    hit++; totalHit++;
                }
                else
                {
                    misses.Add($"exp=[{c.ExpectedSpeaker}]'{Trunc(c.ExpectedText, 14)}' -> ocr=[{spk}]'{Trunc(dlg, 14)}' match={(m?.Line.Id ?? "NONE")}");
                }
            }
        }

        scOcrMs.Sort();
        double p50 = scOcrMs[scOcrMs.Count / 2];
        double p95 = scOcrMs[(int)(scOcrMs.Count * 0.95)];
        if (grp.Key == "combat_noise")
            Console.WriteLine($"  {grp.Key,-18}: FalsePositive={fp}/{n} ({(double)fp / n * 100:F1}%) | OCR P50={p50:F1}ms P95={p95:F1}ms");
        else
            Console.WriteLine($"  {grp.Key,-18}: Hit={hit}/{n} ({(double)hit / n * 100:F1}%) | OCR P50={p50:F1}ms P95={p95:F1}ms");
        foreach (var ms in misses.Take(3))
            Console.WriteLine($"      MISS: {ms}");
    }

    allOcrMs.Sort();
    allMatchMs.Sort();
    Console.WriteLine($"  >> OVERALL: Dialogue Accuracy={totalHit}/{totalPos} ({(double)totalHit / totalPos * 100:F1}%) | Noise FP={totalFp}/{totalNoise}");
    Console.WriteLine($"  >> LATENCY: OCR P50={allOcrMs[allOcrMs.Count / 2]:F1}ms, P95={allOcrMs[(int)(allOcrMs.Count * 0.95)]:F1}ms | Matcher P50={allMatchMs[allMatchMs.Count / 2]:F2}ms, P95={allMatchMs[(int)(allMatchMs.Count * 0.95)]:F2}ms");
}

static string Trunc(string s, int n) => s.Length <= n ? s : s[..n] + "…";

sealed class BenchCase
{
    [JsonPropertyName("file")] public string File { get; set; } = "";
    [JsonPropertyName("scenario")] public string Scenario { get; set; } = "";
    [JsonPropertyName("expected_id")] public string ExpectedId { get; set; } = "";
    [JsonPropertyName("expected_speaker")] public string ExpectedSpeaker { get; set; } = "";
    [JsonPropertyName("expected_text")] public string ExpectedText { get; set; } = "";
    [JsonPropertyName("is_noise")] public bool IsNoise { get; set; }
}
