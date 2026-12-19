using System.Text;
using San9.Application.Diagnostics;
using San9.Importer.San9PkTc101.Packages;
using San9.Content.Packages;
using San9.Content.Images;
using System.Diagnostics;
using San9.Content.Maps;
using San9.Importer.San9PkTc101;
using San9.Rendering;

Console.OutputEncoding = new UTF8Encoding(false);
Console.InputEncoding = new UTF8Encoding(false);

try
{
    if(args.Length==0)throw new ArgumentException("Commands: prepare-content --game-dir PATH --output PATH [--ffmpeg PATH] [--music true|false] [--effects true|false] [--movies true|false] [--original-text-edits true|false]; import-audio --game-dir PATH --output PATH [--group bgm|effects|all]; import-movies --game-dir PATH --output PATH [--group events|scenarios|startup|all]; upgrade-portrait-anchors --texture-package PATH | --portrait-pack PATH; import-content --game-dir PATH --output PATH [--rebuild opening|worlds|command-text] [--original-text-edits true|false]; verify-content --content-root PATH; verify-startup --content-root PATH [--scenario ID]; import-textures --game-dir PATH --output PATH [--rebuild all|cursors|skin|map|map/formation-appearance|portraits|library/ARCHIVE]; import-client --game-dir PATH --scenario FILENAME --texture-package PATH --output PATH [--message-reports true|false] [--original-text-edits true|false]; verify-textures --texture-package PATH; verify-client --content-package PATH; import-text --game-dir PATH --output PATH [--original-text-edits true|false]; render-map --content-package PATH --output PATH");
    Dictionary<string,string> options=[];
    for(int i=1;i<args.Length;i+=2)
        if(i+1>=args.Length||!args[i].StartsWith("--",StringComparison.Ordinal)||!options.TryAdd(args[i],args[i+1]))throw new ArgumentException("Invalid or duplicate option.");
    string[] allowed = args[0] switch
    {
        "prepare-content" => ["--game-dir", "--output", "--ffmpeg", "--audio", "--music", "--effects", "--movies", "--original-text-edits"],
        "import-audio" or "import-movies" => ["--game-dir", "--output", "--group"],
        "upgrade-portrait-anchors" => ["--texture-package", "--portrait-pack"],
        "import-content" => ["--game-dir", "--output", "--rebuild", "--original-text-edits", "--traditional"],
        "import-textures" => ["--game-dir", "--output", "--rebuild"],
        "verify-content" => ["--content-root"],
        "verify-startup" => ["--content-root", "--scenario"],
        "verify-textures" => ["--texture-package"],
        "verify-client" => ["--content-package"],
        "import-text" => ["--game-dir", "--output", "--exe-evidence", "--original-text-edits"],
        "import-client" => ["--game-dir", "--scenario", "--texture-package", "--output", "--message-reports", "--original-text-edits"],
        "render-map" => ["--content-package", "--season", "--output", "--x", "--y", "--width", "--height", "--terrain-only"],
        _ => throw new ArgumentException("Unknown command.")
    };
    if(options.Keys.Any(k=>!allowed.Contains(k)))throw new ArgumentException("Unknown option.");
    string Required(string key)=>options.TryGetValue(key,out var value)?value:throw new ArgumentException($"Missing {key}.");
    bool originalTextEdits = options.GetValueOrDefault("--original-text-edits", "true") switch
    {
        "true" => true,
        "false" => false,
        _ => throw new ArgumentException("--original-text-edits must be true or false.")
    };
    var watch=Stopwatch.StartNew();
    if (args[0] == "prepare-content")
    {
        bool Boolean(string key, string fallback) => options.GetValueOrDefault(key, fallback) switch
        {
            "true" => true,
            "false" => false,
            _ => throw new ArgumentException($"{key} must be true or false.")
        };
        string audioDefault = Boolean("--audio", "true") ? "true" : "false";
        await PlayerContentPreparation.RunAsync(Required("--game-dir"), Required("--output"),
            options.GetValueOrDefault("--ffmpeg"), Boolean("--music", audioDefault), Boolean("--effects", audioDefault), Boolean("--movies", "true"), originalTextEdits);
    }
    else if (args[0] == "import-audio")
    {
        var group = options.GetValueOrDefault("--group", "all") switch
        {
            "bgm" => AudioLibraryGroup.Bgm,
            "effects" => AudioLibraryGroup.Effects,
            "all" => AudioLibraryGroup.All,
            _ => throw new ArgumentException("Audio group must be bgm, effects or all.")
        };
        await AudioLibraryImporter.ImportAsync(Required("--game-dir"), Required("--output"), group, Console.WriteLine);
    }
    else if (args[0] == "import-movies")
    {
        var group = options.GetValueOrDefault("--group", "all") switch
        {
            "events" => MovieLibraryGroup.Events,
            "scenarios" => MovieLibraryGroup.Scenarios,
            "startup" => MovieLibraryGroup.Startup,
            "all" => MovieLibraryGroup.All,
            _ => throw new ArgumentException("Movie group must be events, scenarios, startup or all.")
        };
        await MovieLibraryImporter.ImportAsync(Required("--game-dir"), Required("--output"), group, Console.WriteLine);
    }
    else if (args[0] == "upgrade-portrait-anchors")
    {
        if (options.Count != 1) throw new ArgumentException("Specify exactly one of --texture-package or --portrait-pack.");
        if (options.TryGetValue("--texture-package", out var textureRoot))
            San9.Application.Authoring.PortraitAnchorUpgrade.TexturePackage(textureRoot);
        else San9.Application.Authoring.PortraitAnchorUpgrade.UserPack(Required("--portrait-pack"));
        Console.WriteLine("Upgraded portrait anchors; image files and rendered crop regions are unchanged.");
    }
    else if (args[0] == "import-content")
    {
        // --traditional true：跳过 T2S，保留原版繁体（产出台/繁内容包）；默认 false 转简体。
        San9.Importer.San9PkTc101.Text.SimplifiedChineseText.Enabled =
            options.GetValueOrDefault("--traditional", "false") switch
            {
                "true" => false, "false" => true,
                _ => throw new ArgumentException("--traditional must be true or false.")
            };
        if (options.TryGetValue("--rebuild", out var unit) && unit is not ("opening" or "worlds" or "command-text"))
            throw new ArgumentException("Content rebuild unit must be opening, worlds or command-text.");
        if (unit == "command-text")
            await CommandTextImporter.RebuildAsync(Required("--game-dir"), Required("--output"), Console.WriteLine, originalTextEdits: originalTextEdits);
        else if (unit == "worlds")
            await ScenarioWorldImporter.RebuildAsync(Required("--game-dir"), Required("--output"), Console.WriteLine, originalTextEdits: originalTextEdits);
        else
            await ContentCatalogImporter.ImportAsync(Required("--game-dir"), Required("--output"), Console.WriteLine, openingOnly: unit == "opening", originalTextEdits: originalTextEdits);
    }
    else if (args[0] == "verify-content")
    {
        await ContentVerification.VerifyAsync(Required("--content-root"), Console.WriteLine);
    }
    else if (args[0] == "verify-startup")
    {
        await NewGameVerification.VerifyAsync(Required("--content-root"), options.GetValueOrDefault("--scenario"), Console.WriteLine);
    }
    else if(args[0]=="verify-client")
    {
        string root = Required("--content-package");
        var package = await ClientContentFiles.LoadAsync(root);
        var assets = package.Map.Assets.Concat(package.Map.Seasons.SelectMany(s => s.Textures)).Concat(package.Skin.Assets).Concat(package.Textures.Assets).Distinct().ToArray();
        await ImageAssetFiles.VerifyAsync(package.TextureRoot, assets);
        Console.WriteLine($"Verified {assets.Length} logical images, {assets.Select(a => a.File).Distinct().Count()} physical files, formats and regions.");
    }
    else if(args[0]=="import-text")
    {
        var source = new San9SourceDirectory(Required("--game-dir"));
        var identity=await San9PkTc101Detector.DetectAsync(source.Executable);
        if(!identity.IsMatch) throw new InvalidDataException(identity.Reason);
        San9.Importer.San9PkTc101.Text.MessageArchiveCompiler.Export(source.Root, Required("--output"), Console.WriteLine, originalTextEdits);
        MessageVerification.Run(Required("--output"));
        if(options.TryGetValue("--exe-evidence",out var evidence))
            San9.Tools.ExecutableTextCompiler.Export(source.Executable,evidence,Required("--output"), originalTextEdits);
    }
    else if(args[0]=="import-textures")
    {
        await TexturePackageImporter.ImportAsync(Required("--game-dir"), Required("--output"), Console.WriteLine, rebuild: options.GetValueOrDefault("--rebuild"));
    }
    else if(args[0]=="verify-textures")
    {
        string root = Required("--texture-package");
        var package = await TexturePackageFiles.LoadAsync(root);
        await ImageAssetFiles.VerifyAsync(root, package.Assets);
        Console.WriteLine($"Verified independent texture package: {package.Assets.Count()} logical images.");
    }
    else if(args[0]=="import-client")
    {
        bool messageReports = false;
        if (options.TryGetValue("--message-reports", out var reportOption) && !bool.TryParse(reportOption, out messageReports))
            throw new ArgumentException("--message-reports must be true or false.");
        var content=await ClientContentImporter.ImportAsync(Required("--game-dir"),Required("--scenario"),Required("--texture-package"),Required("--output"),Console.WriteLine, messageReports: messageReports, originalTextEdits: originalTextEdits);
        Console.WriteLine($"Complete: {content.Scenario.ScenarioId}, {watch.Elapsed.TotalSeconds:F2}s");
    }
    else if(args[0]=="render-map")
    {
        string root = Required("--content-package");
        var content = await ClientContentFiles.LoadAsync(root);
        var map = content.Map;
        var buildings = BuildingVisuals.Resolve(map,content.Scenario.Settlements.Select(s =>
        {
            var force=s.OwnerId is int owner?content.Scenario.Forces.Single(f=>f.Id==owner):null;
            return new BuildingVisualState(s.Id,s.Durability,s.Appearance,Math.Max(s.Commerce,s.Cultivation),s.Soldiers,force?.ColorCode??50,force?.FlagGlyph??-1);
        }).ToArray()).Buildings;
        string season=options.GetValueOrDefault("--season",map.InitialSeason);
        var common=ImageAssetFiles.Load(content.TextureRoot,map.Assets);
        var land=ImageAssetFiles.Load(content.TextureRoot,map.Seasons.Single(s=>s.Id==season).Textures).ToDictionary(k=>int.Parse(k.Key),v=>v.Value);
        var renderer=new TerrainRenderer(map,common,land);
        int Number(string key,int fallback)=>options.TryGetValue(key,out var v)?int.Parse(v):fallback;
        int x=Number("--x",0),y=Number("--y",0),width=Number("--width",1024),height=Number("--height",768);
        if(x<0||y<0||width<=0||height<=0||(long)x+width>map.CanvasWidth||(long)y+height>map.CanvasHeight)throw new ArgumentException("Render region outside canvas.");
        byte[] pixels=new byte[checked(width*height*3)];
        for(int row=y/512;row<=(y+height-1)/512;row++)for(int col=x/512;col<=(x+width-1)/512;col++)
        {
            var chunk=renderer.RenderChunk(col,row);
            for(int py=Math.Max(y,row*512);py<Math.Min(y+height,row*512+chunk.Height);py++)
            {
                int fromX=Math.Max(x,col*512),toX=Math.Min(x+width,col*512+chunk.Width);
                chunk.Pixels.AsSpan(((py-row*512)*chunk.Width+fromX-col*512)*3,(toX-fromX)*3).CopyTo(pixels.AsSpan(((py-y)*width+fromX-x)*3));
            }
        }
        if(!options.ContainsKey("--terrain-only"))
        foreach(var sprite in map.Bridges.Concat(buildings.SelectMany(b=>b.Sprites)).Concat(map.Clouds))
        {
            var image=common[sprite.AssetId];
            for(int py=Math.Max(y,sprite.Y);py<Math.Min(y+height,sprite.Y+image.Height);py++)
            for(int px=Math.Max(x,sprite.X);px<Math.Min(x+width,sprite.X+image.Width);px++)
            {
                int from=((py-sprite.Y)*image.Width+px-sprite.X)*image.Channels,to=((py-y)*width+px-x)*3;
                int alpha=image.Channels==4?image.Pixels[from+3]:255;
                for(int c=0;c<3;c++)pixels[to+c]=(byte)((image.Pixels[from+c]*alpha+pixels[to+c]*(255-alpha)+127)/255);
            }
        }
        string path=Path.GetFullPath(Required("--output"));Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path,new PngImage(width,height,3,pixels).Encode());
        Console.WriteLine($"Rendered {width}x{height} {season}, {watch.Elapsed.TotalSeconds:F2}s, peak working set {Process.GetCurrentProcess().PeakWorkingSet64/1048576} MiB");
    }
    else throw new ArgumentException("Unknown command.");
    return 0;
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("转换已取消，可以重新选择目录后重试。");
    return 130;
}
catch(Exception e)when(e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidDataException or ArgumentException or InvalidOperationException or System.Text.Json.JsonException)
{
    Console.Error.WriteLine(e.Message);
    if (e is InvalidDataException { InnerException.Message: { } inner }) Console.Error.WriteLine($"原因：{inner}");
    return 1;
}
