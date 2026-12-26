using System.IO;

namespace RandomMultimediaManager.App.Updates;

internal sealed class UpdatePreferences(string directory)
{
    private readonly string path = Path.Combine(directory, "updates-on-start.txt");

    internal bool Enabled
    {
        get
        {
            try
            {
                using var stream = File.OpenRead(path);
                if (stream.Length != 4) return false;
                Span<byte> value = stackalloc byte[4];
                stream.ReadExactly(value);
                return value.SequenceEqual("true"u8);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Missing or unreadable consent must not trigger a network request.
                return false;
            }
        }
        set
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(path, value ? "true" : "false");
        }
    }
}
