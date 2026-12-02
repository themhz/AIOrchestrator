using System.Text;

// Writes a file in one step: the text goes to <path>.tmp, which then replaces <path>. A failed save never leaves half a file.
//
// On Windows the replace fails with "Access to the path is denied" / "being used by another process" while ANOTHER process has the target (or the
// new file) open at that moment: an antivirus scan, a backup or sync tool, an editor - or a test that reads the file. That is a moment, not a
// state, so the replace is tried again for a short while (about three seconds in all) before the error is reported. Real errors (no permission,
// disk full) still fail, after those attempts; the temporary file is then removed.
public static class AtomicFile
{
    private const int Attempts = 40;

    public static void WriteAllText(string path, string text)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, text, new UTF8Encoding(false));
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(temp, path, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt >= Attempts)
                {
                    try { File.Delete(temp); } catch (Exception) { /* nothing more to do */ }
                    throw;
                }
                Thread.Sleep(Math.Min(10 * attempt, 100));
            }
        }
    }
}
