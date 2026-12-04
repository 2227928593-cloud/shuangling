using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

internal static class LocalVolume
{
    private static readonly Regex DeviceName = new Regex(
        @"\A(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[1-9¹²³]|LPT[1-9¹²³])(?:\.|\z)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly char[] InvalidName = Path.GetInvalidFileNameChars();

    public static bool IsDrivePath(string value)
    {
        return value != null && value.Length >= 3 &&
            ((value[0] >= 'A' && value[0] <= 'Z') || (value[0] >= 'a' && value[0] <= 'z')) &&
            value[1] == ':' && value[2] == '\\';
    }

    public static bool ValidComponent(string value)
    {
        return value.Length != 0 && !value.EndsWith(".") && !value.EndsWith(" ") &&
            value.IndexOfAny(InvalidName) < 0 && !DeviceName.IsMatch(value);
    }

    public static bool IsMountedVolumeRoot(string root)
    {
        var volume = new StringBuilder(64);
        if (!GetVolumeNameForVolumeMountPoint(root, volume, volume.Capacity)) return false;
        var names = new char[256];
        uint required;
        if (!GetVolumePathNamesForVolumeName(volume.ToString(), names, (uint)names.Length, out required))
        {
            if (required <= names.Length) return false;
            names = new char[required];
            if (!GetVolumePathNamesForVolumeName(volume.ToString(), names, (uint)names.Length, out required)) return false;
        }
        return new string(names).Split('\0').Contains(root, StringComparer.OrdinalIgnoreCase);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeNameForVolumeMountPoint(string mountPoint, StringBuilder volume, int length);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumePathNamesForVolumeName(string volume, [Out] char[] paths, uint length, out uint required);
}
