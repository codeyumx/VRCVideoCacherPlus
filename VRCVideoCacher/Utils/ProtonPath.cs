namespace VRCVideoCacher.Utils;

public static class ProtonPath
{
    /// <summary>
    /// Maps a Windows path from inside a Proton prefix to the Linux path: Z: is the Linux
    /// root, C: is the prefix's drive_c under <paramref name="compatPath"/>. Null for any
    /// other drive, a relative path, or C: without a prefix.
    /// </summary>
    public static string? ToHostPath(string gamePath, Func<string?> compatPath)
    {
        if (gamePath.Length < 3 || gamePath[1] != ':' || gamePath[2] is not ('\\' or '/'))
            return null;

        var rest = gamePath[3..].Replace('\\', '/');
        switch (char.ToUpperInvariant(gamePath[0]))
        {
            case 'Z':
                return "/" + rest;
            case 'C':
                var prefix = compatPath();
                return string.IsNullOrEmpty(prefix) ? null : $"{prefix.TrimEnd('/')}/pfx/drive_c/{rest}";
            default:
                return null;
        }
    }
}
