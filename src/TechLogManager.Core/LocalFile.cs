namespace TechLogManager;

internal static class LocalFile
{
    /// <summary>
    /// Writes a file. It is written to "{path}.part" first so an interrupted download never looks complete.
    /// </summary>
    public static async Task WriteAsync(string path, Func<Stream, Task> write)
    {
        var partPath = path + ".part";
        try
        {
            await using (var stream = File.Create(partPath))
            {
                await write(stream);
            }

            File.Move(partPath, path, true);
        }
        finally
        {
            File.Delete(partPath); // Does nothing if it was moved
        }
    }
}
