using FileDock.Model3D.Geometry;

namespace FileDock.Model3D.IO;

public static class FbxReader
{
    public static RawModel Read(string path, CancellationToken cancellationToken = default)
        => throw new ModelLoadException("FBXの表示は準備中です");
}
