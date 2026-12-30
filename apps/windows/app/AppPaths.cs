namespace Noren;

internal static class AppPaths
{
#if NOREN_LOCAL
    public const string Name = "NorenLocal";
#else
    public const string Name = "Noren";
#endif
    public static string Data => Environment.GetEnvironmentVariable("NOREN_DATA") is { Length: > 0 } path
        ? path : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Name);
}
