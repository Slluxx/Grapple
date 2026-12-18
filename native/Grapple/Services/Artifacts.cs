using System.Reflection;

namespace Grapple.Services;

/// <summary>Reads the tiny hook/shim binaries embedded in Grapple.exe.</summary>
public static class Artifacts
{
    public static void Extract(string resourceName, string targetPath)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName)
                           ?? throw new InvalidOperationException($"Missing embedded file: {resourceName}");
        var dir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var temp = targetPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                stream.CopyTo(file);

            if (File.Exists(targetPath))
            {
                try
                {
                    File.Replace(temp, targetPath, null, ignoreMetadataErrors: true);
                }
                catch
                {
                    File.Copy(temp, targetPath, overwrite: true);
                }
            }
            else
            {
                File.Move(temp, targetPath);
            }
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { /* ignore */ }
        }
    }
}
