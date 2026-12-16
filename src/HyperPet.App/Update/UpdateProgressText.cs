namespace HyperPet.App.Update;

/// <summary>Status text shown while an update downloads and installs.</summary>
internal static class UpdateProgressText
{
    public static int Clamp(int percent) => Math.Clamp(percent, 0, 100);

    public static string Format(string version, int percent) => Clamp(percent) >= 100
        ? $"Installing v{version}… HyperPet will restart."
        : $"Downloading v{version}… {Clamp(percent)}%";
}
