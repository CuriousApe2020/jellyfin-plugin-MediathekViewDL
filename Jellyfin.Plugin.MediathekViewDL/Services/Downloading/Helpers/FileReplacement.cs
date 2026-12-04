using System.IO;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Helpers;

/// <summary>
/// Puts a finished file in place of an existing one without a moment where neither exists in
/// a usable state: the old file is renamed to a backup first and restored if the move fails.
/// </summary>
public static class FileReplacement
{
    /// <summary>
    /// Replaces <paramref name="destinationPath"/> with <paramref name="replacementPath"/>.
    /// </summary>
    /// <param name="replacementPath">The finished new file.</param>
    /// <param name="destinationPath">The file to replace.</param>
    public static void Replace(string replacementPath, string destinationPath)
    {
        if (!File.Exists(destinationPath))
        {
            File.Move(replacementPath, destinationPath);
            return;
        }

        var backupPath = destinationPath + ".mvdl-old";
        File.Move(destinationPath, backupPath, overwrite: true);
        try
        {
            File.Move(replacementPath, destinationPath);
        }
        catch
        {
            File.Move(backupPath, destinationPath, overwrite: true);
            throw;
        }

        File.Delete(backupPath);
    }
}
