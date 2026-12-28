using FileDock.Model3D.Geometry;

namespace FileDock.Model3D.IO;

public static class BlendReader
{
    public static RawModel Read(string path, CancellationToken cancellationToken = default)
        => throw new ModelLoadException("Blender のファイルの表示は準備中です");
}
