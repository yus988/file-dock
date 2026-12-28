using FileDock.Model3D.Acis;
using FileDock.Model3D.IO;
using Xunit.Abstractions;

namespace FileDock.Model3D.Tests;

/// <summary>手元の見本（FILEDOCK_ACIS_INPUTS。; 区切り）を STEP に直して書き出し、辺・頂点・面の食い違いを数える。見本が無ければ何もしない。</summary>
public class AcisSampleTests(ITestOutputHelper output)
{
    [Fact]
    public async Task ConvertSamples()
    {
        if (Environment.GetEnvironmentVariable("FILEDOCK_ACIS_INPUTS") is not { Length: > 0 } inputs) return;
        var folder = Environment.GetEnvironmentVariable("FILEDOCK_ACIS_OUTPUT") ?? Path.GetTempPath();
        foreach (var path in inputs.Split(';'))
        {
            var file = AcisFile.Parse(File.ReadAllBytes(path));
            var all = AcisStepWriter.Bodies(file).ToList();
            var bodies = all.Take(path.EndsWith('h') ? all.Count : 1000).Select(b => new AcisStepBody(file, b, $"b{b}")).ToList();
            var step = Path.Combine(folder, Path.GetFileNameWithoutExtension(path) + ".step");
            AcisStepResult result;
            using (var s = File.Create(step)) result = AcisStepDocument.Write(s, bodies);
            output.WriteLine($"{Path.GetFileName(path)}: 単位 {file.MillimetersPerUnit} 記録 {file.Count}/{file.ActiveCount} ボディ {all.Count} 書いた面 {result.Faces} 書けない面 {result.SkippedFaces}");
            var mesh = await new StepConverter(Environment.GetEnvironmentVariable("FILEDOCK_STEP2MESH")).ConvertAsync(step, null, default);
            var model = FdMeshReader.Read(mesh.Path);
            output.WriteLine($"   部品 {model.Parts.Count} 三角形 {model.TriangleCount}: "
                + string.Join(" ", model.Parts.GroupBy(p => p.Name).Take(40).Select(g => $"{g.Key}={g.Sum(p => p.TriangleCount)}")));
            StepConverter.TryDelete(mesh.Path);
        }
    }

    /// <summary>手元の 3D のファイル（FILEDOCK_MODEL_INPUTS。; 区切りか、1 行 1 つの一覧の .txt）を全部読み、三角形・外形・閉じていない辺の数を出す。</summary>
    [Fact]
    public async Task LoadSamples()
    {
        if (Environment.GetEnvironmentVariable("FILEDOCK_MODEL_INPUTS") is not { Length: > 0 } inputs) return;
        var files = inputs.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ? File.ReadAllLines(inputs) : inputs.Split(';');
        var lines = new string[files.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, files.Length), new ParallelOptions { MaxDegreeOfParallelism = 6 }, async (i, ct) =>
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var m = await ModelLoader.LoadAsync(files[i], new StepConverter(Environment.GetEnvironmentVariable("FILEDOCK_STEP2MESH")), null, ct);
                var s = m.Mesh.Bounds.Size;
                lines[i] = $"{Path.GetFileName(files[i])}\t{m.PartCount}\t{m.SourceTriangleCount}\t{s.X:0.###} x {s.Y:0.###} x {s.Z:0.###}\t{sw.ElapsedMilliseconds} ms\t{string.Join(" / ", m.Notes)}";
            }
            catch (Exception ex)
            {
                lines[i] = $"{Path.GetFileName(files[i])}\t失敗: {ex.GetType().Name} {ex.Message}";
            }
        });
        foreach (var line in lines) output.WriteLine(line);
    }
}
