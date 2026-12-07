using System.Xml.Linq;

internal static class CFontsConsumer
{
    internal static void Prepare(string directory, string version, string nugetConfig, string root)
    {
        File.WriteAllText(Path.Combine(directory, "Directory.Build.props"), "<Project />");
        File.WriteAllText(Path.Combine(directory, "Directory.Packages.props"), "<Project />");
        XDocument config = XDocument.Parse(nugetConfig);
        config.Descendants("packageSource").Single(element => (string?)element.Attribute("key") == "local")
            .Add(new XElement("package", new XAttribute("pattern", ContentsVerifier.CFontsId)));
        config.Save(Path.Combine(directory, "NuGet.Config"));
        File.Copy(Path.Combine(root, "Bbt.OpenTui.Tests/Snapshots/ascii-font-0.8.4.json"), Path.Combine(directory, "reference.json"));
        File.WriteAllText(Path.Combine(directory, "Consumer.csproj"), $$"""
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><TreatWarningsAsErrors>true</TreatWarningsAsErrors></PropertyGroup>
          <ItemGroup>
            <PackageReference Include="{{ContentsVerifier.CFontsId}}" Version="[{{version}}]" />
            <None Update="reference.json" CopyToOutputDirectory="PreserveNewest" CopyToPublishDirectory="PreserveNewest" />
          </ItemGroup>
        </Project>
        """);
        File.WriteAllText(Path.Combine(directory, "Program.cs"), """
        using System.Text.Json;
        using Bbt.OpenTui;
        using Bbt.OpenTui.Fonts;
        using Bbt.OpenTui.Renderables;
        using Bbt.OpenTui.Rendering;

        using JsonDocument reference = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "reference.json")));
        var faces = new Dictionary<string, ASCIIFontFace>
        {
            ["tiny"] = CFonts.Tiny, ["block"] = CFonts.Block, ["shade"] = CFonts.Shade, ["slick"] = CFonts.Slick,
            ["huge"] = CFonts.Huge, ["grid"] = CFonts.Grid, ["pallet"] = CFonts.Pallet,
        };
        Color red = Color.Rgb(255, 0, 0), green = Color.Rgb(0, 255, 0), paper = Color.Rgb(17, 34, 51);
        using RenderContext scene = new(80, 14);
        using ASCIIFontRenderable banner = new(scene, CFonts.Tiny) { Colors = [red, green], BackgroundColor = paper };
        scene.Root.Add(banner);
        foreach ((string name, ASCIIFontFace face) in faces)
        {
            banner.Font = face;
            JsonElement[] fixtures = reference.RootElement.EnumerateArray()
                .Where(row => row.TryGetProperty("font", out JsonElement font) && font.GetString() == name).ToArray();
            if (fixtures.Length != 2) throw new Exception($"{name}: missing reference frames");
            foreach (JsonElement fixture in fixtures)
            {
                banner.Text = fixture.GetProperty("text").GetString()!;
                int width = fixture.GetProperty("width").GetInt32(), height = fixture.GetProperty("height").GetInt32();
                CellFrame frame = await scene.Render().Presentation ?? throw new Exception($"{name}: missing presentation");
                if (ASCIIFont.MeasureText(banner.Text, face) != (width, height) || banner.Bounds != new CellRect(0, 0, width, height))
                    throw new Exception($"{name}: bitmap size");
                for (int y = 0; y < height; y++)
                {
                    if (frame.GetText(0, y, width) != fixture.GetProperty("rows")[y].GetString())
                        throw new Exception($"{name}: bitmap row {y}");
                    string bands = fixture.GetProperty("bands")[y].GetString()!;
                    for (int x = 0; x < width; x++)
                    {
                        Color ink = bands[x] switch { '1' => red, '2' => green, _ => Color.White };
                        if (frame[x, y].Foreground != ink || frame[x, y].Background != paper)
                            throw new Exception($"{name}: bitmap color at ({x}, {y})");
                    }
                }
                if (!scene.Selection.Start(banner, new(0, 0))) throw new Exception($"{name}: selection admission");
                scene.Selection.Update(new(width - 1, 0), finishDragging: true);
                if (scene.Selection.GetSelectedText() != banner.Text) throw new Exception($"{name}: bitmap source copy");
                scene.Selection.Clear();
            }
        }
        Console.WriteLine("OK");
        """);
    }
}
