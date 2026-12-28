using System.IO;
using FileDock.Model3D.Geometry;

namespace FileDock.Model3D.IO;

/// <summary>
/// Autodesk FBX（.fbx。バイナリと ASCII、版 6.1 と 7.x）。外部のライブラリは使わず、メッシュを Model の配置どおりに置いて、法線・UV・材質・画像と一緒に返す。
/// 骨での変形・表情・動きは当てず、NURBS・パッチの面は出さない。画像は埋め込みのものか、TextureLocator が見つけたファイル。
/// </summary>
public static class FbxReader
{
    public static RawModel Read(string path, CancellationToken cancellationToken = default)
        => Read(ModelFile.ReadAllBytes(path, cancellationToken), Path.GetFileNameWithoutExtension(path), path, cancellationToken);

    /// <param name="path">外の画像を探す元の場所（無ければ null。埋め込みの画像だけを使う）。</param>
    public static RawModel Read(byte[] data, string name, string? path = null, CancellationToken cancellationToken = default)
    {
        var document = FbxDocument.Parse(data, cancellationToken);
        return new FbxScene(document, name, path, cancellationToken).Build();
    }
}
