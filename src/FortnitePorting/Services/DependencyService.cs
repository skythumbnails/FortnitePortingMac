using System;
using System.IO;
using System.IO.Compression;
using Avalonia.Platform;
using FortnitePorting.Shared.Extensions;

namespace FortnitePorting.Services;

public class DependencyService : IService
{
    public bool FinishedEnsuring;
    
    // Native Oodle (oo2core universal dylib). Upstream 4.2.1 switched to the managed
    // OodleSharp port, which fails to decompress some block types on streamed cosmetic
    // payloads (head-only skin ports). The native library handles everything.
    public readonly FileInfo NoodleFile = new(Path.Combine(App.DataFolder.FullName, "libnoodle.dylib"));

    public void EnsureNoodle() => EnsureResource("Assets/Dependencies/libnoodle.dylib", NoodleFile);

    private static readonly string Exe = OperatingSystem.IsWindows() ? ".exe" : string.Empty;
    public readonly FileInfo BinkaDecoderFile = new(Path.Combine(App.DataFolder.FullName, "binka", $"binkadec{Exe}"));
    public readonly FileInfo RadaDecoderFile = new(Path.Combine(App.DataFolder.FullName, "rada", $"radadec{Exe}"));
    public readonly FileInfo VgmStreamFile = new(Path.Combine(App.DataFolder.FullName, "vgmstream", $"vgmstream-cli{Exe}"));
    
    public readonly DirectoryInfo VgmStreamFolder = new(Path.Combine(App.DataFolder.FullName, "vgmstream"));

    public void Ensure()
    {
        TaskService.Run(() =>
        {
            if (OperatingSystem.IsMacOS())
            {
                EnsureMacDecoders();
            }
            else
            {
                EnsureResource("Assets/Dependencies/binkadec.exe", BinkaDecoderFile);
                EnsureResource("Assets/Dependencies/radadec.exe", RadaDecoderFile);
                EnsureVgmStream();
            }
            EnsureBlenderExtensions();
            EnsureUnrealPlugins();
            FinishedEnsuring = true;
        });
    }

    private void EnsureResource(string path, FileInfo targetFile)
    {
        var assetStream = AssetLoader.Open(new Uri($"avares://FortnitePorting/{path}"));
        if (targetFile is { Exists: true, Length: > 0 } && targetFile.GetHash() == assetStream.GetHash()) return;

        targetFile.Directory?.Create();
        targetFile.Delete();
        File.WriteAllBytes(targetFile.FullName, assetStream.ReadToEnd());
    }

    // binkadec, radadec and vgmstream-cli for macOS, all carried by the app. vgmstream's own Mac download only starts
    // with a set of Homebrew libraries installed, and it cannot decode RADA, which is what Fortnite's sounds use.
    // How they are made: macos/decoders.
    private void EnsureMacDecoders()
    {
        EnsureExecutable("vgmstream-cli", VgmStreamFile);
        EnsureExecutable("binkadec", BinkaDecoderFile);
        EnsureExecutable("blink", new FileInfo(Path.Combine(RadaDecoderFile.DirectoryName!, "blink")));
        EnsureExecutable("radadrive", new FileInfo(Path.Combine(RadaDecoderFile.DirectoryName!, "radadrive")));
        EnsureResource("Assets/Dependencies/radadec.exe", new FileInfo(Path.Combine(RadaDecoderFile.DirectoryName!, "radadec.exe")));
        EnsureExecutable("radadec", RadaDecoderFile);
    }

    private void EnsureExecutable(string name, FileInfo targetFile)
    {
        EnsureResource($"Assets/Dependencies/mac/{name}", targetFile);
        File.SetUnixFileMode(targetFile.FullName,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
    }

    private void EnsureVgmStream()
    {
        if (VgmStreamFile is { Exists: true, Length: > 0 } ) return;
        
        VgmStreamFolder.Create();
        var file = Api.DownloadFile("https://github.com/vgmstream/vgmstream/releases/latest/download/vgmstream-win.zip", VgmStreamFolder);
        if (!file.Exists || file.Length == 0) return;
        
        var zip = ZipFile.Open(file.FullName, ZipArchiveMode.Read);
        foreach (var zipFile in zip.Entries)
        {
            using var zipStream = zipFile.Open();
            using var fileStream = new FileStream(Path.Combine(VgmStreamFolder.FullName, zipFile.FullName), FileMode.OpenOrCreate, FileAccess.Write);
            zipStream.CopyTo(fileStream);
        }
    }

    public void EnsureBlenderExtensions()
    {
        var blenderFolder = new DirectoryInfo(Path.Combine(App.PluginsFolder.FullName, "Blender"));
        if (blenderFolder.Exists)
            blenderFolder.Delete(true);

        var assets = AssetLoader.GetAssets(new Uri("avares://FortnitePorting/Blender"), null);
        foreach (var asset in assets)
        {
            var assetStream = AssetLoader.Open(asset);
            var targetFile = new FileInfo(Path.Combine(App.PluginsFolder.FullName, asset.AbsolutePath[1..]));
            targetFile.Directory?.Create();
            
            File.WriteAllBytes(targetFile.FullName, assetStream.ReadToEnd());
        }
    }
    
    public void EnsureUnrealPlugins()
    {
        var unrealFolder = new DirectoryInfo(Path.Combine(App.PluginsFolder.FullName, "Unreal"));
        if (unrealFolder.Exists)
            unrealFolder.Delete(true);

        var assets = AssetLoader.GetAssets(new Uri("avares://FortnitePorting/Unreal"), null);
        foreach (var asset in assets)
        {
            var assetStream = AssetLoader.Open(asset);
            var targetFile = new FileInfo(Path.Combine(App.PluginsFolder.FullName, asset.AbsolutePath[1..]));
            targetFile.Directory?.Create();
            
            File.WriteAllBytes(targetFile.FullName, assetStream.ReadToEnd());
        }
    }
}