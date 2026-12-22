using System.Text.RegularExpressions;

namespace BuffetManager.App.Tests;

public class XamlResourceAuditTests
{
    private static string LocateAppDirectory()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "BuffetManager.App");
            if (Directory.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate src/BuffetManager.App from test output directory.");
    }

    [Fact]
    public void DarkAndLightThemes_HaveIdenticalResourceKeys()
    {
        var appDir = LocateAppDirectory();
        var darkKeys = ExtractDefinedKeys(File.ReadAllText(Path.Combine(appDir, "Styles", "Colors.Dark.xaml")));
        var lightKeys = ExtractDefinedKeys(File.ReadAllText(Path.Combine(appDir, "Styles", "Colors.Light.xaml")));

        var missingInLight = darkKeys.Except(lightKeys, StringComparer.Ordinal).ToList();
        var missingInDark = lightKeys.Except(darkKeys, StringComparer.Ordinal).ToList();

        Assert.Empty(missingInLight);
        Assert.Empty(missingInDark);
    }

    [Fact]
    public void AllXamlAndCodeBehindResourceReferences_ResolveToDefinedKeys()
    {
        var appDir = LocateAppDirectory();
        var xamlFiles = Directory.GetFiles(appDir, "*.xaml", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var globalKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var globalFile in new[]
        {
            Path.Combine(appDir, "App.xaml"),
            Path.Combine(appDir, "Styles", "Colors.Dark.xaml"),
            Path.Combine(appDir, "Styles", "Typography.xaml"),
            Path.Combine(appDir, "Styles", "Controls.xaml")
        })
        {
            foreach (var k in ExtractDefinedKeys(File.ReadAllText(globalFile)))
                globalKeys.Add(k);
        }

        var missing = new List<string>();
        foreach (var file in xamlFiles)
        {
            var text = File.ReadAllText(file);
            var localKeys = ExtractDefinedKeys(text);
            foreach (Match m in Regex.Matches(text, @"\{(?:StaticResource|DynamicResource)\s+([A-Za-z0-9_]+)\}"))
            {
                var key = m.Groups[1].Value;
                if (!globalKeys.Contains(key) && !localKeys.Contains(key))
                    missing.Add($"{Path.GetRelativePath(appDir, file)}: {key}");
            }
        }

        var csFiles = Directory.GetFiles(appDir, "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .ToList();
        foreach (var file in csFiles)
        {
            var text = File.ReadAllText(file);
            foreach (Match m in Regex.Matches(text, @"(?:Resources\[""([A-Za-z0-9_]+)""\]|(?:Try)?FindResource\(""([A-Za-z0-9_]+)""\))"))
            {
                var key = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
                if (!globalKeys.Contains(key))
                    missing.Add($"{Path.GetRelativePath(appDir, file)}: {key}");
            }
        }

        Assert.Empty(missing);
    }

    private static HashSet<string> ExtractDefinedKeys(string xaml)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in Regex.Matches(xaml, @"x:Key=""([^""]+)"""))
            keys.Add(m.Groups[1].Value);
        return keys;
    }
}
