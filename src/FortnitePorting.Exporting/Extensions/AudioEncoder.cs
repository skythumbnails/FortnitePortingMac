using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FFMpegCore;

namespace FortnitePorting.Exporting.Extensions;

public static class AudioEncoder
{
    // where Homebrew (Apple Silicon, Intel) and MacPorts put ffmpeg; an app opened from Finder has none of them on its PATH
    private static readonly string[] MacFFMpegFolders = ["/opt/homebrew/bin", "/usr/local/bin", "/opt/local/bin"];

    /// <summary>Writes a WAV file in the format that the output path's extension names.</summary>
    public static async Task EncodeAsync(string wavPath, string path)
    {
        var format = Path.GetExtension(path)[1..].ToLowerInvariant();
        if (OperatingSystem.IsMacOS())
        {
            if (format is "flac")
            {
                await EncodeWithMacOSAsync(wavPath, path, format);
                return;
            }

            var folder = MacFFMpegFolders.FirstOrDefault(folder => File.Exists(Path.Combine(folder, "ffmpeg")))
                ?? throw new FileNotFoundException($"Saving .{format} needs ffmpeg (in Terminal: brew install ffmpeg). WAV and FLAC work without it.");
            GlobalFFOptions.Configure(options => options.BinaryFolder = folder);
        }

        await FFMpegArguments.FromFileInput(wavPath)
            .OutputToFile(path, true, options => options.ForceFormat(format))
            .ProcessAsynchronously();
    }

    private static async Task EncodeWithMacOSAsync(string wavPath, string path, string format)
    {
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = "/usr/bin/afconvert",
            ArgumentList = { "-f", format, "-d", format, wavPath, path },
            RedirectStandardError = true
        })!;

        var error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
            throw new IOException($"Failed to convert {wavPath} to {format}: {error.Trim()}");
    }
}
