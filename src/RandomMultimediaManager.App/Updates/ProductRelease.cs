#nullable enable
using System;
using System.Text.RegularExpressions;

namespace RandomMultimediaManager.App.Updates;

internal static class ProductRelease
{
    internal const string Tag = "v0.1.0-preview.3";
    internal const string Installer = "RandomMultimediaManager-Setup-win-x64.exe";
    internal const string Repository = "danhk0612/Random_Multimedia_Manager";

    // Compare numeric components, not GitHub's publication order. The stable release
    // sorts after every numbered preview with the same first three components.
    internal static Version? ParseTag(string? tag)
    {
        const string number = @"(0|[1-9][0-9]{0,8})";
        if (tag is null || tag.Length > 48) return null;
        var match = Regex.Match(tag, @"\Av" + number + @"\." + number + @"\." + number + @"(?:-preview\." + number + @")?\z");
        if (!match.Success) return null;
        int Component(int i) => int.Parse(match.Groups[i].Value, System.Globalization.CultureInfo.InvariantCulture);
        return new Version(Component(1), Component(2), Component(3), match.Groups[4].Success ? Component(4) : int.MaxValue);
    }
}
