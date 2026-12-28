namespace SystemTrace.Services;

/// <summary>
/// The running program's own .exe. The shared build is one file that holds every library, and .NET reads each from it
/// the first time it's needed. Windows allows moving a running .exe, and after that whatever wasn't read yet fails.
/// </summary>
public static class ProgramFile
{
    /// <summary>
    /// Keeps the file open so Windows refuses to move, rename or delete it until the result is disposed.
    /// Null if it couldn't be opened that way: the program still works, it just isn't protected.
    /// </summary>
    public static IDisposable? KeepInPlace() => KeepInPlace(Environment.ProcessPath);

    public static IDisposable? KeepInPlace(string? path)
    {
        try
        {
            // FileShare.Read without Delete is what blocks the move; reading and starting the program still work.
            return path is null ? null : new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>What went wrong, never blank, and naming the cause when the program's file is gone.</summary>
    public static string Describe(Exception exception) => Describe(exception, Environment.ProcessPath);

    public static string Describe(Exception exception, string? path)
    {
        if (path is not null && !File.Exists(path))
        {
            return $"{Path.GetFileName(path)} was moved or deleted while it was running. Close SystemTrace and open it from where it is now.";
        }

        return string.IsNullOrWhiteSpace(exception.Message) ? exception.GetType().Name : exception.Message;
    }
}
