using System.Diagnostics;
using System.IO;
using FileDock.Model3D.Fusion;
using FileDock.Model3D.Geometry;

namespace FileDock.Model3D.IO;

/// <summary>読み込んで描画用に整えたモデル。</summary>
public sealed class LoadedModel
{
    internal LoadedModel(string path, RawModel raw, RenderMesh mesh, IReadOnlyList<string> notes, TimeSpan readTime, TimeSpan prepareTime)
    {
        Path = path;
        Format = raw.Format;
        DefaultUp = raw.DefaultUp;
        UnitsAssumed = raw.UnitsAssumed;
        Notes = notes;
        PartCount = raw.Parts.Count;
        SourceTriangleCount = raw.TriangleCount;
        Mesh = mesh;
        ReadTime = readTime;
        PrepareTime = prepareTime;
    }

    public string Path { get; }
    public ModelFormat Format { get; }
    public UpAxis DefaultUp { get; }
    public bool UnitsAssumed { get; }

    /// <summary>表示していないもの・元と違って見えるところ（情報の行のツールチップに出す）。</summary>
    public IReadOnlyList<string> Notes { get; }

    public int PartCount { get; }

    /// <summary>ファイルの三角形の数（潰れたものを捨てる前）。</summary>
    public long SourceTriangleCount { get; }

    public RenderMesh Mesh { get; }

    /// <summary>ファイルを読むまで（STEP は変換を含む）。</summary>
    public TimeSpan ReadTime { get; }

    /// <summary>溶接・法線・輪郭の線を作るまで。</summary>
    public TimeSpan PrepareTime { get; }
}

/// <summary>拡張子で読み方を決めて読み込む（UI スレッドの外で呼ぶ）。</summary>
public static class ModelLoader
{
    private static readonly string[] StepExtensions = [".step", ".stp", ".iges", ".igs"];

    /// <summary>扱える拡張子（小文字、点付き）。</summary>
    public static IReadOnlyList<string> Extensions { get; } = [".stl", ".obj", ".3mf", ".step", ".stp", ".iges", ".igs", ".fbx", ".blend", ".f3d", ".fdmesh"];

    public static bool IsSupported(string path) => Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    public static bool NeedsConverter(string path) => StepExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    public static async Task<LoadedModel> LoadAsync(string path, StepConverter? converter, IProgress<ModelLoadProgress>? progress,
        CancellationToken cancellationToken)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        var sw = Stopwatch.StartNew();
        RawModel raw;
        try
        {
            if (NeedsConverter(path))
            {
                progress?.Report(new ModelLoadProgress("STEP を変換中…"));
                converter ??= new StepConverter(cache: new ModelCache());
                var (meshPath, owns) = await converter.ConvertAsync(path, progress, cancellationToken).ConfigureAwait(false);
                try
                {
                    progress?.Report(new ModelLoadProgress("読み込み中…"));
                    raw = await Task.Run(() => FdMeshReader.Read(meshPath, ModelFormat.Step, cancellationToken), cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    if (owns) StepConverter.TryDelete(meshPath);
                }
            }
            else if (FusionReader.IsSupported(path))
            {
                progress?.Report(new ModelLoadProgress("Fusion のファイルを読み込み中…"));
                converter ??= new StepConverter(cache: new ModelCache());
                var fusion = await Task.Run(() => FusionReader.Open(path, cancellationToken), cancellationToken).ConfigureAwait(false);
                var (meshPath, owns) = await converter.ConvertAsync(path, progress, cancellationToken, s => fusion.WriteStep(s, cancellationToken)).ConfigureAwait(false);
                try
                {
                    progress?.Report(new ModelLoadProgress("読み込み中…"));
                    raw = await Task.Run(() => fusion.Assemble(FdMeshReader.Read(meshPath, ModelFormat.Fusion, cancellationToken), cancellationToken), cancellationToken)
                        .ConfigureAwait(false);
                }
                finally
                {
                    if (owns) StepConverter.TryDelete(meshPath);
                }
            }
            else
            {
                progress?.Report(new ModelLoadProgress("読み込み中…"));
                raw = await Task.Run(() => ext switch
                {
                    ".stl" => StlReader.Read(path, cancellationToken),
                    ".obj" => ObjReader.Read(path, cancellationToken),
                    ".3mf" => ThreeMfReader.Read(path, cancellationToken),
                    ".fbx" => FbxReader.Read(path, cancellationToken),
                    ".blend" => BlendReader.Read(path, cancellationToken),
                    ".fdmesh" => FdMeshReader.Read(path, ModelFormat.FdMesh, cancellationToken),
                    _ => throw new ModelLoadException("この形式の 3D モデルは表示できません"),
                }, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ModelLoadException($"ファイルを読めません（{ex.Message}）", ex);
        }
        catch (OutOfMemoryException ex)
        {
            throw new ModelLoadException("メモリが足りないため表示できません", ex);
        }
        var readTime = sw.Elapsed;
        ModelLimits.Check(raw.TriangleCount);
        if (raw.TriangleCount == 0) throw new ModelLoadException("三角形がありません");

        progress?.Report(new ModelLoadProgress("形を整えています…"));
        sw.Restart();
        RenderMesh mesh;
        var notes = raw.Notes;
        try
        {
            (mesh, var failed) = await Task.Run(() =>
            {
                var textures = TextureDecoder.DecodeAll(raw.Parts, cancellationToken, out var missing);
                return (RenderMeshBuilder.Build(raw.Parts, cancellationToken: cancellationToken, textures: textures), missing);
            }, cancellationToken).ConfigureAwait(false);
            if (failed > 0) notes = [.. notes, $"読めない画像が {failed} 枚あります（材質の色で表示）"];
        }
        catch (OutOfMemoryException ex)
        {
            throw new ModelLoadException("メモリが足りないため表示できません", ex);
        }
        if (mesh.TriangleCount == 0) throw new ModelLoadException("表示できる三角形がありません（すべて潰れています）");
        return new LoadedModel(path, raw, mesh, notes, readTime, sw.Elapsed);
    }
}
