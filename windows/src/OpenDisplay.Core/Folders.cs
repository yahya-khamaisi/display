namespace OpenDisplay.Core;

/// <summary>The app's folders, moved from where an earlier version kept them (the app was called Open Display).</summary>
public static class Folders
{
    /// <summary>
    /// The folder to keep files in, moving them first from <paramref name="movingFrom"/>. Moves the
    /// whole folder when the new one doesn't exist yet; otherwise moves over what the new one lacks.
    /// If the move fails (a file in use), the old folder is used as it is, and the next start tries
    /// again. Never throws.
    /// </summary>
    public static string Use(string folder, string movingFrom)
    {
        try
        {
            if (!Directory.Exists(movingFrom)) return folder;
            if (!Directory.Exists(folder))
            {
                Directory.Move(movingFrom, folder);
                return folder;
            }
            foreach (var item in Directory.EnumerateFileSystemEntries(movingFrom).ToList())
            {
                var target = Path.Combine(folder, Path.GetFileName(item));
                if (File.Exists(target) || Directory.Exists(target)) continue;
                try
                {
                    if (Directory.Exists(item)) Directory.Move(item, target);
                    else File.Move(item, target);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            if (!Directory.EnumerateFileSystemEntries(movingFrom).Any()) Directory.Delete(movingFrom);
            return folder;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Directory.Exists(movingFrom) && !Directory.Exists(folder) ? movingFrom : folder;
        }
    }
}
